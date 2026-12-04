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
    }
}
