// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Unity.InferenceEngine;
using UnityEngine;

namespace AMD.Schola
{
    /// <summary>
    /// Ready-made boilerplate for running a trained ONNX policy on one or more agents without
    /// Python. Assign the agents and the model in the Inspector and enter Play Mode. Every N
    /// frames it runs one observe, think, act cycle through a <see cref="SimpleStepper"/>.
    /// </summary>
    public sealed class PolicyRunner : MonoBehaviour
    {
        [SerializeField]
        List<ScholaAgent> m_Agents = new List<ScholaAgent>();

        [SerializeField]
        ModelAsset m_Model;

        [SerializeField]
        BackendType m_Backend = BackendType.CPU;

        [SerializeField, Min(1)]
        int m_FramesPerStep = 1;

        [
            SerializeField,
            Tooltip(
                "Use FixedUpdate and apply held Rigidbody commands each tick. Enable for physics actuators."
            )
        ]
        bool m_PhysicsStepping;
        bool m_RunningPhysics;
        IPhysicsActuator[] m_PhysicsActuators = Array.Empty<IPhysicsActuator>();
        IDisposable m_PhysicsLease;
        public bool PhysicsStepping
        {
            get => m_PhysicsStepping;
            set
            {
                if (IsRunning)
                    throw new InvalidOperationException(
                        "Stop the runner before changing its clock."
                    );
                m_PhysicsStepping = value;
            }
        }
        SentisPolicy m_Policy;
        IStepper m_Stepper;
        int m_FrameCounter;

        public IReadOnlyList<ScholaAgent> Agents => m_Agents;

        public ModelAsset Model
        {
            get { return m_Model; }
            set { m_Model = value; }
        }

        public BackendType Backend
        {
            get { return m_Backend; }
            set { m_Backend = value; }
        }

        /// <summary>
        /// How many frames pass between two steps. 1 steps every frame.
        /// </summary>
        public int FramesPerStep
        {
            get { return m_FramesPerStep; }
            set { m_FramesPerStep = Mathf.Max(1, value); }
        }

        public bool IsRunning => m_Stepper != null;

        public void SetAgents(IEnumerable<ScholaAgent> agents)
        {
            m_Agents = new List<ScholaAgent>(agents);
        }

        void Start()
        {
            StartRunning();
        }

        void OnDestroy()
        {
            StopRunning();
        }

        void OnDisable() => StopRunning();

        void Update()
        {
            if (!m_RunningPhysics)
                RunStep();
        }

        void FixedUpdate()
        {
            if (!m_RunningPhysics || m_Stepper == null)
                return;
            RunStep();
            if (m_Stepper != null)
                foreach (var actuator in m_PhysicsActuators)
                {
                    // A removed agent must not keep driving its surviving Rigidbody.
                    if (m_Agents.Any(a => a != null && a.Actuators.Contains((IActuator)actuator)))
                        actuator.ApplyPhysics(Time.fixedDeltaTime);
                    else
                        actuator.ClearPhysicsAction();
                }
        }

        void RunStep()
        {
            if (m_Stepper == null)
            {
                return;
            }

            m_FrameCounter++;
            if (m_FrameCounter < m_FramesPerStep)
            {
                return;
            }

            m_FrameCounter = 0;

            try
            {
                if (m_Stepper.Step())
                {
                    return;
                }

                Debug.LogError($"{nameof(PolicyRunner)} on '{name}': Step failed, stopping.", this);
            }
            catch (Exception e)
            {
                // An agent or policy threw. Log it once and stop, instead of repeating every frame.
                Debug.LogException(e, this);
                Debug.LogError($"{nameof(PolicyRunner)} on '{name}': Step threw, stopping.", this);
            }

            StopRunning();
        }

        /// <summary>
        /// Loads the model and starts stepping the agents. Called automatically on Start.
        /// </summary>
        /// <returns>False, with the reason logged, if the agents or the model cannot be used.</returns>
        public bool StartRunning()
        {
            StopRunning();

            var agents = new List<IAgent>();
            foreach (var agent in m_Agents)
            {
                if (agent != null)
                {
                    agents.Add(agent);
                }
            }

            if (agents.Count == 0)
            {
                Debug.LogError($"{nameof(PolicyRunner)} on '{name}': No agents assigned.", this);
                return false;
            }

            if (m_Model == null)
            {
                Debug.LogError($"{nameof(PolicyRunner)} on '{name}': No model assigned.", this);
                return false;
            }

            try
            {
                var physicsActuators = m_Agents
                    .Where(a => a != null)
                    .SelectMany(a => a.Actuators)
                    .OfType<IPhysicsActuator>()
                    .Distinct()
                    .ToArray();
                if (!m_PhysicsStepping && physicsActuators.Any(a => a.Body != null))
                    throw new InvalidOperationException(
                        "Enable Physics Stepping on Policy Runner for Rigidbody actuators."
                    );
                // Acquire before initialization, which clears held actuator commands.
                // A rejected runner must never change an existing owner's commands.
                if (m_PhysicsStepping)
                    m_PhysicsLease = PhysicsStepCoordinator.AcquireInference(
                        physicsActuators.Select(a => a.Body),
                        this
                    );
                m_PhysicsActuators = physicsActuators;
                foreach (var agent in m_Agents.Where(a => a != null))
                {
                    foreach (var sensor in agent.Sensors)
                        sensor?.InitSensor();
                    foreach (var actuator in agent.Actuators)
                        actuator?.InitActuator();
                }
                m_RunningPhysics = m_PhysicsStepping;
            }
            catch (Exception error)
            {
                StopRunning();
                Debug.LogError(
                    $"Policy Runner could not initialize components: {error.Message}",
                    this
                );
                return false;
            }
            var policy = new SentisPolicy(m_Model, m_Backend);
            try
            {
                var stepper = new SimpleStepper();
                if (!stepper.Init(agents, policy))
                {
                    policy.Dispose();
                    StopRunning();
                    return false;
                }
                m_Policy = policy;
                m_Stepper = stepper;
                m_FrameCounter = m_RunningPhysics ? m_FramesPerStep - 1 : 0;
                return true;
            }
            catch (Exception error)
            {
                policy.Dispose();
                StopRunning();
                Debug.LogError(
                    $"Policy Runner could not initialize its policy: {error.Message}",
                    this
                );
                return false;
            }
        }

        /// <summary>
        /// Stops stepping and frees the model.
        /// </summary>
        public void StopRunning()
        {
            m_Stepper = null;
            foreach (var actuator in m_PhysicsActuators)
                actuator.ClearPhysicsAction();
            m_PhysicsActuators = Array.Empty<IPhysicsActuator>();
            m_PhysicsLease?.Dispose();
            m_PhysicsLease = null;
            m_RunningPhysics = false;

            if (m_Policy != null)
            {
                m_Policy.Dispose();
                m_Policy = null;
            }
        }
    }
}
