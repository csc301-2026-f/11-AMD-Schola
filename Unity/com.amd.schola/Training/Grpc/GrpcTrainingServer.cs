// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using UnityEngine;

namespace AMD.Schola.Training
{
    /// <summary>
    /// Hosts Schola's <c>GymService</c> in-process, the way Unreal's <c>URPCGymConnector</c>
    /// does. Trainers connect with <c>GrpcProtocol(..., credential_mode="insecure")</c>.
    /// </summary>
    /// <remarks>
    /// Default port is 8000. Pass <c>-ScholaPort=</c> on the Unity command line to override,
    /// matching Unreal. gRPC callbacks only enqueue work; environment ops run in
    /// <see cref="Update"/> / <see cref="PumpRequests"/> on the main thread.
    /// Serves an ordered list of <see cref="ScholaEnvironmentComponent"/> views
    /// (<see cref="SingleAgentEnvironment"/> or <see cref="MultiAgentEnvironment"/>). With no
    /// list, uses the assigned environment or the one on this GameObject when none is assigned.
    /// Native Grpc.Core plugins are Editor-only in v1.
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Schola/gRPC Training Server")]
    public sealed class GrpcTrainingServer : MonoBehaviour
    {
        [SerializeField]
        ScholaEnvironmentComponent m_Environment;

        [
            SerializeField,
            Tooltip(
                "Ordered environments on this connection. Leave empty to use Environment or the local Single/Multi Agent Environment."
            )
        ]
        ScholaEnvironmentComponent[] m_Environments = Array.Empty<ScholaEnvironmentComponent>();

        IReadOnlyList<IScholaEnvironment> m_RegisteredEnvironments =
            Array.Empty<IScholaEnvironment>();

        [SerializeField]
        int m_Port = 8000;

        [SerializeField]
        int m_RequestTimeoutSeconds = 30;

        [SerializeField]
        bool m_RunScriptOnPlay;

        [SerializeField]
        TrainingScriptSettings m_ScriptSettings = new TrainingScriptSettings();

        LaunchableScript m_Script;
        Server m_GrpcServer;
        TrainingBatchSession m_Session;
        readonly ConcurrentQueue<Pending> m_Requests = new ConcurrentQueue<Pending>();
        volatile bool m_Running;
        int m_TimeoutMilliseconds;

        sealed class Pending
        {
            public Func<object> Work;
            public int State; // 0 queued, 1 executing, 2 cancelled
            public readonly TaskCompletionSource<object> Reply = new TaskCompletionSource<object>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
        }

        public bool IsRunning => m_Running;
        public int BoundPort { get; private set; }
        public string LastConnectionError { get; private set; }
        internal TrainingBatchSession Session => m_Session;

        /// <summary>Environment ids are their indices in this immutable running snapshot.</summary>
        public IReadOnlyList<IScholaEnvironment> RegisteredEnvironments => m_RegisteredEnvironments;

        /// <summary>Configure the Inspector list before starting the server.</summary>
        public void SetEnvironments(IEnumerable<ScholaEnvironmentComponent> environments)
        {
            if (m_Running)
                throw new InvalidOperationException(
                    "Stop the server before changing environments."
                );
            if (environments == null)
                throw new ArgumentNullException(nameof(environments));
            var snapshot = environments.ToArray();
            ValidateEnvironments(ResolveTrainingEnvironments(snapshot));
            m_Environments = snapshot;
        }

        static IScholaEnvironment[] ResolveTrainingEnvironments(
            IReadOnlyList<ScholaEnvironmentComponent> environments
        )
        {
            if (environments == null || environments.Count == 0)
                throw new ArgumentException(
                    "Register at least one environment.",
                    nameof(environments)
                );
            var resolved = new IScholaEnvironment[environments.Count];
            for (var i = 0; i < environments.Count; i++)
            {
                var component = environments[i];
                if (component == null)
                    throw new ArgumentException(
                        "Registered environments cannot be null.",
                        nameof(environments)
                    );
                resolved[i] = component.AsTrainingEnvironment();
            }
            return resolved;
        }

