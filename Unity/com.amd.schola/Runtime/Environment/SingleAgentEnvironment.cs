// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using UnityEngine;

namespace AMD.Schola
{
    /// <summary>
    /// User-facing single-agent environment. Assign exactly one <see cref="ScholaAgent"/>;
    /// training hosts resolve this view through <see cref="AsTrainingEnvironment"/>, which
    /// always wires the agent as <see cref="SingleAgentAdapter.DefaultAgentId"/>.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Schola/Single Agent Environment")]
    public sealed class SingleAgentEnvironment : ScholaEnvironmentComponent
    {
        [SerializeField, Tooltip("The one agent this environment trains.")]
        ScholaAgent m_Agent;

        SingleAgentAdapter m_Adapter;

        internal int ConfigVersion { get; private set; }

        /// <summary>The assigned agent, or null when none is set.</summary>
        public ScholaAgent Agent => m_Agent;

        /// <summary>Uses <paramref name="agent"/> as the only agent.</summary>
        public void SetAgent(ScholaAgent agent)
        {
            m_Agent = agent;
            ConfigVersion++;
            m_Adapter?.Invalidate();
        }

        /// <inheritdoc />
        public override IScholaEnvironment AsTrainingEnvironment()
        {
            return m_Adapter ??= new SingleAgentAdapter(this);
        }

        void Awake()
        {
            if (Application.isPlaying && m_Agent != null)
            {
                m_Adapter ??= new SingleAgentAdapter(this);
                m_Adapter.CaptureStartupPoses();
            }
        }

        void OnValidate()
        {
            if (!Application.isPlaying)
            {
                ConfigVersion++;
                m_Adapter?.Invalidate();
            }
            else if (m_Adapter != null && m_Adapter.IsInitialized)
            {
                Debug.LogWarning(
                    $"{nameof(SingleAgentEnvironment)} on '{name}' was validated in Play Mode "
                        + "while initialized; keeping the active binding. Call SetAgent or restart "
                        + "Play Mode to rebind.",
                    this
                );
            }

            WarnIfConflictingEnvironmentView();
        }
    }
}
