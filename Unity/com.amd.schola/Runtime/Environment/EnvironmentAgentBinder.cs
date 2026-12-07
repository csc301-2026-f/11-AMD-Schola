// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace AMD.Schola
{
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
        readonly Dictionary<ScholaAgent, int> m_AgentConfigVersions =
            new Dictionary<ScholaAgent, int>();
        readonly List<TransformSnapshot> m_PoseSnapshot = new List<TransformSnapshot>();
        readonly Dictionary<Transform, TransformSnapshot> m_StartupPoseSnapshot =
            new Dictionary<Transform, TransformSnapshot>();
        Dictionary<string, InteractionDefinition> m_Definitions;
        bool m_Initialized;

        public EnvironmentAgentBinder(MonoBehaviour host)
        {
            m_Host = host ?? throw new ArgumentNullException(nameof(host));
        }

        public bool IsInitialized => m_Initialized && !HasStaleAgentConfiguration();

        public void Invalidate()
        {
            m_Initialized = false;
            m_StartupPoseSnapshot.Clear();
        }

        /// <summary>
        /// Captures initial poses at Play Mode startup before any frame updates or physics run,
        /// so delayed trainer connections still reset back to the scene's starting pose.
        /// Never throws on incomplete Inspector configuration.
        /// </summary>
        public void CaptureStartupPoses(
            IReadOnlyList<KeyValuePair<string, ScholaAgent>> slots,
            bool autoCollectWhenEmpty
        )
        {
            m_StartupPoseSnapshot.Clear();
            var resolved = slots;
            if ((resolved == null || resolved.Count == 0) && autoCollectWhenEmpty)
            {
                resolved = CollectAgentsUnderHost();
            }

            if (resolved == null || resolved.Count == 0)
            {
                return;
            }

            foreach (var slot in resolved)
            {
                if (slot.Value == null)
                {
                    continue;
                }

                CaptureStartupHierarchy(slot.Value.transform);

                IReadOnlyList<IActuator> actuators;
                try
                {
                    actuators = slot.Value.Actuators;
                }
                catch (InvalidOperationException)
                {
                    continue;
                }

                foreach (var actuator in actuators)
                {
                    if (actuator is Component component && component != null)
                    {
                        CaptureStartupHierarchy(component.transform);
                    }
                }
            }
        }

        /// <summary>
        /// Binds agents, inits sensors and actuators, snapshots poses, and returns one
        /// definition per agent id. Later calls return the first definitions until
        /// <see cref="Invalidate"/> runs or a bound agent's sensor/actuator lists change.
        /// </summary>
        /// <param name="slots">Author-assigned id/agent pairs. May be empty when auto-collect is on.</param>
        /// <param name="autoCollectWhenEmpty">
        /// When true and <paramref name="slots"/> is empty, collect every
        /// <see cref="ScholaAgent"/> under the host (stopping at nested environments).
        /// </param>
        /// <param name="resolveBlankId">Maps a blank-id agent to its wire key.</param>
        /// <param name="ownerTypeName">Type name used in exception and warning text.</param>
        public IReadOnlyDictionary<string, InteractionDefinition> Initialize(
            IReadOnlyList<KeyValuePair<string, ScholaAgent>> slots,
            bool autoCollectWhenEmpty,
            Func<ScholaAgent, string> resolveBlankId,
            string ownerTypeName
        )
        {
            if (m_Initialized && !HasStaleAgentConfiguration())
            {
                return m_Definitions;
            }

            if (resolveBlankId == null)
            {
                throw new ArgumentNullException(nameof(resolveBlankId));
            }

            try
            {
                BindAgents(slots, autoCollectWhenEmpty, resolveBlankId, ownerTypeName);

                foreach (var agent in m_Bound.Values)
                {
                    agent.InitializeComponents();
                }

                var definitions = new Dictionary<string, InteractionDefinition>();
                foreach (var pair in m_Bound)
                {
                    var observationSpace = pair.Value.Define();
                    if (observationSpace is DictSpace obsDict && obsDict.Spaces.Count == 0)
                    {
                        throw new InvalidOperationException(
                            $"{ownerTypeName} agent '{pair.Key}' on '{pair.Value.name}' has no sensors. "
                                + $"Assign at least one {nameof(ISensor)}."
                        );
                    }

                    var actionSpace = pair.Value.DefineActionSpace();
                    if (actionSpace is DictSpace actDict && actDict.Spaces.Count == 0)
                    {
                        throw new InvalidOperationException(
                            $"{ownerTypeName} agent '{pair.Key}' on '{pair.Value.name}' has no actuators. "
                                + $"Assign at least one {nameof(IActuator)}."
                        );
                    }

                    definitions[pair.Key] = new InteractionDefinition(
                        observationSpace,
                        actionSpace
                    );
                }

                SnapshotPoses();
                m_AgentConfigVersions.Clear();
                foreach (var agent in m_Bound.Values)
                {
                    m_AgentConfigVersions[agent] = agent.ConfigurationVersion;
                }

                WarnAboutMissingHooks(ownerTypeName);
                m_Definitions = definitions;
                m_Initialized = true;
                return definitions;
            }
            catch
            {
                m_Bound.Clear();
                m_AgentConfigVersions.Clear();
                m_PoseSnapshot.Clear();
                m_Definitions = null;
                m_Initialized = false;
                throw;
            }
        }

        public void Seed(int seed)
        {
            _ = seed;
        }

        public void SetOptions(IReadOnlyDictionary<string, string> options)
        {
            _ = options;
        }

        public IReadOnlyDictionary<string, InitialAgentState> Reset(string ownerTypeName)
        {
            EnsureInitializedForOperation("resetting", ownerTypeName);

            foreach (var pair in m_Bound)
            {
                if (pair.Value == null)
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} agent '{pair.Key}' was destroyed."
                    );
                }
            }

            RestorePoses();
            var resetHooks = new HashSet<object>();
            foreach (var agent in m_Bound.Values)
            {
                var reward = FindHook<IReward>(agent);
                var status = FindHook<IEpisodeStatus>(agent);
                if (reward != null && resetHooks.Add(reward))
                {
                    reward.OnEpisodeReset();
                }

                // One component often implements both interfaces and must be reset only once.
                if (status != null && resetHooks.Add(status))
                {
                    status.OnEpisodeReset();
                }
            }

            var initial = new Dictionary<string, InitialAgentState>(m_Bound.Count);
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

            EnsureInitializedForOperation("stepping", ownerTypeName);

            foreach (var pair in actions)
            {
                if (!m_Bound.TryGetValue(pair.Key, out var agent))
                {
                    throw new ArgumentException($"Unknown agent id '{pair.Key}'.", nameof(actions));
                }

                if (agent == null)
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} agent '{pair.Key}' was destroyed."
                    );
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

            var states = new Dictionary<string, AgentState>(actions.Count);
            foreach (var id in actions.Keys)
            {
                var agent = m_Bound[id];
                var reward = FindHook<IReward>(agent)?.ComputeReward() ?? 0f;
                var terminated = false;
                var truncated = false;
                FindHook<IEpisodeStatus>(agent)?.GetStatus(out terminated, out truncated);
                states[id] = new AgentState
                {
                    Reward = reward,
                    Terminated = terminated,
                    Truncated = truncated,
                };
            }

            // Collect observations only after every stepped agent's hooks have run so all
            // agents observe the same settled post-step scene state.
            foreach (var id in actions.Keys)
            {
                states[id].Observations = m_Bound[id].Observe();
            }

            return states;
        }

        void EnsureInitializedForOperation(string operation, string ownerTypeName)
        {
            if (!m_Initialized)
            {
                throw new InvalidOperationException(
                    $"Call {nameof(Initialize)} before {operation} {ownerTypeName}."
                );
            }

            if (HasStaleAgentConfiguration())
            {
                throw new InvalidOperationException(
                    $"Agent sensors or actuators changed on {ownerTypeName}; "
                        + $"call {nameof(Initialize)} before {operation}."
                );
            }
        }

        bool HasStaleAgentConfiguration()
        {
            foreach (var pair in m_AgentConfigVersions)
            {
                if (pair.Key != null && pair.Key.ConfigurationVersion != pair.Value)
                {
                    return true;
                }
            }

            return false;
        }

        List<KeyValuePair<string, ScholaAgent>> CollectAgentsUnderHost()
        {
            var collected = new List<KeyValuePair<string, ScholaAgent>>();
            if (!m_Host.gameObject.activeInHierarchy)
            {
                return collected;
            }

            foreach (var found in m_Host.GetComponents<ScholaAgent>())
            {
                collected.Add(new KeyValuePair<string, ScholaAgent>(null, found));
            }

            CollectAgentsInChildren(m_Host.transform, collected);
            return collected;
        }

        static void CollectAgentsInChildren(
            Transform parent,
            List<KeyValuePair<string, ScholaAgent>> results
        )
        {
            for (var i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i);
                if (
                    !child.gameObject.activeInHierarchy
                    || child.GetComponent<ScholaEnvironmentComponent>() != null
                )
                {
                    continue;
                }

                foreach (var found in child.GetComponents<ScholaAgent>())
                {
                    results.Add(new KeyValuePair<string, ScholaAgent>(null, found));
                }

                CollectAgentsInChildren(child, results);
            }
        }

        void BindAgents(
            IReadOnlyList<KeyValuePair<string, ScholaAgent>> slots,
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
                resolved = CollectAgentsUnderHost();
            }

            if (resolved == null || resolved.Count == 0)
            {
                throw new InvalidOperationException(
                    $"{ownerTypeName} on '{m_Host.name}' has no {nameof(ScholaAgent)}. "
                        + "Assign one or add one under this GameObject."
                );
            }

            var seenAgents = new HashSet<ScholaAgent>();
            foreach (var slot in resolved)
            {
                if (slot.Value == null)
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} on '{m_Host.name}' has an empty agent slot."
                    );
                }

                if (!seenAgents.Add(slot.Value))
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} agent '{slot.Value.name}' is registered more than once."
                    );
                }

                var id = string.IsNullOrWhiteSpace(slot.Key)
                    ? resolveBlankId(slot.Value)
                    : slot.Key;
                if (string.IsNullOrWhiteSpace(id))
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} on '{m_Host.name}' has an agent with an empty id. "
                            + "Assign a non-empty id or name the agent GameObject."
                    );
                }

                if (m_Bound.ContainsKey(id))
                {
                    throw new InvalidOperationException(
                        $"{ownerTypeName} on '{m_Host.name}' has two agents with id '{id}'. "
                            + "Give each agent a unique id."
                    );
                }

                m_Bound.Add(id, slot.Value);
            }

            if (
                m_Bound.Count > 1
                && m_Host.GetComponent<ScholaAgent>() == null
                && (
                    GetEnabledComponent<IReward>(m_Host.gameObject) != null
                    || GetEnabledComponent<IEpisodeStatus>(m_Host.gameObject) != null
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
            return GetEnabledComponent<T>(agent.gameObject)
                ?? FindHookInChildren<T>(agent.transform)
                ?? (
                    m_Bound.Count == 1
                        ? GetEnabledComponent<T>(m_Host.gameObject)
                            ?? FindHookInChildren<T>(m_Host.transform)
                        : null
                );
        }

        static T GetEnabledComponent<T>(GameObject gameObject)
            where T : class
        {
            foreach (var candidate in gameObject.GetComponents<T>())
            {
                if (candidate is UnityEngine.Object unityObject && unityObject == null)
                {
                    continue;
                }

                if (!(candidate is Behaviour behaviour) || behaviour.enabled)
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Depth-first search of active descendants for an enabled hook. A nested
        /// <see cref="ScholaAgent"/> owns its own reward and status, so its subtree is not
        /// searched for another agent.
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

                var hook = GetEnabledComponent<T>(child.gameObject) ?? FindHookInChildren<T>(child);
                if (hook != null)
                {
                    return hook;
                }
            }

            return null;
        }

        void CaptureStartupHierarchy(Transform root)
        {
            if (root == null)
            {
                return;
            }

            foreach (var target in root.GetComponentsInChildren<Transform>(true))
            {
                if (target == null || m_StartupPoseSnapshot.ContainsKey(target))
                {
                    continue;
                }

                m_StartupPoseSnapshot[target] = new TransformSnapshot
                {
                    Transform = target,
                    LocalPosition = target.localPosition,
                    LocalRotation = target.localRotation,
                    LocalScale = target.localScale,
                };
            }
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
                        foreach (
                            var transform in component.GetComponentsInChildren<Transform>(true)
                        )
                        {
                            CapturePose(transform, seen);
                        }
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

            if (m_StartupPoseSnapshot.TryGetValue(target, out var startupPose))
            {
                m_PoseSnapshot.Add(startupPose);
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
