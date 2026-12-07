// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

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

        struct BodySnapshot
        {
            public Rigidbody Body;
            public Vector3 Position,
                Velocity,
                AngularVelocity;
            public Quaternion Rotation;
            public bool Kinematic,
                Sleeping;

            public static BodySnapshot Capture(Rigidbody body) =>
                new BodySnapshot
                {
                    Body = body,
                    Position = body.position,
                    Rotation = body.rotation,
                    Velocity = body.linearVelocity,
                    AngularVelocity = body.angularVelocity,
                    Kinematic = body.isKinematic,
                    Sleeping = body.IsSleeping(),
                };

            public void Restore(bool pose)
            {
                if (Body == null)
                    return;
                // Toggling kinematic clears any native force accumulation from an aborted step.
                Body.isKinematic = true;
                if (pose)
                {
                    Body.position = Position;
                    Body.rotation = Rotation;
                }
                Body.isKinematic = Kinematic;
                if (!Kinematic)
                {
                    Body.linearVelocity = Velocity;
                    Body.angularVelocity = AngularVelocity;
                }
                if (Sleeping)
                    Body.Sleep();
                else
                    Body.WakeUp();
            }
        }

        readonly Dictionary<Rigidbody, BodySnapshot> m_Bodies =
            new Dictionary<Rigidbody, BodySnapshot>();
        readonly Dictionary<Rigidbody, BodySnapshot> m_Frozen =
            new Dictionary<Rigidbody, BodySnapshot>();
        readonly Dictionary<string, HashSet<Rigidbody>> m_AgentBodies =
            new Dictionary<string, HashSet<Rigidbody>>();
        readonly HashSet<string> m_Active = new HashSet<string>();
        public bool RequiresPhysicsStepping =>
            m_Bound.Values.Any(agent =>
                agent
                    .Actuators.OfType<IPhysicsActuator>()
                    .Any(actuator => actuator.Body != null && !(actuator is TeleportActuator))
            );
        public PhysicsScene PhysicsScene => m_Host.gameObject.scene.GetPhysicsScene();
        public IReadOnlyCollection<Rigidbody> PhysicsBodies => m_Bodies.Keys;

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
            SnapshotBodies();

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

            ReleasePhysics();
            RestorePoses();
            foreach (var body in m_Bodies.Values)
                body.Restore(true);
            m_Active.UnionWith(m_Bound.Keys);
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

            Physics.SyncTransforms();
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
            ValidateActions(actions, ownerTypeName);
            foreach (var pair in actions)
                m_Bound[pair.Key].Act(pair.Value);
            return CollectStates(actions);
        }

        public void ValidateActions(
            IReadOnlyDictionary<string, Point> actions,
            string ownerTypeName
        )
        {
            if (actions == null)
                throw new ArgumentNullException(nameof(actions));
            if (!m_Initialized)
                throw new InvalidOperationException(
                    $"Call Initialize before stepping {ownerTypeName}."
                );
            foreach (var pair in actions)
            {
                if (!m_Bound.TryGetValue(pair.Key, out var agent))
                    throw new ArgumentException($"Unknown agent id '{pair.Key}'.");
                if (pair.Value == null)
                    throw new ArgumentException($"Missing action for agent '{pair.Key}'.");
                agent.ValidateAction(pair.Value);
            }
        }

        public void ApplyActions(IReadOnlyDictionary<string, Point> actions, string ownerTypeName)
        {
            ValidateActions(actions, ownerTypeName);
            SetActiveAgents(actions.Keys);
            foreach (var pair in actions)
                m_Bound[pair.Key].Act(pair.Value);
        }

        public void ApplyPhysics(float deltaTime)
        {
            foreach (var id in m_Active)
            foreach (var actuator in m_Bound[id].Actuators.OfType<IPhysicsActuator>())
                actuator.ApplyPhysics(deltaTime);
        }

        public IReadOnlyDictionary<string, AgentState> CollectStates(
            IReadOnlyDictionary<string, Point> actions
        )
        {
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

        public void SetActiveAgents(IEnumerable<string> ids)
        {
            var active = new HashSet<string>(ids);
            if (active.Any(id => !m_Bound.ContainsKey(id)))
                throw new ArgumentException("Unknown active agent.");
            m_Active.Clear();
            m_Active.UnionWith(active);
            foreach (var pair in m_AgentBodies)
            foreach (var body in pair.Value)
            {
                if (body == null)
                    continue;
                if (active.Contains(pair.Key))
                {
                    if (m_Frozen.TryGetValue(body, out var state))
                    {
                        state.Restore(false);
                        m_Frozen.Remove(body);
                    }
                }
                else if (!m_Frozen.ContainsKey(body))
                {
                    m_Frozen.Add(body, BodySnapshot.Capture(body));
                    body.isKinematic = true;
                    foreach (var actuator in m_Bound[pair.Key].Actuators.OfType<IPhysicsActuator>())
                        actuator.ClearPhysicsAction();
                }
            }
        }

        public void ReleasePhysics()
        {
            foreach (var snapshot in m_Frozen.Values)
                snapshot.Restore(false);
            m_Frozen.Clear();
            m_Active.Clear();
            foreach (var agent in m_Bound.Values)
            foreach (var actuator in agent.Actuators.OfType<IPhysicsActuator>())
                actuator.ClearPhysicsAction();
        }

        void SnapshotBodies()
        {
            m_Bodies.Clear();
            m_AgentBodies.Clear();
            m_Active.Clear();
            foreach (var pair in m_Bound)
            {
                var bodies = new HashSet<Rigidbody>(
                    pair.Value.GetComponentsInChildren<Rigidbody>(true)
                        .Where(body => body.GetComponentInParent<ScholaAgent>() == pair.Value)
                );
                foreach (var actuator in pair.Value.Actuators.OfType<IPhysicsActuator>())
                    if (actuator.Body != null)
                        bodies.Add(actuator.Body);
                m_AgentBodies.Add(pair.Key, bodies);
                foreach (var body in bodies)
                {
                    if (m_Bodies.ContainsKey(body))
                        throw new InvalidOperationException(
                            "A Rigidbody cannot be controlled by multiple agents."
                        );
                    m_Bodies.Add(body, BodySnapshot.Capture(body));
                    CapturePose(
                        body.transform,
                        new HashSet<Transform>(m_PoseSnapshot.Select(pose => pose.Transform))
                    );
                }
            }
            m_Active.UnionWith(m_Bound.Keys);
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
                        if (actuator is RotationActuator rotation && rotation.AimTarget != null)
                            CapturePose(rotation.AimTarget, seen);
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
