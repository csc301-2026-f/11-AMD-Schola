// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.
using System.Collections.Generic;
using AMD.Schola;
using AMD.Schola.Samples.TrainingDemo.Editor;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AMD.Schola.Samples.TrainingDemo.Tests
{
    public sealed class DangerZoneTests
    {
        IScholaEnvironment m_Environment;
        DangerZoneTask m_Task;

        [SetUp]
        public void Setup()
        {
            // UnityTest resumes setup after the Play Mode domain reload.
            if (Application.isPlaying)
                return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var component = DangerZoneSceneBuilder.Populate(false);
            m_Task = component.GetComponent<DangerZoneTask>();
            m_Environment = component.AsTrainingEnvironment();
            m_Environment.Initialize();
            m_Environment.Reset();
        }

        [UnityEngine.TestTools.UnityTearDown]
        public System.Collections.IEnumerator Cleanup()
        {
            if (Application.isPlaying)
                yield return new UnityEngine.TestTools.ExitPlayMode();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        const string Id = SingleAgentAdapter.DefaultAgentId;

        AgentState Step(Point action) =>
            m_Environment.Step(new Dictionary<string, Point> { [Id] = action })[Id];

        static Point Action(float x, float y, float z)
        {
            var value = new BoxPoint();
            value.Values.AddRange(new[] { x, y, z });
            var point = new DictPoint();
            point.Points["translate"] = value;
            return point;
        }

        [Test]
        public void Reset_RandomizesOncePerEpisodeAndPublishesMatchingObservations()
        {
            Assert.That(m_Task.Episodes, Is.EqualTo(1));
            var previous = m_Task.Target.position;
            var initial = m_Environment.Reset()[Id];
            Assert.That(m_Task.Episodes, Is.EqualTo(2));
            Assert.That(m_Task.Target.position, Is.Not.EqualTo(previous));
            Assert.That(m_Task.Agent.position.x, Is.EqualTo(-2f));
            Assert.That(m_Task.Target.position.x, Is.EqualTo(2f));
            Assert.That(((DictPoint)initial.Observations).Points.Count, Is.EqualTo(3));
        }

        [Test]
        public void SweptHazard_PreventsJumpingAcrossAndTerminatesWithPenalty()
        {
            m_Task.Agent.position = new Vector3(-0.9f, 0.25f, 0f);
            m_Task.ComputeReward(); // Establish a safe previous position.
            m_Task.Agent.position = new Vector3(0.9f, 0.25f, 0f);
            var state = Step(Action(0, 0, 0));
            Assert.That(state.Terminated, Is.True);
            Assert.That(m_Task.LastResult, Is.EqualTo("Entered danger zone"));
            Assert.That(state.Reward, Is.LessThan(0));
            Assert.That(m_Task.Failures, Is.EqualTo(1));
        }

        [TestCase(0f, 1f)]
        [TestCase(65f, 1f)]
        [TestCase(35f, 2f)]
        public void RootTransform_ResetProjectionAndRewardFollowArena(float yaw, float scale)
        {
            var root = TransformArena(yaw, scale);
            for (var episode = 0; episode < 2; episode++)
            {
                var initial = m_Environment.Reset()[Id];
                var agent = root.InverseTransformPoint(m_Task.Agent.position);
                var target = root.InverseTransformPoint(m_Task.Target.position);
                Assert.That(agent.x, Is.EqualTo(-2f).Within(0.0001f));
                Assert.That(agent.y, Is.EqualTo(0.25f).Within(0.0001f));
                Assert.That(agent.z, Is.InRange(-1.6f, 1.6f));
                Assert.That(target.x, Is.EqualTo(2f).Within(0.0001f));
                Assert.That(target.y, Is.EqualTo(0.25f).Within(0.0001f));
                Assert.That(target.z, Is.InRange(-1.6f, 1.6f));
                var observations = ((DictPoint)initial.Observations).Points;
                AssertWorldObservation(observations["agent_position"], m_Task.Agent.position);
                AssertWorldObservation(observations["target_position"], m_Task.Target.position);
                AssertWorldObservation(observations["danger_position"], m_Task.Danger.position);

                var normal = root.TransformVector(Vector3.up * 0.02f);
                var state = Step(Action(normal.x, normal.y, normal.z));
                Assert.That(state.Terminated, Is.False);
                Assert.That(state.Truncated, Is.False);
                Assert.That(state.Reward, Is.EqualTo(-0.005f).Within(0.0001f));
                var projected = root.InverseTransformPoint(m_Task.Agent.position);
                Assert.That(Vector3.Distance(agent, projected), Is.LessThan(0.0001f));

                var delta = root.TransformVector(Vector3.right * 0.02f);
                state = Step(Action(delta.x, delta.y, delta.z));
                var expectedReward =
                    Vector2.Distance(new Vector2(agent.x, agent.z), new Vector2(target.x, target.z))
                    - Vector2.Distance(
                        new Vector2(agent.x + 0.02f, agent.z),
                        new Vector2(target.x, target.z)
                    )
                    - 0.005f;
                Assert.That(state.Reward, Is.EqualTo(expectedReward).Within(0.0001f));
                Assert.That(state.Terminated, Is.False);
            }
        }

        [TestCase(0f, 1f)]
        [TestCase(65f, 1f)]
        [TestCase(35f, 2f)]
        public void RootTransform_HazardBoundsAndSuccessFollowArena(float yaw, float scale)
        {
            var root = TransformArena(yaw, scale);
            m_Environment.Reset();
            m_Task.Agent.position = root.TransformPoint(new Vector3(-0.9f, 0.25f, 0f));
            m_Task.ComputeReward();
            m_Task.Agent.position = root.TransformPoint(new Vector3(0.9f, 0.25f, 0f));
            var state = Step(Action(0, 0, 0));
            Assert.That(state.Terminated, Is.True);
            Assert.That(m_Task.LastResult, Is.EqualTo("Entered danger zone"));
            Assert.That(state.Reward, Is.LessThan(0));

            m_Environment.Reset();
            m_Task.Agent.position = root.TransformPoint(new Vector3(-2f, 0.25f, 2.3f));
            m_Task.ComputeReward();
            m_Task.Agent.position = root.TransformPoint(new Vector3(2.85f, 0.25f, 2.3f));
            state = Step(Action(0, 0, 0));
            Assert.That(state.Terminated, Is.True);
            Assert.That(m_Task.LastResult, Is.EqualTo("Left arena"));

            m_Environment.Reset();
            m_Task.Agent.position = root.TransformPoint(new Vector3(-2f, 0.25f, 2.3f));
            m_Task.ComputeReward();
            m_Task.Agent.position = root.TransformPoint(new Vector3(2f, 0.25f, 2.3f));
            m_Task.ComputeReward();
            m_Task.Agent.position = m_Task.Target.position;
            state = Step(Action(0, 0, 0));
            Assert.That(state.Terminated, Is.True);
            Assert.That(m_Task.LastResult, Is.EqualTo("Target reached"));
            Assert.That(state.Reward, Is.GreaterThan(4f));
        }

        [Test]
        public void RootCopies_ResetAndStepStayIndependent()
        {
            var root = TransformArena(35f, 2f);
            m_Task.LayoutSeed = 23;
            m_Environment.Reset();
            var firstPosition = m_Task.Agent.position;
            var copy = Object.Instantiate(root.gameObject);
            copy.transform.SetPositionAndRotation(
                new Vector3(-15, 7, 9),
                Quaternion.Euler(0, 120, 0)
            );
            var copyTask = copy.GetComponent<DangerZoneTask>();
            copyTask.LayoutSeed = 23;
            var copyEnvironment = copy.GetComponent<SingleAgentEnvironment>()
                .AsTrainingEnvironment();
            copyEnvironment.Initialize();
            copyEnvironment.Reset();
            Assert.That(
                Vector3.Distance(
                    root.InverseTransformPoint(firstPosition),
                    copy.transform.InverseTransformPoint(copyTask.Agent.position)
                ),
                Is.LessThan(0.0001f)
            );
            var copyState = copyEnvironment.Step(
                new Dictionary<string, Point> { [Id] = Action(0, 0, 0) }
            )[Id];
            Assert.That(copyState.Terminated, Is.False);
            Assert.That(m_Task.Agent.position, Is.EqualTo(firstPosition));
            Assert.That(Step(Action(0, 0, 0)).Terminated, Is.False);
        }

        Transform TransformArena(float yaw, float scale)
        {
            var root = m_Task.transform;
            root.SetPositionAndRotation(
                new Vector3(10, 3, -12),
                yaw == 0 ? Quaternion.identity : Quaternion.Euler(20, yaw, -15)
            );
            root.localScale = Vector3.one * scale;
            return root;
        }

        static void AssertWorldObservation(Point observation, Vector3 expected)
        {
            var values = ((BoxPoint)observation).Values;
            Assert.That(values[0], Is.EqualTo(expected.x).Within(0.0001f));
            Assert.That(values[1], Is.EqualTo(expected.y).Within(0.0001f));
            Assert.That(values[2], Is.EqualTo(expected.z).Within(0.0001f));
        }

        [Test]
        public void TargetSuccess_ProjectsHeightAndResetClearsTerminalState()
        {
            m_Task.Agent.position = new Vector3(-2f, 0.25f, 2.3f);
            m_Task.ComputeReward();
            m_Task.Agent.position = new Vector3(2f, 0.25f, 2.3f);
            m_Task.ComputeReward();
            m_Task.Agent.position = m_Task.Target.position + Vector3.back * 0.35f;
            m_Task.ComputeReward();
            var state = Step(Action(0, 0.1f, 0.1f));
            Assert.That(state.Terminated, Is.True);
            Assert.That(state.Reward, Is.GreaterThan(4f));
            Assert.That(m_Task.Agent.position.y, Is.EqualTo(0.25f));
            Assert.That(m_Task.Successes, Is.EqualTo(1));
            m_Environment.Reset();
            Assert.That(m_Task.Finished, Is.False);
            Assert.That(m_Task.Steps, Is.Zero);
        }

        [Test]
        public void StepLimit_TruncatesAndArenaExitTerminates()
        {
            AgentState state = null;
            for (var i = 0; i < 256; i++)
                state = Step(Action(0, 0, 0));
            Assert.That(state.Truncated, Is.True);
            Assert.That(state.Terminated, Is.False);
            m_Environment.Reset();
            m_Task.Agent.position = new Vector3(-2.85f, 0.25f, 0);
            state = Step(Action(0, 0, 0));
            Assert.That(state.Terminated, Is.True);
            Assert.That(m_Task.LastResult, Is.EqualTo("Left arena"));
        }

        [Test]
        public void ExportedPolicy_SucceedsOnAtLeastEightyOfOneHundredUnseenLayouts()
        {
            var model = UnityEditor.AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>(
                DangerZoneSceneBuilder.SamplePath() + "/Models/danger_zone.onnx"
            );
            Assert.That(model, Is.Not.Null);
            m_Task.LayoutSeed = 123;
            using (var policy = new SentisPolicy(model))
            {
                Assert.That(policy.Init(m_Environment.Initialize()[Id]), Is.True);
                for (var episode = 0; episode < 100; episode++)
                {
                    m_Environment.Reset();
                    for (var step = 0; step < 256 && !m_Task.Finished; step++)
                    {
                        var agent = m_Task.Agent.GetComponent<ScholaAgent>();
                        Assert.That(policy.Think(agent.Observe(), out var action), Is.True);
                        Step(action);
                    }
                }
            }
            Debug.Log(
                $"DANGER_ZONE_EVALUATION: successes={m_Task.Successes}/100 failures={m_Task.Failures}"
            );
            Assert.That(m_Task.Successes, Is.GreaterThanOrEqualTo(80));
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator Inference_ReenablingComponentRestartsEpisode() =>
            CheckInferenceRestart(false);

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator Inference_ReactivatingGameObjectRestartsEpisode() =>
            CheckInferenceRestart(true);

        System.Collections.IEnumerator CheckInferenceRestart(bool toggleGameObject)
        {
            OpenInferenceScene();
            yield return new UnityEngine.TestTools.EnterPlayMode();
            var inference = Object.FindFirstObjectByType<DangerZoneInference>();
            var task = Object.FindFirstObjectByType<DangerZoneTask>();
            for (var frame = 0; frame < 120 && task.Steps < 2; frame++)
                yield return null;
            Assert.That(task.Steps, Is.GreaterThanOrEqualTo(2));
            var episodes = task.Episodes;

            if (toggleGameObject)
                inference.gameObject.SetActive(false);
            else
                inference.enabled = false;
            var steps = task.Steps;
            for (var frame = 0; frame < 3; frame++)
                yield return null;
            Assert.That(task.Steps, Is.EqualTo(steps));
            Assert.That(task.Episodes, Is.EqualTo(episodes));

            if (toggleGameObject)
                inference.gameObject.SetActive(true);
            else
                inference.enabled = true;
            Assert.That(task.Episodes, Is.EqualTo(episodes + 1));
            Assert.That(task.Steps, Is.Zero);
            Assert.That(task.Finished, Is.False);
            for (var frame = 0; frame < 120 && task.Steps < 2; frame++)
                yield return null;
            Assert.That(task.Steps, Is.GreaterThanOrEqualTo(2));
            yield return new UnityEngine.TestTools.ExitPlayMode();
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator Inference_ReenablingAfterTerminalStartsWithoutOldDelay()
        {
            OpenInferenceScene();
            yield return new UnityEngine.TestTools.EnterPlayMode();
            var inference = Object.FindFirstObjectByType<DangerZoneInference>();
            var task = Object.FindFirstObjectByType<DangerZoneTask>();
            for (var frame = 0; frame < 600 && !task.Finished; frame++)
                yield return null;
            Assert.That(task.Finished, Is.True);
            var episodes = task.Episodes;
            inference.enabled = false;
            inference.enabled = true;
            Assert.That(task.Episodes, Is.EqualTo(episodes + 1));
            Assert.That(task.Finished, Is.False);

            var deadline = Time.time + 0.5f;
            for (var frame = 0; frame < 600 && task.Steps == 0 && Time.time < deadline; frame++)
                yield return null;
            Assert.That(
                task.Steps,
                Is.GreaterThan(0),
                "The old episode's pause must not delay restart."
            );
            Assert.That(task.Episodes, Is.EqualTo(episodes + 1));
            yield return new UnityEngine.TestTools.ExitPlayMode();
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator Inference_AssigningMissingModelAndReenablingRecovers()
        {
            OpenInferenceScene();
            var settings = new UnityEditor.SerializedObject(
                Object.FindFirstObjectByType<DangerZoneInference>()
            );
            settings.FindProperty("m_Enabled").boolValue = false;
            settings.FindProperty("m_Model").objectReferenceValue = null;
            settings.ApplyModifiedPropertiesWithoutUndo();
            yield return new UnityEngine.TestTools.EnterPlayMode();
            var inference = Object.FindFirstObjectByType<DangerZoneInference>();
            var task = Object.FindFirstObjectByType<DangerZoneTask>();
            UnityEngine.TestTools.LogAssert.Expect(
                LogType.Error,
                "Danger Zone: assign Environment and your exported danger-zone ONNX Model to Danger Zone Inference."
            );
            inference.enabled = true;
            yield return null;
            Assert.That(inference.enabled, Is.False);
            Assert.That(task.Episodes, Is.Zero);
            inference.Model =
                UnityEditor.AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>(
                    DangerZoneSceneBuilder.SamplePath() + "/Models/danger_zone.onnx"
                );
            Assert.That(inference.Model, Is.Not.Null);
            inference.enabled = true;
            for (var frame = 0; frame < 120 && task.Steps < 2; frame++)
                yield return null;
            Assert.That(task.Steps, Is.GreaterThanOrEqualTo(2));
            Assert.That(task.Episodes, Is.EqualTo(1));
            yield return new UnityEngine.TestTools.ExitPlayMode();
        }

        static void OpenInferenceScene()
        {
            EditorSceneManager.OpenScene(
                DangerZoneSceneBuilder.SamplePath() + "/Scenes/ScholaDangerZoneInference.unity"
            );
            var settings = new UnityEditor.SerializedObject(
                Object.FindFirstObjectByType<DangerZoneInference>()
            );
            settings.FindProperty("m_StepInterval").floatValue = 0.001f;
            settings.ApplyModifiedPropertiesWithoutUndo();
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator ShippedInference_RunsAnEpisodeWithoutTrainingServer()
        {
            EditorSceneManager.OpenScene(
                DangerZoneSceneBuilder.SamplePath() + "/Scenes/ScholaDangerZoneInference.unity"
            );
            var settings = new UnityEditor.SerializedObject(
                Object.FindFirstObjectByType<DangerZoneInference>()
            );
            settings.FindProperty("m_StepInterval").floatValue = 0.001f;
            settings.ApplyModifiedPropertiesWithoutUndo();
            yield return new UnityEngine.TestTools.EnterPlayMode();
            var task = Object.FindFirstObjectByType<DangerZoneTask>();
            for (var frame = 0; frame < 600 && task.Successes + task.Failures == 0; frame++)
                yield return null;
            Assert.That(task.Successes + task.Failures, Is.GreaterThan(0));
            Assert.That(
                Object.FindFirstObjectByType<AMD.Schola.Training.GrpcTrainingServer>(),
                Is.Null
            );
            Assert.That(task.Agent.position.y, Is.EqualTo(0.25f));
            yield return new UnityEngine.TestTools.ExitPlayMode();
        }
    }
}
