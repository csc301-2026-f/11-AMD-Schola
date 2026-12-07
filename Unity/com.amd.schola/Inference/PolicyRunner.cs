// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using Unity.InferenceEngine;
using UnityEngine;

namespace AMD.Schola
{
    /// <summary>
    /// Ready-made boilerplate for running a trained ONNX policy on one or more agents without
    /// Python. Assign either an <see cref="Environment"/> (for episode-aware inference with
    /// automatic resets) or <see cref="Agents"/> (for continuous observe-think-act stepping
    /// through <see cref="SimpleStepper"/>), plus a <see cref="Model"/>, and enter Play Mode.
    /// </summary>
    [AddComponentMenu("Schola/Policy Runner")]
    public sealed class PolicyRunner : MonoBehaviour
    {
        [
            SerializeField,
            Tooltip(
                "Optional environment to step with episode status and resets. When assigned, overrides Agents."
            )
        ]
        ScholaEnvironmentComponent m_Environment;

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
                "When driving an Environment, automatically reset when every agent finishes an episode."
            )
        ]
        bool m_AutoResetOnEpisodeEnd = true;

        [
            SerializeField,
            Min(0f),
            Tooltip("Seconds to wait before resetting a finished episode in Environment mode.")
        ]
        float m_ResetDelaySeconds;

        SentisPolicy m_Policy;
        IStepper m_Stepper;
        IScholaEnvironment m_TrainingEnvironment;
        readonly List<string> m_AgentIds = new List<string>();
        readonly Dictionary<string, Point> m_Observations = new Dictionary<string, Point>(
            StringComparer.Ordinal
        );
        readonly HashSet<string> m_FinishedAgents = new HashSet<string>(StringComparer.Ordinal);
        bool m_ResetPending;
        float m_ResetReadyTime;
        int m_FrameCounter;

        public ScholaEnvironmentComponent Environment
        {
            get { return m_Environment; }
            set { m_Environment = value; }
        }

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

        public bool AutoResetOnEpisodeEnd
        {
            get { return m_AutoResetOnEpisodeEnd; }
            set { m_AutoResetOnEpisodeEnd = value; }
        }

        public float ResetDelaySeconds
        {
            get { return m_ResetDelaySeconds; }
            set { m_ResetDelaySeconds = Mathf.Max(0f, value); }
        }

        public bool IsRunning => m_Stepper != null || m_TrainingEnvironment != null;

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

        void Update()
        {
            if (!IsRunning)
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
                var succeeded =
                    m_TrainingEnvironment != null ? StepEnvironment() : m_Stepper.Step();
                if (succeeded)
                {
                    return;
                }

                Debug.LogError($"{nameof(PolicyRunner)} on '{name}': Step failed, stopping.", this);
            }
            catch (Exception e)
            {
                // An agent, environment, or policy threw. Log it once and stop, instead of repeating every frame.
                Debug.LogException(e, this);
                Debug.LogError($"{nameof(PolicyRunner)} on '{name}': Step threw, stopping.", this);
            }

            StopRunning();
        }

        /// <summary>
        /// Loads the model and starts stepping the environment or agents. Called automatically on Start.
        /// </summary>
        /// <returns>False, with the reason logged, if the environment, agents, or model cannot be used.</returns>
        public bool StartRunning()
        {
            StopRunning();

            if (m_Environment != null)
            {
                return StartRunningEnvironment();
            }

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

            var policy = new SentisPolicy(m_Model, m_Backend);
            var stepper = new SimpleStepper();
            if (!stepper.Init(agents, policy))
            {
                // SimpleStepper and SentisPolicy already logged the reason.
                policy.Dispose();
                return false;
            }

            m_Policy = policy;
            m_Stepper = stepper;
            m_FrameCounter = 0;
            return true;
        }

        /// <summary>
        /// Stops stepping and frees the model.
        /// </summary>
        public void StopRunning()
        {
            m_Stepper = null;
            m_TrainingEnvironment = null;
            m_AgentIds.Clear();
            m_Observations.Clear();
            m_FinishedAgents.Clear();
            m_ResetPending = false;
            m_ResetReadyTime = 0f;

            if (m_Policy != null)
            {
                m_Policy.Dispose();
                m_Policy = null;
            }
        }

        bool StartRunningEnvironment()
        {
            if (m_Model == null)
            {
                Debug.LogError($"{nameof(PolicyRunner)} on '{name}': No model assigned.", this);
                return false;
            }

            IScholaEnvironment trainingEnvironment;
            IReadOnlyDictionary<string, InteractionDefinition> definitions;
            try
            {
                trainingEnvironment = m_Environment.AsTrainingEnvironment();
                definitions = trainingEnvironment.Initialize();
            }
            catch (Exception e)
            {
                Debug.LogException(e, this);
                Debug.LogError(
                    $"{nameof(PolicyRunner)} on '{name}': Failed to initialize environment.",
                    this
                );
                return false;
            }

            if (definitions == null || definitions.Count == 0)
            {
                Debug.LogError(
                    $"{nameof(PolicyRunner)} on '{name}': Environment declared no agents.",
                    this
                );
                return false;
            }

            InteractionDefinition sharedDefinition = null;
            var agentIds = new List<string>(definitions.Count);
            foreach (var pair in definitions)
            {
                agentIds.Add(pair.Key);
                if (sharedDefinition == null)
                {
                    sharedDefinition = pair.Value;
                }
            }

            var policy = new SentisPolicy(m_Model, m_Backend);
            if (!policy.Init(sharedDefinition))
            {
                policy.Dispose();
                return false;
            }

            IReadOnlyDictionary<string, InitialAgentState> initialStates;
            try
            {
                initialStates = trainingEnvironment.Reset();
            }
            catch (Exception e)
            {
                policy.Dispose();
                Debug.LogException(e, this);
                Debug.LogError(
                    $"{nameof(PolicyRunner)} on '{name}': Failed to reset environment.",
                    this
                );
                return false;
            }

            m_Policy = policy;
            m_TrainingEnvironment = trainingEnvironment;
            m_AgentIds.Clear();
            m_AgentIds.AddRange(agentIds);
            StoreInitialObservations(initialStates);
            m_FrameCounter = 0;
            return true;
        }

        bool StepEnvironment()
        {
            if (m_ResetPending)
            {
                if (m_ResetDelaySeconds > 0f && Time.time < m_ResetReadyTime)
                {
                    return true;
                }

                StoreInitialObservations(m_TrainingEnvironment.Reset());
            }

            var actions = new Dictionary<string, Point>(m_AgentIds.Count, StringComparer.Ordinal);
            foreach (var id in m_AgentIds)
            {
                if (m_FinishedAgents.Contains(id))
                {
                    continue;
                }

                if (
                    !m_Observations.TryGetValue(id, out var observation)
                    || !m_Policy.Think(observation, out var action)
                )
                {
                    Debug.LogError(
                        $"{nameof(PolicyRunner)} on '{name}': Policy failed to think for agent '{id}'.",
                        this
                    );
                    return false;
                }

                actions[id] = action;
            }

            if (actions.Count == 0)
            {
                return true;
            }

            var states = m_TrainingEnvironment.Step(actions);
            foreach (var pair in states)
            {
                m_Observations[pair.Key] = pair.Value.Observations;
                if (pair.Value.Terminated || pair.Value.Truncated)
                {
                    m_FinishedAgents.Add(pair.Key);
                }
            }

            if (m_FinishedAgents.Count >= m_AgentIds.Count)
            {
                if (m_AutoResetOnEpisodeEnd)
                {
                    if (m_ResetDelaySeconds <= 0f)
                    {
                        StoreInitialObservations(m_TrainingEnvironment.Reset());
                    }
                    else
                    {
                        m_ResetPending = true;
                        m_ResetReadyTime = Time.time + m_ResetDelaySeconds;
                    }
                }
                else
                {
                    StopRunning();
                }
            }

            return true;
        }

        void StoreInitialObservations(IReadOnlyDictionary<string, InitialAgentState> initialStates)
        {
            m_Observations.Clear();
            m_FinishedAgents.Clear();
            m_ResetPending = false;
            m_ResetReadyTime = 0f;

            if (initialStates == null)
            {
                return;
            }

            foreach (var pair in initialStates)
            {
                if (pair.Value != null)
                {
                    m_Observations[pair.Key] = pair.Value.Observations;
                }
            }
        }
    }
}
