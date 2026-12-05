// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using UnityEngine;

namespace AMD.Schola
{
    /// <summary>
    /// Marker base for user-facing environment views that training hosts can resolve to
    /// <see cref="IScholaEnvironment"/> via <see cref="AsTrainingEnvironment"/>.
    /// </summary>
    public abstract class ScholaEnvironmentComponent : MonoBehaviour
    {
        /// <summary>
        /// Returns the training-facing environment for this view. Single-agent views wrap
        /// themselves in a <see cref="SingleAgentAdapter"/>; multi-agent views return
        /// themselves.
        /// </summary>
        public abstract IScholaEnvironment AsTrainingEnvironment();

        /// <summary>
        /// Logs an error when both a single-agent and a multi-agent view are on this
        /// GameObject. Training hosts that fall back to
        /// <c>GetComponent&lt;ScholaEnvironmentComponent&gt;()</c> would otherwise pick
        /// one arbitrarily.
        /// </summary>
        protected void WarnIfConflictingEnvironmentView()
        {
            var single = GetComponent<SingleAgentEnvironment>();
            var multi = GetComponent<MultiAgentEnvironment>();
            if (single == null || multi == null)
            {
                return;
            }

            Debug.LogError(
                $"{nameof(SingleAgentEnvironment)} and {nameof(MultiAgentEnvironment)} "
                    + $"cannot both be on '{name}'. Remove one so training hosts can resolve "
                    + "the environment unambiguously.",
                this
            );
        }
    }
}