        static IScholaEnvironment[] ValidateEnvironments(
            IReadOnlyList<IScholaEnvironment> environments
        )
        {
            if (environments == null || environments.Count == 0)
                throw new ArgumentException(
                    "Register at least one environment.",
                    nameof(environments)
                );
            var snapshot = new IScholaEnvironment[environments.Count];
            for (var i = 0; i < environments.Count; i++)
            {
                var environment = environments[i];
                if (
                    environment == null
                    || (environment is UnityEngine.Object component && component == null)
                )
                    throw new ArgumentException(
                        "Registered environments cannot be null.",
                        nameof(environments)
                    );
                for (var j = 0; j < i; j++)
                    if (ReferenceEquals(snapshot[j], environment))
                        throw new ArgumentException(
                            "An environment cannot be registered twice.",
                            nameof(environments)
                        );
                snapshot[i] = environment;
            }
            return snapshot;
        }

        public bool RunScriptOnPlay
        {
            get => m_RunScriptOnPlay;
            set => m_RunScriptOnPlay = value;
        }

        public TrainingScriptSettings ScriptSettings => m_ScriptSettings;

        public bool IsScriptRunning => m_Script != null && m_Script.IsRunning;

        void OnEnable()
        {
            if (Application.isPlaying)
                StartServer();
        }

        public void StartServer()
        {
            if (m_Running)
                return;
            if (m_Environments != null && m_Environments.Length > 0)
                StartServer(
                    ResolveTrainingEnvironments(m_Environments),
                    ResolvePort(m_Port),
                    m_RequestTimeoutSeconds
                );
            else
            {
                if (m_Environment == null)
                {
                    var views = GetComponents<ScholaEnvironmentComponent>();
                    if (views.Length > 1)
                        throw new InvalidOperationException(
                            "This GameObject has more than one environment view "
                                + "(Single Agent Environment and Multi Agent Environment). "
                                + "Remove one, or assign Environment / Environments explicitly."
                        );
                    m_Environment = views.Length == 1 ? views[0] : null;
                }
                if (m_Environment == null)
                    throw new InvalidOperationException(
                        "Assign a Single Agent Environment or Multi Agent Environment to the gRPC training server."
                    );
                StartServer(
                    m_Environment.AsTrainingEnvironment(),
                    ResolvePort(m_Port),
                    m_RequestTimeoutSeconds
                );
            }

            // Passing -ScholaDisableScript on the command line overrides the setting
            if (m_RunScriptOnPlay && !IsScriptDisabledOnCommandLine() && !IsScriptRunning)
            {
                m_Script = m_ScriptSettings.GetLaunchableScript(BoundPort, m_RequestTimeoutSeconds);
                m_Script.LaunchScript();
            }
        }

