// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Grpc.Core;

namespace AMD.Schola.Training
{
    /// <summary>
    /// Schola <c>GymService</c> that forwards RPCs onto the Unity main thread via
    /// <see cref="GrpcTrainingServer"/>.
    /// </summary>
    sealed class GymServiceImpl : global::Schola.GymService.GymServiceBase
    {
        readonly GrpcTrainingServer m_Server;
        HashSet<string> m_AgentIds;

        public GymServiceImpl(GrpcTrainingServer server)
        {
            m_Server = server ?? throw new ArgumentNullException(nameof(server));
        }

        public override Task<global::Schola.GymConnectorStartResponse> StartGymConnector(
            global::Schola.GymConnectorStartRequest request,
            ServerCallContext context
        )
        {
            m_AgentIds = null;
            return m_Server.RunOnMainThread(
                context,
                () =>
                {
                    var response = m_Server.Session.Handle(
                        new TrainingRequest
                        {
                            command = "start",
                            autoreset = (int)request.AutoresetType,
                        }
                    );
                    EnsureOk(response);
                    return new global::Schola.GymConnectorStartResponse();
                }
            );
        }

        public override Task<global::Schola.TrainingDefinition> RequestTrainingDefinition(
            global::Schola.TrainingDefinitionRequest request,
            ServerCallContext context
        )
        {
            return m_Server.RunOnMainThread(
                context,
                () =>
                {
                    var response = m_Server.Session.Handle(
                        new TrainingRequest { command = "definition" }
                    );
                    EnsureOk(response);
                    m_AgentIds = new HashSet<string>(
                        (response.agents ?? Array.Empty<TrainingAgentDefinition>()).Select(a =>
                            a.id
                        ),
                        StringComparer.Ordinal
                    );
                    return ProtoTrainingMapper.ToTrainingDefinition(response.agents);
                }
            );
        }

        public override Task<global::Schola.State> UpdateState(
            global::Schola.StateUpdate request,
            ServerCallContext context
        )
        {
            return m_Server.RunOnMainThread(
                context,
                () =>
                {
                    if (request.Status == global::Schola.CommunicatorStatus.Closed)
                    {
                        m_Server.Session.Handle(new TrainingRequest { command = "close" });
                        return new global::Schola.State();
                    }
                    if (request.Status != global::Schola.CommunicatorStatus.Good)
                        throw new RpcException(
                            new Status(
                                StatusCode.InvalidArgument,
                                "Unsupported communicator status"
                            )
                        );

                    switch (request.UpdateCase)
                    {
                        case global::Schola.StateUpdate.UpdateOneofCase.Reset:
                            return HandleReset(request.Reset);
                        case global::Schola.StateUpdate.UpdateOneofCase.Step:
                            return HandleStep(request.Step);
                        default:
                            throw new RpcException(
                                new Status(StatusCode.InvalidArgument, "Expected reset or step")
                            );
                    }
                }
            );
        }

        global::Schola.State HandleReset(global::Schola.Reset reset)
        {
            foreach (var envId in reset.Environments.Keys)
            {
                if (envId != 0)
                    throw new RpcException(
                        new Status(StatusCode.InvalidArgument, "Unity exposes environment 0 only")
                    );
            }
            reset.Environments.TryGetValue(0, out var settings);
            var request = new TrainingRequest { command = "reset" };
            if (settings != null)
            {
                request.hasSeed = settings.HasSeed;
                request.seed = settings.Seed;
                request.options = settings
                    .Options.Select(pair => new TrainingEntry
                    {
                        key = pair.Key,
                        value = pair.Value,
                    })
                    .ToArray();
            }
            var response = m_Server.Session.Handle(request);
            return ProtoTrainingMapper.ToInitialStateResponse(response);
        }

        global::Schola.State HandleStep(global::Schola.Step step)
        {
            if (step.Environments.Count != 1)
                throw new RpcException(
                    new Status(StatusCode.InvalidArgument, "Unity exposes environment 0 only")
                );
            if (m_AgentIds == null)
            {
                var definition = m_Server.Session.Handle(
                    new TrainingRequest { command = "definition" }
                );
                EnsureOk(definition);
                m_AgentIds = new HashSet<string>(
                    (definition.agents ?? Array.Empty<TrainingAgentDefinition>()).Select(a => a.id),
                    StringComparer.Ordinal
                );
            }
            var updates = step.Environments[0].Updates;
            var unknown = updates
                .Keys.Where(id => !m_AgentIds.Contains(id))
                .OrderBy(x => x)
                .ToList();
            if (unknown.Count > 0)
                throw new RpcException(
                    new Status(
                        StatusCode.InvalidArgument,
                        "Unknown Unity agent id: " + string.Join(", ", unknown)
                    )
                );
            var actions = updates
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new TrainingAgentAction
                {
                    id = pair.Key,
                    action = ProtoTrainingMapper.FromProtoPoint(pair.Value),
                })
                .ToArray();
            var response = m_Server.Session.Handle(
                new TrainingRequest { command = "step", actions = actions }
            );
            return ProtoTrainingMapper.ToTrainingState(response);
        }

        static void EnsureOk(TrainingResponse response)
        {
            if (response == null || !response.ok)
                throw new RpcException(
                    new Status(
                        StatusCode.FailedPrecondition,
                        response?.error ?? "Training request failed."
                    )
                );
        }
    }
}
