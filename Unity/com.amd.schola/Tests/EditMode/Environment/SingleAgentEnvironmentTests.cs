// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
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

                Assert.Throws<InvalidOperationException>(() =>
                    environment.AsTrainingEnvironment().Initialize()
                );
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(empty);
            }
        }

        [Test]
        public void Reset_BeforeInitialize_Throws()
        {
            Assert.Throws<InvalidOperationException>(() =>
                m_Environment.AsTrainingEnvironment().Reset()
            );
        }

        [Test]
        public void Initialize_AgentWithoutSensors_Throws()
        {
            m_Environment.Agent.SetSensors(Array.Empty<ISensor>());

            Assert.Throws<InvalidOperationException>(() =>
                m_Environment.AsTrainingEnvironment().Initialize()
            );
        }

        [Test]
        public void Initialize_AgentWithoutActuators_Throws()
        {
            m_Environment.Agent.SetActuators(Array.Empty<IActuator>());

            Assert.Throws<InvalidOperationException>(() =>
                m_Environment.AsTrainingEnvironment().Initialize()
            );
        }

        [Test]
        public void ExternalSingleAgentAdapter_InvalidatesWhenSetAgentCalled()
        {
            var adapter = new SingleAgentAdapter(m_Environment);
            adapter.Initialize();

            var secondGo = new GameObject("SecondAgent");
            secondGo.transform.SetParent(m_Root.transform);
            var secondSensor = secondGo.AddComponent<PositionSensor>();
            secondSensor.ObservationKey = "second_position";
            var secondActuator = secondGo.AddComponent<TranslateActuator>();
            secondActuator.ActionKey = ScholaEnvironmentTestFixture.TranslateKey;
            secondGo.AddComponent<ScholaEnvironmentTestFixture.ScriptedReward>();
            secondGo.AddComponent<ScholaEnvironmentTestFixture.ScriptedEpisodeStatus>();
            var secondAgent = secondGo.AddComponent<ScholaAgent>();
            secondAgent.SetSensors(new[] { secondSensor });
            secondAgent.SetActuators(new[] { secondActuator });

            m_Environment.SetAgent(secondAgent);

            var action = new Dictionary<string, Point>
            {
                [SingleAgentAdapter.DefaultAgentId] = new DictPoint
                {
                    Points =
                    {
                        [ScholaEnvironmentTestFixture.TranslateKey] = new BoxPoint
                        {
                            Values = { 0f, 0f, 0f },
                        },
                    },
                },
            };
            Assert.Throws<InvalidOperationException>(() => adapter.Step(action));

            var definitions = adapter.Initialize();
            var obsSpace = (DictSpace)
                definitions[SingleAgentAdapter.DefaultAgentId].ObservationSpace;
            Assert.That(obsSpace.Spaces.ContainsKey("second_position"), Is.True);
        }
    }
}
