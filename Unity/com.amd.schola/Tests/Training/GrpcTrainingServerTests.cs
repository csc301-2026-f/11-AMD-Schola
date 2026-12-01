// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using AMD.Schola.Training;
using Grpc.Core;
using NUnit.Framework;
using UnityEngine;

namespace AMD.Schola.Tests.Training
{
    public sealed class GrpcTrainingServerTests
    {
        static ScholaAgent AddTranslateAgent(GameObject parent, string name, string observationKey)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform);
            var sensor = go.AddComponent<PositionSensor>();
            sensor.ObservationKey = observationKey;
            var actuator = go.AddComponent<TranslateActuator>();
            actuator.MaxDisplacement = 1;
            var agent = go.AddComponent<ScholaAgent>();
            agent.SetSensors(new[] { sensor });
            agent.SetActuators(new[] { actuator });
            return agent;
        }

        static void SetSerializedField(object target, string fieldName, object value)
        {
            var field = target
                .GetType()
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(target, value);
        }

        static void AssumeNativeGrpcLoads()
        {
            if (
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            )
            {
                Assert.Ignore(
                    "Grpc.Core 2.46.6 ships osx-x64 only; run the Editor under Rosetta "
                        + "or use a linux/windows CI host for native GymService tests."
                );
            }
        }

        static T Exchange<T>(
            GrpcTrainingServer server,
            Func<global::Schola.GymService.GymServiceClient, AsyncUnaryCall<T>> call
        )
        {
            var channel = new Channel("127.0.0.1", server.BoundPort, ChannelCredentials.Insecure);
            try
            {
                var client = new global::Schola.GymService.GymServiceClient(channel);
                var reply = call(client).ResponseAsync;
                var timer = Stopwatch.StartNew();
                while (!reply.IsCompleted && timer.Elapsed.TotalSeconds < 5)
                {
                    server.PumpRequests();
                    Thread.Sleep(1);
                }
                Assert.That(reply.IsCompleted, Is.True, "gRPC call did not complete");
                return reply.GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    channel.ShutdownAsync().Wait(1000);
                }
                catch
                {
                    // Ignore shutdown races after StopServer.
                }
            }
        }

        [Test]
        public void ResolvePort_FallsBackWhenFlagMissing()
        {
            Assert.That(GrpcTrainingServer.ResolvePort(8000), Is.EqualTo(8000));
        }

        static string DefinitionIds(GrpcTrainingServer server)
        {
            AssumeNativeGrpcLoads();
            Exchange(
                server,
                client =>
                    client.StartGymConnectorAsync(new global::Schola.GymConnectorStartRequest())
            );
            var definition = Exchange(
                server,
                client =>
                    client.RequestTrainingDefinitionAsync(
                        new global::Schola.TrainingDefinitionRequest()
                    )
            );
            Assert.That(definition.EnvironmentDefinitions, Has.Count.EqualTo(1));
            var ids = new List<string>(
                definition.EnvironmentDefinitions[0].AgentDefinitions.Keys
            );
            ids.Sort(StringComparer.Ordinal);
            return string.Join(",", ids);
        }

        [Test]
        public void StartServer_WithoutAnEnvironment_Throws()
        {
            var go = new GameObject("GrpcNoEnvironment");
            var server = go.AddComponent<GrpcTrainingServer>();
            try
            {
                Assert.Throws<InvalidOperationException>(() => server.StartServer());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void StartServer_UnassignedUsesTheEnvironmentAndAgentsOnItsGameObject()
        {
            AssumeNativeGrpcLoads();

            var go = new GameObject("GrpcResolveOwn");
            AddTranslateAgent(go, "Agent", "position");
            go.AddComponent<ScholaEnvironment>();
            var server = go.AddComponent<GrpcTrainingServer>();
            SetSerializedField(server, "m_Port", 0);
            try
            {
                try
                {
                    server.StartServer();
                }
                catch (DllNotFoundException error)
                {
                    Assert.Fail("Native grpc_csharp_ext failed to load: " + error.Message);
                }
                catch (TypeInitializationException error)
                    when (error.InnerException is DllNotFoundException)
                {
                    Assert.Fail(
                        "Native grpc_csharp_ext failed to load: " + error.InnerException.Message
                    );
                }

                Assert.That(DefinitionIds(server), Is.EqualTo(ScholaEnvironment.DefaultAgentId));
            }
            finally
            {
                server.StopServer();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void StartServer_UsesAssignedEnvironmentBeforeTheOneOnItsGameObject()
        {
            AssumeNativeGrpcLoads();

            var go = new GameObject("GrpcResolveAssigned");
            var other = new GameObject("GrpcAssignedEnvironment");
            go.AddComponent<ScholaEnvironment>()
                .SetAgents(
                    new[]
                    {
                        new KeyValuePair<string, ScholaAgent>(
                            "own",
                            AddTranslateAgent(go, "Own", "position")
                        ),
                    }
                );
            var assigned = other.AddComponent<ScholaEnvironment>();
            assigned.SetAgents(
                new[]
                {
                    new KeyValuePair<string, ScholaAgent>(
                        "assigned",
                        AddTranslateAgent(other, "Assigned", "position")
                    ),
                }
            );
            var server = go.AddComponent<GrpcTrainingServer>();
            SetSerializedField(server, "m_Environment", assigned);
            SetSerializedField(server, "m_Port", 0);
            try
            {
                try
                {
                    server.StartServer();
                }
                catch (DllNotFoundException error)
                {
                    Assert.Fail("Native grpc_csharp_ext failed to load: " + error.Message);
                }
                catch (TypeInitializationException error)
                    when (error.InnerException is DllNotFoundException)
                {
                    Assert.Fail(
                        "Native grpc_csharp_ext failed to load: " + error.InnerException.Message
                    );
                }

                Assert.That(DefinitionIds(server), Is.EqualTo("assigned"));
            }
            finally
            {
                server.StopServer();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void StartServer_ServesMultiAgentEnvironmentOverGymService()
        {
            AssumeNativeGrpcLoads();

            var go = new GameObject("GrpcMultiAgentDefinition");
            var agentA = AddTranslateAgent(go, "A", "position");
            var agentB = AddTranslateAgent(go, "B", "position");
            var environment = go.AddComponent<ScholaEnvironment>();
            environment.SetAgents(
                new[]
                {
                    new KeyValuePair<string, ScholaAgent>("agent_0", agentA),
                    new KeyValuePair<string, ScholaAgent>("agent_1", agentB),
                }
            );
            var server = go.AddComponent<GrpcTrainingServer>();
            try
            {
                try
                {
                    server.StartServer(environment, 0);
                }
                catch (DllNotFoundException error)
                {
                    Assert.Fail("Native grpc_csharp_ext failed to load: " + error.Message);
                }
                catch (TypeInitializationException error)
                    when (error.InnerException is DllNotFoundException)
                {
                    Assert.Fail(
                        "Native grpc_csharp_ext failed to load: " + error.InnerException.Message
                    );
                }

                Assert.That(DefinitionIds(server), Is.EqualTo("agent_0,agent_1"));
            }
            finally
            {
                server.StopServer();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void StartStop_DefinitionResetAndStep_OverLoopbackGymService()
        {
            AssumeNativeGrpcLoads();

            var go = new GameObject("GrpcLoopback");
            var agent = AddTranslateAgent(go, "Agent", "position");
            var environment = go.AddComponent<ScholaEnvironment>();
            environment.SetAgent(agent);
            var server = go.AddComponent<GrpcTrainingServer>();
            try
            {
                try
                {
                    server.StartServer(environment, 0);
                }
                // Every Editor platform except osx-arm64 ships a native library, so a load
                // failure is a packaging bug rather than a reason to skip.
                catch (DllNotFoundException error)
                {
                    Assert.Fail("Native grpc_csharp_ext failed to load: " + error.Message);
                }
                catch (TypeInitializationException error)
                    when (error.InnerException is DllNotFoundException)
                {
                    Assert.Fail(
                        "Native grpc_csharp_ext failed to load: " + error.InnerException.Message
                    );
                }

                Assert.That(server.IsRunning, Is.True);
                Assert.That(server.BoundPort, Is.GreaterThan(0));

                Exchange(
                    server,
                    client =>
                        client.StartGymConnectorAsync(new global::Schola.GymConnectorStartRequest())
                );

                var definition = Exchange(
                    server,
                    client =>
                        client.RequestTrainingDefinitionAsync(
                            new global::Schola.TrainingDefinitionRequest()
                        )
                );
                Assert.That(definition.EnvironmentDefinitions, Has.Count.EqualTo(1));
                Assert.That(
                    definition
                        .EnvironmentDefinitions[0]
                        .AgentDefinitions.ContainsKey("SingleAgent"),
                    Is.True
                );

                var resetState = Exchange(
                    server,
                    client =>
                    {
                        var update = new global::Schola.StateUpdate
                        {
                            Status = global::Schola.CommunicatorStatus.Good,
                            Reset = new global::Schola.Reset(),
                        };
                        update.Reset.Environments[0] = new global::Schola.EnvironmentSettings();
                        return client.UpdateStateAsync(update);
                    }
                );
                Assert.That(resetState.InitialState, Is.Not.Null);
                Assert.That(
                    resetState
                        .InitialState.EnvironmentStates[0]
                        .AgentStates.ContainsKey("SingleAgent"),
                    Is.True
                );

                var stepState = Exchange(
                    server,
                    client =>
                    {
                        var translate = new global::Schola.Point
                        {
                            BoxPoint = new global::Schola.BoxPoint(),
                        };
                        translate.BoxPoint.Values.AddRange(new[] { 0.1f, 0f, 0f });
                        translate.BoxPoint.Shape.Add(3);
                        var action = new global::Schola.Point
                        {
                            DictPoint = new global::Schola.DictPoint(),
                        };
                        action.DictPoint.Values["translate"] = translate;
                        var step = new global::Schola.Step();
                        var envStep = new global::Schola.EnvironmentStep();
                        envStep.Updates["SingleAgent"] = action;
                        step.Environments.Add(envStep);
                        return client.UpdateStateAsync(
                            new global::Schola.StateUpdate
                            {
                                Status = global::Schola.CommunicatorStatus.Good,
                                Step = step,
                            }
                        );
                    }
                );
                Assert.That(stepState.TrainingState, Is.Not.Null);
                Assert.That(
                    stepState
                        .TrainingState.EnvironmentStates[0]
                        .AgentStates.ContainsKey("SingleAgent"),
                    Is.True
                );

                Exchange(
                    server,
                    client =>
                        client.UpdateStateAsync(
                            new global::Schola.StateUpdate
                            {
                                Status = global::Schola.CommunicatorStatus.Closed,
                            }
                        )
                );

                server.StopServer();
                Assert.That(server.IsRunning, Is.False);
            }
            finally
            {
                server.StopServer();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}
