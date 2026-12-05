// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using AMD.Schola;
using NUnit.Framework;
using UnityEngine;

namespace AMD.Schola.Tests.Environment
{
    public sealed class SingleAgentEnvironmentTests
    {
        GameObject m_Root;
        SingleAgentEnvironment m_Environment;

        [SetUp]
        public void SetUp()
        {
            m_Root = new GameObject("SingleAgentEnvironment");
            m_Environment = m_Root.AddComponent<SingleAgentEnvironment>();

            var agentGo = new GameObject("ScholaAgent");
            agentGo.transform.SetParent(m_Root.transform);
            agentGo.transform.localPosition = ScholaEnvironmentTestFixture.StartPose;

            var sensor = agentGo.AddComponent<PositionSensor>();
            sensor.ObservationKey = ScholaEnvironmentTestFixture.PositionKey;
            var actuator = agentGo.AddComponent<TranslateActuator>();
            actuator.ActionKey = ScholaEnvironmentTestFixture.TranslateKey;
            agentGo.AddComponent<ScholaEnvironmentTestFixture.ScriptedReward>();
            agentGo.AddComponent<ScholaEnvironmentTestFixture.ScriptedEpisodeStatus>();

            var agent = agentGo.AddComponent<ScholaAgent>();
            agent.SetSensors(new[] { sensor });
            agent.SetActuators(new[] { actuator });

            m_Environment.SetAgent(agent);
        }

        [TearDown]
        public void TearDown()
        {
            if (m_Root != null)
                UnityEngine.Object.DestroyImmediate(m_Root);
        }

        [Test]
        public void Initialize_KeysAgentAsDefaultAgentId()
        {
            var definitions = m_Environment.AsTrainingEnvironment().Initialize();

            Assert.That(
                definitions.Keys,
                Is.EquivalentTo(new[] { SingleAgentAdapter.DefaultAgentId })
            );
        }

        [Test]
        public void Initialize_WithoutAgent_Throws()
        {
            var empty = new GameObject("EmptySingleAgentEnvironment");
            try
            {
                var environment = empty.AddComponent<SingleAgentEnvironment>();

                Assert.Throws<InvalidOperationException>(
                    () => environment.AsTrainingEnvironment().Initialize()
                );
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(empty);
            }
        }
    }
}
