// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using AMD.Schola.Training;
using NUnit.Framework;

namespace AMD.Schola.Tests.Training
{
    public sealed class ProtoTrainingMapperTests
    {
        [Test]
        public void BoxPoint_RoundTripsThroughProto()
        {
            var original = new[]
            {
                new TrainingNode
                {
                    parent = -1,
                    kind = "box",
                    values = new[] { 1f, 2f, 3f },
                    shape = new[] { 3 },
                },
            };

            var proto = ProtoTrainingMapper.ToProtoPoint(original);
            var restored = ProtoTrainingMapper.FromProtoPoint(proto);

            Assert.That(restored, Has.Length.EqualTo(1));
            Assert.That(restored[0].kind, Is.EqualTo("box"));
            Assert.That(restored[0].values, Is.EqualTo(new[] { 1f, 2f, 3f }));
            Assert.That(restored[0].shape, Is.EqualTo(new[] { 3 }));
        }

        [Test]
        public void TrainingDefinition_MapsAgentSpaces()
        {
            var agents = new[]
            {
                new TrainingAgentDefinition
                {
                    id = "agent_0",
                    observationSpace = new[]
                    {
                        new TrainingNode
                        {
                            parent = -1,
                            kind = "box",
                            dimensions = new[]
                            {
                                new TrainingDimension
                                {
                                    hasLow = true,
                                    low = -1,
                                    hasHigh = true,
                                    high = 1,
                                },
                            },
                        },
                    },
                    actionSpace = new[]
                    {
                        new TrainingNode
                        {
                            parent = -1,
                            kind = "discrete",
                            high = 2,
                        },
                    },
                },
            };

            var definition = ProtoTrainingMapper.ToTrainingDefinition(agents);

            Assert.That(definition.EnvironmentDefinitions, Has.Count.EqualTo(1));
            Assert.That(
                definition.EnvironmentDefinitions[0].AgentDefinitions.ContainsKey("agent_0"),
                Is.True
            );
            var agent = definition.EnvironmentDefinitions[0].AgentDefinitions["agent_0"];
            Assert.That(agent.ObsSpace.BoxSpace, Is.Not.Null);
            Assert.That(agent.ActionSpace.DiscreteSpace, Is.Not.Null);
            Assert.That(agent.ActionSpace.DiscreteSpace.High, Is.EqualTo(2));
        }
    }
}
