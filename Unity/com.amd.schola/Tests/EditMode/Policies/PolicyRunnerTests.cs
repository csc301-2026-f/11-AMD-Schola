// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace AMD.Schola.Tests.Policies
{
    /// <summary>
    /// Tests the PolicyRunner boilerplate.
    /// </summary>
    public sealed class PolicyRunnerTests
    {
        const string ReachTargetPath =
            "Packages/com.amd.schola/Tests/EditMode/Policies/TestModels/reach_target.onnx";
        const string CartPolePath =
            "Packages/com.amd.schola/Tests/EditMode/Policies/TestModels/cartpole.onnx";

        GameObject m_AgentObject;
        GameObject m_TargetObject;
        GameObject m_RunnerObject;
        ScholaAgent m_Agent;
        PolicyRunner m_Runner;

        [SetUp]
        public void SetUp()
        {
            m_AgentObject = new GameObject("Agent");
            m_TargetObject = new GameObject("Target");

            var agentSensor = m_AgentObject.AddComponent<PositionSensor>();
            agentSensor.ObservationKey = "agent_position";
            var targetSensor = m_TargetObject.AddComponent<PositionSensor>();
            targetSensor.ObservationKey = "target_position";

            var actuator = m_AgentObject.AddComponent<TranslateActuator>();
            actuator.MaxDisplacement = 0.1f;

            m_Agent = m_AgentObject.AddComponent<ScholaAgent>();
            m_Agent.SetSensors(new[] { agentSensor, targetSensor });
            m_Agent.SetActuators(new[] { actuator });

            m_RunnerObject = new GameObject("Policy Runner");
            m_Runner = m_RunnerObject.AddComponent<PolicyRunner>();
            m_Runner.SetAgents(new[] { m_Agent });
        }

        [TearDown]
        public void TearDown()
        {
            // OnDestroy does not run for components destroyed in Edit Mode, so free the model here.
            m_Runner.StopRunning();
            Object.DestroyImmediate(m_RunnerObject);
            Object.DestroyImmediate(m_TargetObject);
            Object.DestroyImmediate(m_AgentObject);
        }

        [Test]
        public void StartRunning_WithMatchingModel_IsRunning()
        {
            m_Runner.Model = LoadModel(ReachTargetPath);

            Assert.That(m_Runner.StartRunning(), Is.True);
            Assert.That(m_Runner.IsRunning, Is.True);
        }

        [Test]
        public void StopRunning_StopsTheRunner()
        {
            m_Runner.Model = LoadModel(ReachTargetPath);
            Assert.That(m_Runner.StartRunning(), Is.True);

            m_Runner.StopRunning();

            Assert.That(m_Runner.IsRunning, Is.False);
        }

        [Test]
        public void Update_WithFramesPerStep_StepsOnlyEveryNthFrame()
        {
            m_AgentObject.transform.position = new Vector3(2f, 0f, 0f);
            m_Runner.Model = LoadModel(ReachTargetPath);
            m_Runner.FramesPerStep = 3;
            Assert.That(m_Runner.StartRunning(), Is.True);

            RunUpdate();
            RunUpdate();
            Assert.That(m_AgentObject.transform.position, Is.EqualTo(new Vector3(2f, 0f, 0f)));

            RunUpdate();
            Assert.That(m_AgentObject.transform.position, Is.Not.EqualTo(new Vector3(2f, 0f, 0f)));
        }

        [Test]
        public void FramesPerStep_BelowOne_IsClampedToOne()
        {
            m_Runner.FramesPerStep = 0;

            Assert.That(m_Runner.FramesPerStep, Is.EqualTo(1));
        }

        [Test]
        public void Update_WhenStepFails_StopsRunning()
        {
            m_Runner.Model = LoadModel(ReachTargetPath);
            Assert.That(m_Runner.StartRunning(), Is.True);

            Object.DestroyImmediate(m_Agent);

            LogAssert.Expect(LogType.Error, new Regex("All agents were destroyed"));
            LogAssert.Expect(LogType.Error, new Regex("Step failed, stopping"));
            RunUpdate();

            Assert.That(m_Runner.IsRunning, Is.False);
        }

        [Test]
        public void StartRunning_ModelForDifferentAgent_FailsWithClearError()
        {
            m_Runner.Model = LoadModel(CartPolePath);

            LogAssert.Expect(LogType.Error, new Regex("Model has no input named"));
            LogAssert.Expect(LogType.Error, new Regex("Policy could not be initialised"));
            Assert.That(m_Runner.StartRunning(), Is.False);
            Assert.That(m_Runner.IsRunning, Is.False);
        }

        [Test]
        public void StartRunning_NoModel_Fails()
        {
            LogAssert.Expect(LogType.Error, new Regex("No model assigned"));
            Assert.That(m_Runner.StartRunning(), Is.False);
        }

        [Test]
        public void StartRunning_NoAgents_Fails()
        {
            m_Runner.Model = LoadModel(ReachTargetPath);
            m_Runner.SetAgents(new ScholaAgent[0]);

            LogAssert.Expect(LogType.Error, new Regex("No agents assigned"));
            Assert.That(m_Runner.StartRunning(), Is.False);
        }

        // PolicyRunner.Update does not run in Edit Mode, so this drives the same
        // stepper/policy/agent loop directly. Without action clamping, the first step would
        // throw because TranslateActuator rejects the model's raw output (about +/-2).
        [Test]
        public void TrainedModel_MovesAgentToTarget_WithinActuatorBounds()
        {
            m_AgentObject.transform.position = new Vector3(2f, 0f, 0f);
            m_TargetObject.transform.position = Vector3.zero;

            var policy = new SentisPolicy(LoadModel(ReachTargetPath));
            try
            {
                var stepper = new SimpleStepper();
                Assert.That(stepper.Init(new List<IAgent> { m_Agent }, policy), Is.True);

                for (var i = 0; i < 60; i++)
                {
                    Assert.That(stepper.Step(), Is.True, $"Step {i} failed");
                }
            }
            finally
            {
                policy.Dispose();
            }

            Assert.That(
                Vector3.Distance(m_AgentObject.transform.position, Vector3.zero),
                Is.LessThan(0.5f)
            );
        }

        public sealed class TerminateAfterStepsStatus : MonoBehaviour, IEpisodeStatus
        {
            public int TerminateOnStep = 2;
            public int Steps;
            public int Resets;

            public void OnEpisodeReset()
            {
                Steps = 0;
                Resets++;
            }

            public void GetStatus(out bool terminated, out bool truncated)
            {
                Steps++;
                terminated = Steps >= TerminateOnStep;
                truncated = false;
            }
        }

        [Test]
        public void EnvironmentMode_StepsAndAutoResetsWhenEpisodeEnds()
        {
            var startPosition = new Vector3(2f, 0f, 0f);
            m_AgentObject.transform.position = startPosition;
            var environment = m_RunnerObject.AddComponent<SingleAgentEnvironment>();
            environment.SetAgent(m_Agent);
            var status = m_AgentObject.AddComponent<TerminateAfterStepsStatus>();
            status.TerminateOnStep = 2;

            m_Runner.Environment = environment;
            m_Runner.AutoResetOnEpisodeEnd = true;
            m_Runner.ResetDelaySeconds = 0f;
            m_Runner.Model = LoadModel(ReachTargetPath);

            Assert.That(m_Runner.StartRunning(), Is.True);
            Assert.That(status.Resets, Is.EqualTo(1));

            RunUpdate();
            Assert.That(m_AgentObject.transform.position, Is.Not.EqualTo(startPosition));
            Assert.That(status.Resets, Is.EqualTo(1));

            RunUpdate();
            Assert.That(status.Resets, Is.EqualTo(2));
            Assert.That(m_AgentObject.transform.position, Is.EqualTo(startPosition));
            Assert.That(m_Runner.IsRunning, Is.True);
        }

        [Test]
        public void EnvironmentMode_AutoResetDisabled_StopsWhenEpisodeEnds()
        {
            m_AgentObject.transform.position = new Vector3(2f, 0f, 0f);
            var environment = m_RunnerObject.AddComponent<SingleAgentEnvironment>();
            environment.SetAgent(m_Agent);
            var status = m_AgentObject.AddComponent<TerminateAfterStepsStatus>();
            status.TerminateOnStep = 1;

            m_Runner.Environment = environment;
            m_Runner.AutoResetOnEpisodeEnd = false;
            m_Runner.Model = LoadModel(ReachTargetPath);

            Assert.That(m_Runner.StartRunning(), Is.True);

            RunUpdate();
            Assert.That(m_Runner.IsRunning, Is.False);
        }

        // Update is private and Unity does not call it in Edit Mode, so call it directly.
        void RunUpdate()
        {
            typeof(PolicyRunner)
                .GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(m_Runner, null);
        }

        static ModelAsset LoadModel(string path)
        {
            var model = AssetDatabase.LoadAssetAtPath<ModelAsset>(path);
            Assert.That(model, Is.Not.Null, $"Test model missing at {path}");
            return model;
        }
    }
}