        public static bool IsScriptDisabledOnCommandLine()
        {
            foreach (var arg in Environment.GetCommandLineArgs())
            {
                if (string.Equals(arg, "-ScholaDisableScript", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Start on Unity's main thread. Port zero selects an available port for tests.</summary>
        public void StartServer(
            IScholaEnvironment environment,
            int port,
            int requestTimeoutSeconds = 30
        )
        {
            StartServer(new[] { environment }, port, requestTimeoutSeconds);
        }

        /// <summary>Start an ordered batch on Unity's main thread. All entries share one connection.</summary>
        public void StartServer(
            IReadOnlyList<IScholaEnvironment> environments,
            int port,
            int requestTimeoutSeconds = 30
        )
        {
            if (m_Running)
                return;
            ValidateEndpoint(port, requestTimeoutSeconds);
            var snapshot = ValidateEnvironments(environments);
            m_RegisteredEnvironments = Array.AsReadOnly(snapshot);
            Listen(new TrainingBatchSession(snapshot), port, requestTimeoutSeconds);
        }

        static void ValidateEndpoint(int port, int requestTimeoutSeconds)
        {
            if (
                port < 0
                || port > 65535
                || requestTimeoutSeconds < 1
                || requestTimeoutSeconds > 3600
            )
                throw new ArgumentOutOfRangeException(
                    nameof(port),
                    "Invalid port or request timeout."
                );
        }

        /// <summary>Unreal-compatible <c>-ScholaPort=</c> override; otherwise <paramref name="fallback"/>.</summary>
        public static int ResolvePort(int fallback)
        {
            foreach (var arg in Environment.GetCommandLineArgs())
            {
                const string prefix = "-ScholaPort=";
                if (
                    arg != null
                    && arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(arg.Substring(prefix.Length), out var port)
                    && port >= 0
                    && port <= 65535
                )
                    return port;
            }
            return fallback;
        }

        void Listen(TrainingBatchSession session, int port, int requestTimeoutSeconds)
        {
            m_Session = session;
            m_TimeoutMilliseconds = requestTimeoutSeconds * 1000;
            var service = new GymServiceImpl(this);
            m_GrpcServer = new Server
            {
                Services = { global::Schola.GymService.BindService(service) },
                Ports = { new ServerPort("127.0.0.1", port, ServerCredentials.Insecure) },
            };
            m_GrpcServer.Start();
            // Port 0 lets the OS pick. The collection holds bound copies of the added ports.
            BoundPort = m_GrpcServer.Ports.Single().BoundPort;
            LastConnectionError = null;
            m_Running = true;
        }

        void Update() => PumpRequests();

        public void PumpRequests()
        {
            if (!m_Running || !m_Requests.TryDequeue(out var pending))
                return;
            if (Interlocked.CompareExchange(ref pending.State, 1, 0) != 0)
                return;
            try
            {
                pending.Reply.TrySetResult(pending.Work());
            }
            catch (Exception error)
            {
                pending.Reply.TrySetException(error);
            }
        }

        internal Task<T> RunOnMainThread<T>(ServerCallContext context, Func<T> work)
        {
            var pending = new Pending { Work = () => work() };
            m_Requests.Enqueue(pending);
            var timeoutMs = m_TimeoutMilliseconds;
            if (context != null && context.Deadline != DateTime.MaxValue)
            {
                var remaining = (int)(context.Deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remaining > 0)
                    timeoutMs = Math.Min(timeoutMs, remaining);
            }
            return WaitFor(pending, timeoutMs)
                .ContinueWith(
                    task =>
                    {
                        if (task.IsFaulted)
                            throw MapException(task.Exception?.GetBaseException());
                        return (T)task.Result;
                    },
                    TaskScheduler.Default
                );
        }

        static async Task<object> WaitFor(Pending pending, int timeoutMs)
        {
            var completed = await Task.WhenAny(
                pending.Reply.Task,
                Task.Delay(Math.Max(1, timeoutMs))
            );
            if (completed != pending.Reply.Task)
            {
                Interlocked.CompareExchange(ref pending.State, 2, 0);
                throw new RpcException(
                    new Status(StatusCode.DeadlineExceeded, "Unity did not process the request.")
                );
            }
            return await pending.Reply.Task;
        }

        static Exception MapException(Exception error)
        {
            if (error is RpcException)
                return error;
            if (error is ArgumentException || error is InvalidOperationException)
                return new RpcException(new Status(StatusCode.InvalidArgument, error.Message));
            return new RpcException(
                new Status(StatusCode.FailedPrecondition, error?.Message ?? "Unity training error.")
            );
        }

        public void StopServer()
        {
            m_Script?.KillScript();
            m_Script = null;
            m_Running = false;
            try
            {
                m_GrpcServer?.ShutdownAsync().Wait(1000);
            }
            catch (Exception error)
            {
                LastConnectionError = error.Message;
            }
            m_GrpcServer = null;
            while (m_Requests.TryDequeue(out var pending))
            {
                Interlocked.CompareExchange(ref pending.State, 2, 0);
                pending.Reply.TrySetCanceled();
            }
            BoundPort = 0;
        }

        void OnDisable() => StopServer();

        void OnDestroy() => StopServer();
    }
}
