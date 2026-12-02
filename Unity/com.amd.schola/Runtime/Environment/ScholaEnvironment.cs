// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace AMD.Schola
{
    /// <summary>
    /// Training environment for one or more <see cref="ScholaAgent"/>s, each keyed by a
    /// string id. Step applies actions and reports one <see cref="AgentState"/> per stepped
    /// agent. Reset restores the initialize snapshot and returns one
    /// <see cref="InitialAgentState"/> per agent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With no agents assigned, every active <see cref="ScholaAgent"/> under this GameObject
    /// is used. An agent with a blank id is called <see cref="DefaultAgentId"/> when it is the
    /// only agent, and takes its GameObject name otherwise.
    /// </para>
    /// <para>
    /// Each agent's <see cref="IReward"/> and <see cref="IEpisodeStatus"/> are looked up on
    /// the agent, then on its children (skipping nested agents). With exactly one agent, hooks
    /// anywhere under this GameObject are used as a last resort. With several agents, give
    /// each agent an explicit id, since adding a second agent changes a blank id from
    /// <see cref="DefaultAgentId"/> to the GameObject name.
    /// </para>
    /// </remarks>
    public sealed class ScholaEnvironment : MonoBehaviour, IScholaEnvironment
    {
        /// <summary>Id of a lone agent with no id set. Matches Unreal.</summary>
        public const string DefaultAgentId = "SingleAgent";

        [Serializable]
        sealed class AgentSlot
        {
            [Tooltip(
                "Leave blank to use \"SingleAgent\" for a lone agent, or the GameObject name."
            )]
            public string Id;
            public ScholaAgent Agent;
        }

        struct TransformSnapshot
        {
            public Transform Transform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public Vector3 LocalScale;
        }

        [SerializeField, Tooltip("Leave empty to use every ScholaAgent under this GameObject.")]
        List<AgentSlot> m_Agents = new List<AgentSlot>();

        readonly Dictionary<string, ScholaAgent> m_Bound = new Dictionary<string, ScholaAgent>(
            StringComparer.Ordinal
        );
        readonly List<TransformSnapshot> m_PoseSnapshot = new List<TransformSnapshot>();
        Dictionary<string, InteractionDefinition> m_Definitions;
        bool m_Initialized;

        /// <summary>Uses <paramref name="agent"/> as the only agent.</summary>
        public void SetAgent(ScholaAgent agent)
        {
            SetAgents(new[] { new KeyValuePair<string, ScholaAgent>(null, agent) });
        }

        /// <summary>Replaces the agent list. A null or blank id follows the default id rule.</summary>
        public void SetAgents(IEnumerable<KeyValuePair<string, ScholaAgent>> agents)
        {
            if (agents == null)
            {
                throw new ArgumentNullException(nameof(agents));
            }

            m_Agents = new List<AgentSlot>();
            foreach (var pair in agents)
            {
                m_Agents.Add(new AgentSlot { Id = pair.Key, Agent = pair.Value });
            }

            m_Initialized = false;
        }

        /// <summary>
        /// Binds the agents, inits their sensors and actuators, snapshots local poses of each
        /// agent hierarchy and its actuator transforms, and returns one
        /// <see cref="InteractionDefinition"/> per agent id.
        /// </summary>
        /// <remarks>
        /// Runs once. Later calls return the same definitions and keep the first pose snapshot,
        /// so a reconnecting trainer cannot replace the reset baseline mid-episode. Call
        /// <see cref="SetAgents"/> or <see cref="SetAgent"/> to bind the agents again.
        /// </remarks>
        public IReadOnlyDictionary<string, InteractionDefinition> Initialize()
        {
            if (m_Initialized)
            {
                return m_Definitions;
            }

            BindAgents();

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
                    pair.Value.DefineActionSpace()
                );
            }

            WarnAboutMissingHooks();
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

        /// <summary>
        /// Restores the initialize snapshot, notifies each agent's episode hooks, and returns
        /// one <see cref="InitialAgentState"/> per id. Does not auto-reset after a terminal
        /// step; the caller must invoke this to start the next episode.
        /// </summary>
        /// <remarks>
        /// Unity also invokes a method named <c>Reset</c> when the component is added in the
        /// Editor. Before <see cref="Initialize"/> has run, this is a no-op that returns an
        /// empty map.
        /// </remarks>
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

        /// <summary>
        /// Applies each action, then reports each stepped agent's reward, episode flags, and a
        /// fresh observation from the resulting scene. Every action is checked before any agent
        /// acts, so one bad action leaves every agent unmoved.
        /// </summary>
        public IReadOnlyDictionary<string, AgentState> Step(
            IReadOnlyDictionary<string, Point> actions
        )
        {
            if (actions == null)
            {
                throw new ArgumentNullException(nameof(actions));
            }

            if (!m_Initialized)
            {
                throw new InvalidOperationException(
                    $"Call {nameof(Initialize)} before stepping {nameof(ScholaEnvironment)}."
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

        void BindAgents()
        {
            m_Initialized = false;
            m_Bound.Clear();

            var slots = m_Agents;
            if (slots == null || slots.Count == 0)
            {
                slots = new List<AgentSlot>();
                foreach (var found in GetComponentsInChildren<ScholaAgent>())
                {
                    slots.Add(new AgentSlot { Agent = found });
                }
            }

            if (slots.Count == 0)
            {
                throw new InvalidOperationException(
                    $"{nameof(ScholaEnvironment)} on '{name}' has no {nameof(ScholaAgent)}. "
                        + "Assign one in the Agents list or add one under this GameObject."
                );
            }

            var seenAgents = new HashSet<ScholaAgent>();
            foreach (var slot in slots)
            {
                if (slot == null || slot.Agent == null)
                {
                    throw new InvalidOperationException(
                        $"{nameof(ScholaEnvironment)} on '{name}' has an empty agent slot."
                    );
                }

                if (!seenAgents.Add(slot.Agent))
                {
                    throw new InvalidOperationException(
                        $"{nameof(ScholaEnvironment)} agent '{slot.Agent.name}' is registered more than once."
                    );
                }

                var id = string.IsNullOrWhiteSpace(slot.Id)
                    ? (slots.Count == 1 ? DefaultAgentId : slot.Agent.name)
                    : slot.Id;
                if (m_Bound.ContainsKey(id))
                {
                    throw new InvalidOperationException(
                        $"{nameof(ScholaEnvironment)} on '{name}' has two agents with id '{id}'. "
                            + "Give each agent a unique Id in the Agents list."
                    );
                }

                m_Bound.Add(id, slot.Agent);
            }

            if (
                m_Bound.Count > 1
                && GetComponent<ScholaAgent>() == null
                && (GetComponent<IReward>() != null || GetComponent<IEpisodeStatus>() != null)
            )
            {
                Debug.LogWarning(
                    $"{nameof(ScholaEnvironment)} on '{name}' has several agents, so reward and "
                        + "episode status components on its own GameObject are ignored. "
                        + "Put them on each agent instead.",
                    this
                );
            }
        }

        void WarnAboutMissingHooks()
        {
            foreach (var pair in m_Bound)
            {
                if (FindHook<IReward>(pair.Value) == null)
                {
                    Debug.LogWarning(
                        $"{nameof(ScholaEnvironment)} agent '{pair.Key}' has no {nameof(IReward)}, "
                            + "so its reward is always 0.",
                        pair.Value
                    );
                }

                if (FindHook<IEpisodeStatus>(pair.Value) == null)
                {
                    Debug.LogWarning(
                        $"{nameof(ScholaEnvironment)} agent '{pair.Key}' has no "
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
                ?? (m_Bound.Count == 1 ? GetComponentInChildren<T>() : null);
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
                    if (actuator != null)
                    {
                        CapturePose(actuator.transform, seen);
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
