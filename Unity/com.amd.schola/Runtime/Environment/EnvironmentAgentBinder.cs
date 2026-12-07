// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace AMD.Schola
{
    internal readonly struct AgentSlotBinding
    {
        public readonly string Id;
        public readonly ScholaAgent Agent;
        public readonly string AgentType;

        public AgentSlotBinding(string id, ScholaAgent agent, string agentType)
        {
            Id = id;
            Agent = agent;
            AgentType = agentType;
        }
    }

    /// <summary>
    /// Shared Initialize / Reset / Step body for single- and multi-agent environment views:
    /// bind validation, sensor and actuator init, pose snapshot/restore, and hook lookup.
    /// </summary>
    sealed class EnvironmentAgentBinder
    {
        struct TransformSnapshot
        {
            public Transform Transform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public Vector3 LocalScale;
        }

        readonly MonoBehaviour m_Host;
        readonly Dictionary<string, ScholaAgent> m_Bound = new Dictionary<string, ScholaAgent>(
            StringComparer.Ordinal
        );
        readonly List<TransformSnapshot> m_PoseSnapshot = new List<TransformSnapshot>();
        Dictionary<string, InteractionDefinition> m_Definitions;
        bool m_Initialized;

        public EnvironmentAgentBinder(MonoBehaviour host)
        {
            m_Host = host ?? throw new ArgumentNullException(nameof(host));
        }

        public bool IsInitialized => m_Initialized;

        public void Invalidate()
        {
            m_Initialized = false;
        }

        /// <summary>
        /// Binds agents, inits sensors and actuators, snapshots poses, and returns one
        /// definition per agent id. Later calls return the first definitions until
        /// <see cref="Invalidate"/> runs.
        /// </summary>
        /// <param name="slots">Author-assigned agent slots. May be empty when auto-collect is on.</param>
        /// <param name="autoCollectWhenEmpty">
        /// When true and <paramref name="slots"/> is empty, collect every
        /// <see cref="ScholaAgent"/> under the host.
        /// </param>
        /// <param name="resolveBlankId">Maps a blank-id agent to its wire key.</param>
        /// <param name="ownerTypeName">Type name used in exception and warning text.</param>
        public IReadOnlyDictionary<string, InteractionDefinition> Initialize(
            IReadOnlyList<AgentSlotBinding> slots,
            bool autoCollectWhenEmpty,
            Func<ScholaAgent, string> resolveBlankId,
            string ownerTypeName
        )
        {
            if (m_Initialized)
            {
                return m_Definitions;
            }

            if (resolveBlankId == null)
            {
                throw new ArgumentNullException(nameof(resolveBlankId));
            }

            var agentTypes = BindAgents(slots, autoCollectWhenEmpty, resolveBlankId, ownerTypeName);

            foreach (var agent in m_Bound.Values)
            {
                foreach (var sensor in agent.Sensors)
                {
                    if (sensor != null)
                    {
                        sensor.InitSensor();
                    }
                }

                foreach (var actuator in agent.Actuators)
                {
                    if (actuator != null)
                    {
                        actuator.InitActuator();
                    }
                }
            }

            SnapshotPoses();

            var definitions = new Dictionary<string, InteractionDefinition>();
            foreach (var pair in m_Bound)
            {
                definitions[pair.Key] = new InteractionDefinition(
                    pair.Value.Define(),
                    pair.Value.DefineActionSpace(),
                    agentTypes[pair.Key]
                );
            }

            WarnAboutMissingHooks(ownerTypeName);
            m_Definitions = definitions;
            m_Initialized = true;
            return definitions;
        }

        public void Seed(int seed)
        {
            _ = seed;
        }

        public void SetOptions(IReadOnlyDictionary<string, string> options)
        {
            _ = options;
        }

        public IReadOnlyDictionary<string, InitialAgentState> Reset()
        {
            var initial = new Dictionary<string, InitialAgentState>();
            if (!m_Initialized)
            {
                return initial;
            }

            RestorePoses();
            foreach (var agent in m_Bound.Values)
            {
                var reward = FindHook<IReward>(agent);
                var status = FindHook<IEpisodeStatus>(agent);
                reward?.OnEpisodeReset();
                // One component often implements both interfaces and must be reset only once.
                if (!ReferenceEquals(status, reward))
                {
                    status?.OnEpisodeReset();
                }
            }

            foreach (var pair in m_Bound)
            {
                initial[pair.Key] = new InitialAgentState { Observations = pair.Value.Observe() };
            }

            return initial;
        }

        public IReadOnlyDictionary<string, AgentState> Step(
            IReadOnlyDictionary<string, Point> actions,
            string ownerTypeName
        )
        {
            if (actions == null)
            {
                throw new ArgumentNullException(nameof(actions));
            }

            if (!m_Initialized)
            {
                throw new InvalidOperationException(
                    $"Call {nameof(Initialize)} before stepping {ownerTypeName}."
                );
            }

            foreach (var pair in actions)
            {
                if (!m_Bound.TryGetValue(pair.Key, out var agent))
                {
                    throw new ArgumentException($"Unknown agent id '{pair.Key}'.", nameof(actions));
                }

                if (pair.Value == null)
                {
                    throw new ArgumentException(
                        $"Missing action for agent '{pair.Key}'.",
                        nameof(actions)
                    );
                }

                agent.ValidateAction(pair.Value);
            }

            foreach (var pair in actions)
            {
                m_Bound[pair.Key].Act(pair.Value);
            }

            var states = new Dictionary<string, AgentState>();
            foreach (var id in actions.Keys)
            {
                var agent = m_Bound[id];
                var reward = FindHook<IReward>(agent)?.ComputeReward() ?? 0f;
                var terminated = false;
                var truncated = false;
                FindHook<IEpisodeStatus>(agent)?.GetStatus(out terminated, out truncated);
                states[id] = new AgentState
                {
                    Observations = agent.Observe(),
                    Reward = reward,
                    Terminated = terminated,
                    Truncated = truncated,
                };
            }

            return states;
        }

        Dictionary<string, string> BindAgents(
            IReadOnlyList<AgentSlotBinding> slots,
            bool autoCollectWhenEmpty,
            Func<ScholaAgent, string> resolveBlankId,
            string ownerTypeName
        )
        {
            m_Initialized = false;
            m_Bound.Clear();

            var resolved = slots;
            if ((resolved == null || resolved.Count == 0) && autoCollectWhenEmpty)
            {
                var collected = new List<AgentSlotBinding>();
                foreach (var found in m_Host.GetComponentsInChildren<ScholaAgent>())
                {
                    collected.Add(new AgentSlotBinding(null, found, ""));
                }

                resolved = collected;
            }

            if (resolved == null || resolved.Count == 0)
            {
                throw new InvalidOperationException(
                    $"{ownerTypeName} on '{m_Host.name}' has no {nameof(ScholaAgent)}. "
                        + "Assign one or add one under this GameObject."
                );
            }

            var agentTypes = new Dictionary<string, string>(StringComparer.Ordinal);
            var seenAgents = new HashSet<ScholaAgent>();
            foreach (var slot in resolved)
            {
                if (slot.Agent == null)
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} on '{m_Host.name}' has an empty agent slot."
                    );
                }

                if (!seenAgents.Add(slot.Agent))
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} agent '{slot.Agent.name}' is registered more than once."
                    );
                }

                var id = string.IsNullOrWhiteSpace(slot.Id) ? resolveBlankId(slot.Agent) : slot.Id;
                if (m_Bound.ContainsKey(id))
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} on '{m_Host.name}' has two agents with id '{id}'. "
                            + "Give each agent a unique id."
                    );
                }

                m_Bound.Add(id, slot.Agent);
                agentTypes.Add(id, slot.AgentType?.Trim() ?? "");
            }

            if (
                m_Bound.Count > 1
                && m_Host.GetComponent<ScholaAgent>() == null
                && (
                    m_Host.GetComponent<IReward>() != null
                    || m_Host.GetComponent<IEpisodeStatus>() != null
                )
            )
            {
                Debug.LogWarning(
                    $"{ownerTypeName} on '{m_Host.name}' has several agents, so reward and "
                        + "episode status components on its own GameObject are ignored. "
                        + "Put them on each agent instead.",
                    m_Host
                );
            }

            return agentTypes;
        }

        void WarnAboutMissingHooks(string ownerTypeName)
        {
            foreach (var pair in m_Bound)
            {
                if (FindHook<IReward>(pair.Value) == null)
                {
                    Debug.LogWarning(
                        $"{ownerTypeName} agent '{pair.Key}' has no {nameof(IReward)}, "
                            + "so its reward is always 0.",
                        pair.Value
                    );
                }

                if (FindHook<IEpisodeStatus>(pair.Value) == null)
                {
                    Debug.LogWarning(
                        $"{ownerTypeName} agent '{pair.Key}' has no "
                            + $"{nameof(IEpisodeStatus)}, so its episodes never end on their own.",
                        pair.Value
                    );
                }
            }
        }

        T FindHook<T>(ScholaAgent agent)
            where T : class
        {
            return agent.GetComponent<T>()
                ?? FindHookInChildren<T>(agent.transform)
                ?? (m_Bound.Count == 1 ? m_Host.GetComponentInChildren<T>() : null);
        }

        /// <summary>
        /// Depth-first search of active descendants. A nested <see cref="ScholaAgent"/> owns
        /// its own reward and status, so its subtree is not searched for the parent agent.
        /// </summary>
        static T FindHookInChildren<T>(Transform parent)
            where T : class
        {
            for (var i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i);
                if (
                    !child.gameObject.activeInHierarchy
                    || child.GetComponent<ScholaAgent>() != null
                )
                {
                    continue;
                }

                var hook = child.GetComponent<T>() ?? FindHookInChildren<T>(child);
                if (hook != null)
                {
                    return hook;
                }
            }

            return null;
        }

        void SnapshotPoses()
        {
            m_PoseSnapshot.Clear();
            var seen = new HashSet<Transform>();
            foreach (var agent in m_Bound.Values)
            {
                foreach (var transform in agent.GetComponentsInChildren<Transform>(true))
                {
                    CapturePose(transform, seen);
                }

                // Actuators may be bound to parent or sibling objects, not only descendants.
                foreach (var actuator in agent.Actuators)
                {
                    if (actuator is Component component)
                    {
                        CapturePose(component.transform, seen);
                    }
                }
            }
        }

        void CapturePose(Transform target, HashSet<Transform> seen)
        {
            if (target == null || !seen.Add(target))
            {
                return;
            }

            m_PoseSnapshot.Add(
                new TransformSnapshot
                {
                    Transform = target,
                    LocalPosition = target.localPosition,
                    LocalRotation = target.localRotation,
                    LocalScale = target.localScale,
                }
            );
        }

        void RestorePoses()
        {
            foreach (var pose in m_PoseSnapshot)
            {
                if (pose.Transform == null)
                {
                    continue;
                }

                pose.Transform.localPosition = pose.LocalPosition;
                pose.Transform.localRotation = pose.LocalRotation;
                pose.Transform.localScale = pose.LocalScale;
            }
        }
    }
}
