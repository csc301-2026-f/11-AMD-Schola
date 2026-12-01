// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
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

        void Update()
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

            var first = (ScholaAgent)agents[0];
            var definition = new InteractionDefinition(first.Define(), first.DefineActionSpace());

            var policy = new SentisPolicy(m_Model, m_Backend);
            if (!policy.Init(definition))
            {
                // SentisPolicy already logged why the model does not fit the agent.
                policy.Dispose();
                return false;
            }

            var stepper = new SimpleStepper();
            if (!stepper.Init(agents, policy))
            {
                // SimpleStepper already logged the reason.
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

            if (m_Policy != null)
            {
                m_Policy.Dispose();
                m_Policy = null;
            }
        }
    }
}
