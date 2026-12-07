// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using AMD.Schola.Training;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AMD.Schola.Tests.Training
{
    public sealed class LaunchableScriptTests
    {
        string m_Directory;
        LaunchableScript m_Script;

        [SetUp]
        public void SetUp()
        {
            m_Directory = Path.Combine(
                Path.GetTempPath(),
                "schola-process-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(m_Directory);
        }

        [TearDown]
        public void TearDown()
        {
            if (m_Script != null)
            {
                RestoreSignal(m_Script);
                m_Script.KillScript();
            }
            Directory.Delete(m_Directory, true);
        }

        static FieldInfo Field(string name) =>
            typeof(LaunchableScript).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        static Process Owned(LaunchableScript script) =>
            (Process)Field("m_Process").GetValue(script);

        static void UnixOnly()
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                Assert.Ignore("This process-tree fixture uses Unix shell processes.");
        }

        static void WaitUntil(Func<bool> condition, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.ElapsedMilliseconds < 4000)
                Thread.Sleep(10);
            Assert.That(condition(), Is.True, message);
        }

        static bool Alive(int pid)
        {
            try
            {
                using (var process = Process.GetProcessById(pid))
                    return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        static void RestoreSignal(LaunchableScript script)
        {
            var signal = typeof(LaunchableScript).GetMethod(
                "SendSignal",
                BindingFlags.Static | BindingFlags.NonPublic
            );
            Field("m_SendSignal")
                .SetValue(script, Delegate.CreateDelegate(typeof(Action<int, int>), signal));
        }

        LaunchableScript StartTree()
        {
            var path = Path.Combine(m_Directory, "wrapper.sh");
            File.WriteAllText(
                path,
                "#!/bin/sh\ntrap 'wait; exit 0' TERM\n"
                    + "/bin/sh -c 'trap \"wait; exit 0\" TERM; sleep 120 & echo $! > \"$1/grandchild\"; echo $$ > \"$1/child\"; wait' schola \"$1\" &\n"
                    + "echo $$ > \"$1/parent\"\nwait\n"
            );
            var script = new LaunchableScript(
                "/bin/sh",
                ScriptArgBuilder.Quote(path) + " " + ScriptArgBuilder.Quote(m_Directory)
            );
            m_Script = script;
            Assert.That(script.LaunchScript(), Is.True);
            WaitUntil(
                () =>
                    File.Exists(Path.Combine(m_Directory, "grandchild"))
                    && File.Exists(Path.Combine(m_Directory, "child")),
                "Nested trainer fixture should be ready."
            );
            return script;
        }

        int Pid(string name) => int.Parse(File.ReadAllText(Path.Combine(m_Directory, name)).Trim());

        [Test]
        public void MissingExecutableLeavesNoOwnedProcess()
        {
            m_Script = new LaunchableScript(Path.Combine(m_Directory, "missing-executable"), "");
            LogAssert.Expect(LogType.Error, new Regex("LaunchableScript: Could not launch"));
            Assert.That(m_Script.LaunchScript(), Is.False);
            Assert.That(Owned(m_Script), Is.Null);
            Assert.That(m_Script.HasPendingCleanup, Is.False);
            m_Script.KillScript();
            m_Script.KillScript();
        }

        [Test]
        public void OutputSetupFailureTerminatesTheAlreadyStartedProcess()
        {
            UnixOnly();
            m_Script = new LaunchableScript("/bin/sh", "-c \"exec sleep 120\"");
            Process started = null;
            Field("m_StartOutput")
                .SetValue(
                    m_Script,
                    (Action<Process>)(
                        process =>
                        {
                            started = process;
                            throw new IOException("fixture reader failure");
                        }
                    )
                );
            LogAssert.Expect(LogType.Error, new Regex("Could not launch.*fixture reader failure"));
            Assert.That(m_Script.LaunchScript(), Is.False);
            Assert.That(started, Is.Not.Null);
            Assert.That(m_Script.HasPendingCleanup, Is.False);
            Assert.That(Owned(m_Script), Is.Null);
        }

        [Test]
        public void NaturalExitThenRelaunchDisposesThePreviousInstance()
        {
            var windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            m_Script = new LaunchableScript(
                windows ? "cmd.exe" : "/bin/sh",
                windows ? "/c exit 0" : "-c \"exit 0\""
            );
            Assert.That(m_Script.LaunchScript(), Is.True);
            var previous = Owned(m_Script);
            Assert.That(previous.WaitForExit(3000), Is.True);
            Assert.That(m_Script.LaunchScript(), Is.True);
            Assert.That(Owned(m_Script), Is.Not.SameAs(previous));
            Assert.Throws<InvalidOperationException>(() =>
            {
                var ignored = previous.Id;
            });
            Assert.That(Owned(m_Script).WaitForExit(3000), Is.True);
            m_Script.KillScript();
            m_Script.KillScript();
            Assert.That(Owned(m_Script), Is.Null);
        }

        [Test]
        public void UnixStopTerminatesParentChildAndGrandchildButNotAnUnrelatedProcess()
        {
            UnixOnly();
            using (
                var sentinel = Process.Start(
                    new ProcessStartInfo("/bin/sleep", "120") { UseShellExecute = false }
                )
            )
            {
                try
                {
                    var script = StartTree();
                    var parent = Pid("parent");
                    var child = Pid("child");
                    var grandchild = Pid("grandchild");
                    Assert.That(parent, Is.EqualTo(Owned(script).Id));
                    Assert.That(Alive(child) && Alive(grandchild), Is.True);
                    script.KillScript();
                    script.KillScript();
                    WaitUntil(
                        () => !Alive(parent) && !Alive(child) && !Alive(grandchild),
                        "All three fixture processes must exit."
                    );
                    Assert.That(script.HasPendingCleanup, Is.False);
                    Assert.That(sentinel.HasExited, Is.False, "Unrelated process must survive.");
                }
                finally
                {
                    if (!sentinel.HasExited)
                    {
                        sentinel.Kill();
                        sentinel.WaitForExit(2000);
                    }
                }
            }
        }

        [Test]
        public void UnixStopEscalatesWhenTermIsIgnored()
        {
            UnixOnly();
            var ready = Path.Combine(m_Directory, "ready");
            m_Script = new LaunchableScript(
                "/bin/sh",
                "-c "
                    + ScriptArgBuilder.Quote(
                        "trap '' TERM; echo ready > "
                            + ScriptArgBuilder.Quote(ready)
                            + "; while :; do :; done"
                    )
            );
            Assert.That(m_Script.LaunchScript(), Is.True);
            WaitUntil(() => File.Exists(ready), "Signal handler must be ready.");
            var process = Owned(m_Script);
            var timer = Stopwatch.StartNew();
            m_Script.KillScript();
            Assert.That(m_Script.HasPendingCleanup, Is.False);
            Assert.That(timer.ElapsedMilliseconds, Is.LessThan(5000));
        }

        [Test]
        public void ServerRetainsFailedScriptCleanupAndBlocksRestartUntilRetrySucceeds()
        {
            UnixOnly();
            var script = StartTree();
            var root = new GameObject("GrpcCleanupOwnership");
            var server = root.AddComponent<GrpcTrainingServer>();
            var ownedScript = typeof(GrpcTrainingServer).GetField(
                "m_Script",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            ownedScript.SetValue(server, script);
            Field("m_SendSignal")
                .SetValue(
                    script,
                    (Action<int, int>)(
                        (pid, signal) =>
                        {
                            throw new IOException("fixture signal failure");
                        }
                    )
                );
            try
            {
                LogAssert.Expect(
                    LogType.Warning,
                    new Regex("Could not stop script: fixture signal failure")
                );
                server.StopServer();
                Assert.That(ownedScript.GetValue(server), Is.SameAs(script));
                Assert.That(server.LastConnectionError, Does.Contain("cleanup is incomplete"));
                LogAssert.Expect(
                    LogType.Warning,
                    new Regex("Could not stop script: fixture signal failure")
                );
                Assert.Throws<InvalidOperationException>(() =>
                    server.StartServer(Array.Empty<IScholaEnvironment>(), 0)
                );
                RestoreSignal(script);
                server.StopServer();
                Assert.That(ownedScript.GetValue(server), Is.Null);
                Assert.That(script.HasPendingCleanup, Is.False);
            }
            finally
            {
                RestoreSignal(script);
                server.StopServer();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void UnixFailedTerminationRetainsOwnershipForRetry()
        {
            UnixOnly();
            var script = StartTree();
            var owned = Owned(script);
            Field("m_SendSignal")
                .SetValue(
                    script,
                    (Action<int, int>)(
                        (pid, signal) =>
                        {
                            throw new IOException("fixture signal failure");
                        }
                    )
                );
            LogAssert.Expect(
                LogType.Warning,
                new Regex("Could not stop script: fixture signal failure")
            );
            script.KillScript();
            Assert.That(Owned(script), Is.SameAs(owned));
            Assert.That(script.HasPendingCleanup, Is.True);
            RestoreSignal(script);
            script.KillScript();
            Assert.That(script.HasPendingCleanup, Is.False);
            Assert.That(Owned(script), Is.Null);
        }
    }
}
