# US1–US5 Unity architecture (UML)

US1 (observations), US2 (actions), US3 (episodes), US4 (train through Schola), and US5 (run a trained policy) are implemented on `main`.

## Overview

The Unity package has three cooperating layers:

1. **Runtime agent and environment (US1–US3)** — Sensors collect observations, actuators apply actions, `ScholaAgent` aggregates them. `ScholaEnvironment` runs one agent; `ScholaMultiAgentEnvironment` runs many agents keyed by id. Both support optional reward and episode status.
2. **Training connection (US4)** — As in Unreal, Unity hosts Schola’s `GymService` gRPC API in-process: `GrpcTrainingServer` → `GymServiceImpl` → `TrainingSession` → `IMultiAgentEnvironment` (`ScholaMultiAgentEnvironment`, or `ScholaEnvironment` via `SingleAgentEnvironmentAdapter`). Python connects with `GrpcProtocol`, the same client it uses for Unreal. The server can launch the trainer on Play (**Run Script On Play**). Python `GymEnv` remains one agent per env; `schola unity train` uses SB3 `VecEnv` and can train a `ScholaMultiAgentEnvironment` (shared policy, agents finish together). Single-agent scenes still go through `SingleAgentEnvironmentAdapter` under `"SingleAgent"`.
3. **Local inference (US5)** — `PolicyRunner` / `SentisPolicy` drive the same `IAgent.Observe` / `IAgent.Act` loop without rewards, episode flags, or Python.

Both training and inference share the agent’s observation and action path. Only training uses the environment’s reward, terminated/truncated, reset, and gRPC connection.

```mermaid
flowchart LR
  subgraph shared ["Shared Runtime US1 to US3"]
    Agent["ScholaAgent"]
    Env["ScholaEnvironment"]
    MultiEnv["ScholaMultiAgentEnvironment"]
    Env --> Agent
    MultiEnv --> Agent
  end

  subgraph train ["Training US4"]
    Py["Python GrpcProtocol"]
    Server["GrpcTrainingServer GymService"]
    MultiIface["IMultiAgentEnvironment"]
    Py --> Server --> MultiIface
    MultiIface --> Env
    MultiIface --> MultiEnv
  end

  subgraph infer ["Inference US5"]
    Policy["SentisPolicy"]
    Stepper["SimpleStepper"]
    Stepper --> Agent
    Stepper --> Policy
  end
```

## Contents

1. [Legend](#legend)
2. [High-level architecture](#1-high-level-architecture)
3. [Observations and actions (US1–US2)](#2-observations-and-actions-us1us2)
4. [Episodes and environment (US3)](#3-episodes-and-environment-us3) ([multi-agent](#35-multi-agent-environment))
5. [Training through Schola (US4)](#4-training-through-schola-us4)
6. [Local inference (US5)](#5-local-inference-us5)
7. [Training vs inference](#6-training-vs-inference)
8. [Unity vs Unreal](#7-unity-vs-unreal)
9. [Type inventory](#8-type-inventory)

---

## Legend

| Marker | Mermaid cue | Meaning |
| --- | --- | --- |
| implemented | Solid box, no extra stereotype | Type on `main` in Runtime, Training, Inference, or Samples |
| placeholder | `<<placeholder>>` | Contract on `main` with no Runtime framework class (`IReward`, `IEpisodeStatus`, `ITrainingStateSink`) |
| Unreal | `<<Unreal>>` | Comparison type only; not a Unity type |
| optional / future | `<<optional>>` | Future player (IL2CPP) gRPC support and `-ScholaPort=` smoke |

Dashed associations mean optional, missing, or unused by the shipped training connector.

---

## 1. High-level architecture

**What to take away:** Unity Runtime owns agents and episodes. Training reaches that Runtime through the `GymService` Unity hosts in-process, as Unreal does. Inference stays entirely inside Unity.

```mermaid
flowchart TB
  subgraph pythonSide ["Python — implemented"]
    trainers["SB3 / RLlib"]
    gymEnv["GymEnv / VecEnv / RayEnv"]
    grpcClient["GrpcProtocol client"]
    trainers --> gymEnv --> grpcClient
  end

  subgraph unityTraining ["Unity Training US4 — implemented"]
    server["GrpcTrainingServer"]
    gymService["GymServiceImpl"]
    session["TrainingSession"]
    wire["TrainingWire"]
    scriptSettings["TrainingScriptSettings"]
    launchableScript["LaunchableScript"]
    server --> gymService --> session --> wire
    server -.-> scriptSettings
    server -.-> launchableScript
  end

  subgraph unityRuntime ["Unity Runtime US1 to US3 — implemented"]
    env["ScholaEnvironment"]
    multiEnv["ScholaMultiAgentEnvironment"]
    multiIface["IMultiAgentEnvironment"]
    adapter["SingleAgentEnvironmentAdapter"]
    agent["ScholaAgent"]
    sensors["ISensor / PositionSensor"]
    actuators["IActuator / TranslateActuator"]
    reward["IReward placeholder"]
    status["IEpisodeStatus placeholder"]
    sink["ITrainingStateSink placeholder"]
    env --> agent
    multiEnv --> agent
    multiEnv -.-> reward
    multiEnv -.-> status
    multiEnv -.-> sink
    sensors --> agent
    agent --> actuators
    env -.-> reward
    env -.-> status
    env -.-> sink
    adapter --> env
    adapter --> multiIface
    multiEnv --> multiIface
  end

  subgraph unityInference ["Unity Inference US5 — implemented"]
    policyRunner["PolicyRunner"]
    runner["StepperRunner"]
    stepper["SimpleStepper"]
    policy["IPolicy / SentisPolicy"]
    policyRunner --> runner --> stepper
    policyRunner --> policy
    stepper --> policy
  end

  proto["Proto GymService contract"]
  grpcClient -->|"gRPC loopback :8000"| server
  wire --> multiIface
  session --> multiIface
  stepper --> agent
  gymService --- proto
  grpcClient --- proto
```

Training entry: `schola unity train` connects `GrpcProtocol(..., credential_mode="insecure")` to `GrpcTrainingServer` (default port 8000, `-ScholaPort=` override). With **Run Script On Play**, entering Play Mode launches that trainer as a child process instead of using a terminal (skip with `-ScholaDisableScript`). States return in RPC responses. `ITrainingStateSink` is unused by the training connector. Python `GymEnv` remains one agent per env; `schola unity train` reaches one or many agents on env index `0` via SB3 `VecEnv`.

Sources: `Unity/com.amd.schola/Runtime/`, `Inference/`, `Training/`, `Training/README.md`, `Proto/GymConnector.proto`, `Resources/python/schola/scripts/unity.py`.

---

## 2. Observations and actions (US1–US2)

**What to take away:** Developers attach sensors and actuators to a `ScholaAgent`. The agent exposes Dict-shaped observation and action spaces/points. Default sensors/actuators are Box-only; Discrete and MultiBinary exist as data types for training and nesting under Dict.

### 2.1 Agent composition

`ScholaAgent` implements `IAgent` and stores **concrete** `List<PositionSensor>` / `List<TranslateActuator>` (exposed as `IReadOnlyList`), not `ISensor` / `IActuator`. Adding a new sensor or actuator type requires a code change on the agent.

```mermaid
classDiagram
  direction TB

  class ISensor {
    <<interface>>
    +InitSensor()
    +GetObservationSpace() Space
    +CollectObservations() Point
  }
  class PositionSensor {
    +ObservationKey string
  }
  class IActuator {
    <<interface>>
    +InitActuator()
    +GetActionSpace() Space
    +TakeAction(Point)
  }
  class TranslateActuator {
    +ActionKey string
    +ValidateAction(Point)
    +TakeAction(Point)
  }
  class IAgent {
    <<interface>>
    +Observe() Point
    +Act(Point)
  }
  class ScholaAgent {
    +Sensors IReadOnlyList~PositionSensor~
    +Actuators IReadOnlyList~TranslateActuator~
    +Define() Space
    +DefineActionSpace() Space
    +Observe() Point
    +ValidateAction(Point)
    +Act(Point)
  }

  PositionSensor ..|> ISensor
  TranslateActuator ..|> IActuator
  ScholaAgent ..|> IAgent
  ScholaAgent "1" *-- "*" PositionSensor : Sensors
  ScholaAgent "1" *-- "*" TranslateActuator : Actuators
  PositionSensor ..> BoxSpace : observation space
  PositionSensor ..> BoxPoint : observations
  TranslateActuator ..> BoxSpace : action space
  TranslateActuator ..> BoxPoint : actions
  ScholaAgent ..> DictSpace : Define spaces
  ScholaAgent ..> DictPoint : Observe and Act
```

### 2.2 Spaces and points

Spaces describe legal shapes; points carry values. Dict types nest named child spaces/points. Training node kinds: `"dict"` | `"box"` | `"discrete"` | `"multi_binary"`.

```mermaid
classDiagram
  direction TB

  class Space {
    <<abstract>>
  }
  class BoxSpace {
    +Dimensions List~BoxSpaceDimension~
    +Shape List~int~
  }
  class BoxSpaceDimension {
    +Low floatNullable
    +High floatNullable
  }
  class DictSpace {
    +Spaces Dict~string Space~
  }
  class DiscreteSpace {
    +High int
  }
  class MultiBinarySpace {
    +Shape int
  }

  class Point {
    <<abstract>>
  }
  class BoxPoint {
    +Values List~float~
    +Shape List~int~
  }
  class DictPoint {
    +Points Dict~string Point~
  }
  class DiscretePoint {
    +Value int
  }
  class MultiBinaryPoint {
    +Values List~bool~
  }

  Space <|-- BoxSpace
  Space <|-- DictSpace
  Space <|-- DiscreteSpace
  Space <|-- MultiBinarySpace
  BoxSpace *-- BoxSpaceDimension
  DictSpace o-- Space

  Point <|-- BoxPoint
  Point <|-- DictPoint
  Point <|-- DiscretePoint
  Point <|-- MultiBinaryPoint
  DictPoint o-- Point
```

### 2.3 Behavior and limits

- `Define()` builds a `DictSpace` keyed by `PositionSensor.ObservationKey` (default `"position"`).
- `Observe()` builds a matching `DictPoint` of 3-float world `BoxPoint`s.
- `DefineActionSpace()` builds a `DictSpace` keyed by `TranslateActuator.ActionKey` (default `"translate"`). Duplicate keys warn and last-write-wins.
- `ScholaAgent.ValidateAction(Point)` and `TranslateActuator.ValidateAction(Point)` check payload shape without moving. `ValidateAction` is on the concrete types, not on `IAgent` / `IActuator`.
- `Act(Point)` calls `ValidateAction` first (requires a `DictPoint`, every actuator key present, each nested payload valid), then applies 3-float `BoxPoint` deltas via `TakeAction`. Wrong type or arity throws and leaves the scene unchanged.
- `MultiBinarySpace` / `MultiBinaryPoint` mirror Gymnasium `MultiBinary(n)` (`Shape`, `List<bool> Values`). They nest under Dict and round-trip through training (`shape: [n]`, `boolValues`). There is no dedicated MultiBinary sensor or actuator; default agents stay Box-only. `SentisPolicy` does not support MultiBinary.
- Proto `MultiDiscrete` and `Text` remain unimplemented in Unity.
- No `Space.Contains` / bound enforcement on Runtime types; training validation lives in `TrainingWire.Validate`.
- Unity `IAgent` is Observe/Act only. It has no `Define` / `GetStatus` / `SetStatus` (those exist on Unreal `IAgent`; see [Unity vs Unreal](#7-unity-vs-unreal)). `ScholaAgent.Define` is a concrete method, not part of `IAgent`.

Sources: `Runtime/Sensors/`, `Runtime/Actuators/`, `Runtime/Agent/`, `Runtime/Points/`, `Runtime/Spaces/`, `Training/TrainingWire.cs`.

---

## 3. Episodes and environment (US3)

**What to take away:** `ScholaEnvironment` owns one `ScholaAgent`. `ScholaMultiAgentEnvironment` owns many agents keyed by id and returns maps from `Initialize` / `Reset` / `Step`. `AgentState` still has no agent-id field — the dictionary key is the identity. Reward, episode status, and the training-state sink are optional; the shipped training path does not use the sink.

### 3.1 Environment types

`IEnvironment.Step` takes one `Point` and returns one `AgentState` with no agent-id field. `IReward`, `IEpisodeStatus`, and `ITrainingStateSink` have no Runtime framework class; tests supply fakes. Sample `TrainingDemoTask` (`Samples~/`) implements `IReward` and `IEpisodeStatus`.

```mermaid
classDiagram
  direction TB

  class IEnvironment {
    <<interface>>
    +Initialize() InteractionDefinition
    +Seed(int)
    +SetOptions(IReadOnlyDictionary)
    +Reset() InitialAgentState
    +Step(Point) AgentState
  }
  class ScholaEnvironment {
    +DefaultAgentId SingleAgent
    +SetAgent(ScholaAgent)
    +SetReward(IReward)
    +SetEpisodeStatus(IEpisodeStatus)
    +SetTrainingStateSink(ITrainingStateSink)
  }
  class InteractionDefinition {
    +ObservationSpace Space
    +ActionSpace Space
  }
  class AgentState {
    +Observations Point
    +Reward float
    +Terminated bool
    +Truncated bool
    +Info Dict~string string~
  }
  class InitialAgentState {
    +Observations Point
    +Info Dict~string string~
  }
  class IReward {
    <<interface>>
    <<placeholder>>
    +OnEpisodeReset()
    +ComputeReward() float
  }
  class IEpisodeStatus {
    <<interface>>
    <<placeholder>>
    +OnEpisodeReset()
    +GetStatus(out terminated out truncated)
  }
  class ITrainingStateSink {
    <<interface>>
    <<placeholder>>
    +SubmitState(AgentState)
    +SubmitInitialState(InitialAgentState)
    +SubmitStates(map)
    +SubmitInitialStates(map)
  }
  class ScholaAgent

  ScholaEnvironment ..|> IEnvironment
  ScholaEnvironment "1" *-- "1" ScholaAgent
  ScholaEnvironment ..> InteractionDefinition : Initialize
  ScholaEnvironment ..> AgentState : Step
  ScholaEnvironment ..> InitialAgentState : Reset
  ScholaEnvironment ..> IReward : optional
  ScholaEnvironment ..> IEpisodeStatus : optional
  ScholaEnvironment ..> ITrainingStateSink : optional unused by TrainingSession
```

`IEnvironment` mirrors Unreal `ISingleAgentScholaEnvironment` with C# return values instead of out-params.

### 3.2 Step flow

Order inside `Step`: Act (which validates first) → reward → status → Observe → optional sink. The environment does **not** auto-reset; `TrainingSession` may reset around this call.

```mermaid
sequenceDiagram
  actor Caller
  participant Env as ScholaEnvironment
  participant Agent as ScholaAgent
  participant Actuator as TranslateActuator
  participant Reward as IReward
  participant Status as IEpisodeStatus
  participant Sensor as PositionSensor
  participant Sink as ITrainingStateSink

  Caller ->> Env: Step with DictPoint action
  Env ->> Agent: Act
  Agent ->> Agent: ValidateAction
  Agent ->> Actuator: ValidateAction BoxPoint
  Note over Agent,Actuator: Bad payload throws before any TakeAction
  Agent ->> Actuator: TakeAction BoxPoint
  Actuator ->> Actuator: apply position delta

  alt IReward bound
    Env ->> Reward: ComputeReward
  else unbound
    Env ->> Env: reward equals 0
  end

  alt IEpisodeStatus bound
    Env ->> Status: GetStatus
  else unbound
    Env ->> Env: both flags false
  end

  Env ->> Agent: Observe
  Agent ->> Sensor: CollectObservations
  Sensor -->> Agent: BoxPoint xyz
  Agent -->> Env: DictPoint

  opt ITrainingStateSink bound
    Env ->> Sink: SubmitState
  end

  Env -->> Caller: AgentState
```

### 3.3 Reset flow

```mermaid
sequenceDiagram
  actor Caller
  participant Env as ScholaEnvironment
  participant Reward as IReward
  participant Status as IEpisodeStatus
  participant Agent as ScholaAgent
  participant Sink as ITrainingStateSink

  Caller ->> Env: Reset
  Env ->> Env: RestorePoses
  opt IReward bound
    Env ->> Reward: OnEpisodeReset
  end
  opt IEpisodeStatus bound
    Env ->> Status: OnEpisodeReset
  end
  Env ->> Agent: Observe
  opt ITrainingStateSink bound
    Env ->> Sink: SubmitInitialState
  end
  Env -->> Caller: InitialAgentState
```

### 3.4 Single-agent behavior details

- `Initialize()` inits sensors/actuators, snapshots local poses of the agent hierarchy plus configured actuator transforms, and returns `InteractionDefinition(agent.Define(), agent.DefineActionSpace())`.
- `Reset()` calls `Initialize()` if not yet initialized, restores the snapshot, calls `OnEpisodeReset` on reward/status, observes, and returns `InitialAgentState` (obs + info only). No reward or done flags on reset.
- `Seed` and `SetOptions` are no-ops. `AgentState.Info` is allocated empty and never populated.
- Reward and status may be assigned in the inspector (`GetComponentInChildren`) or via setters. The sink is **not** auto-resolved; it must be `SetTrainingStateSink`. The shipped training connector does not set or use the sink. Singular sink methods: `SubmitState` / `SubmitInitialState`.

### 3.5 Multi-agent environment

**What to take away:** `IMultiAgentEnvironment` mirrors Unreal `IMultiAgentScholaEnvironment`. Maps are keyed by agent id. `ScholaMultiAgentEnvironment` is the native many-agent `MonoBehaviour`. `SingleAgentEnvironmentAdapter` presents one `IEnvironment` under `ScholaEnvironment.DefaultAgentId` (`"SingleAgent"`). `TrainingSession` stores `IMultiAgentEnvironment`; its `IEnvironment` constructor wraps through the adapter. Python `GymEnv` stays one agent per env.

```mermaid
classDiagram
  direction TB

  class IMultiAgentEnvironment {
    <<interface>>
    +Initialize() map~string InteractionDefinition~
    +Seed(int)
    +SetOptions(IReadOnlyDictionary)
    +Reset() map~string InitialAgentState~
    +Step(map~string Point~) map~string AgentState~
  }
  class ScholaMultiAgentEnvironment {
    +SetAgents(pairs)
    +SetTrainingStateSink(ITrainingStateSink)
  }
  class SingleAgentEnvironmentAdapter {
    +SingleAgentEnvironmentAdapter(IEnvironment)
  }
  class IEnvironment {
    <<interface>>
  }
  class ScholaEnvironment {
    +DefaultAgentId SingleAgent
  }
  class ScholaAgent
  class IReward {
    <<interface>>
    <<placeholder>>
  }
  class IEpisodeStatus {
    <<interface>>
    <<placeholder>>
  }
  class ITrainingStateSink {
    <<interface>>
    <<placeholder>>
    +SubmitStates(map)
    +SubmitInitialStates(map)
  }

  ScholaMultiAgentEnvironment ..|> IMultiAgentEnvironment
  SingleAgentEnvironmentAdapter ..|> IMultiAgentEnvironment
  SingleAgentEnvironmentAdapter --> IEnvironment : wraps under SingleAgent
  ScholaEnvironment ..|> IEnvironment
  ScholaMultiAgentEnvironment "1" *-- "*" ScholaAgent : id key
  ScholaMultiAgentEnvironment ..> IReward : per agent optional
  ScholaMultiAgentEnvironment ..> IEpisodeStatus : per agent optional
  ScholaMultiAgentEnvironment ..> ITrainingStateSink : optional unused by TrainingSession
```

Multi-agent `Step` validates every live action before any agent moves. One bad, missing, unknown, or null action leaves every agent unmoved.

```mermaid
sequenceDiagram
  actor Caller
  participant Env as ScholaMultiAgentEnvironment
  participant Agent as ScholaAgent
  participant Reward as IReward
  participant Status as IEpisodeStatus
  participant Sink as ITrainingStateSink

  Caller ->> Env: Step map of actions by agent id
  Env ->> Env: ValidateActions
  Note over Env: Unknown missing or null action throws scene unchanged
  loop each live agent
    Env ->> Agent: ValidateAction
  end
  loop each live agent
    Env ->> Agent: Act
  end
  loop each agent id
    alt finished and action omitted
      Env ->> Env: return Copy of terminal AgentState
    else live
      Env ->> Reward: ComputeReward per agent
      Env ->> Status: GetStatus per agent
      Env ->> Agent: Observe
    end
  end
  opt ITrainingStateSink bound
    Env ->> Sink: SubmitStates
  end
  Env -->> Caller: map of AgentState by agent id
```

Behavior:

- Dictionary key is agent identity; `AgentState` / `InitialAgentState` have no agent-id field.
- Agent set is fixed by `Initialize`. Every `Reset` / `Step` returns one entry per those ids.
- No auto-reset after a terminal step; the caller (or `TrainingSession` autoreset) must call `Reset`.
- Finished agent: omit its action to keep a copy of the terminal state (hooks not called); send an action to revive and step. Matches Unreal `TScholaEnvironment::Step` / RLlib.
- Episode complete only when **every** agent is terminated or truncated.
- Config: non-empty unique ids; the same `ScholaAgent` cannot be registered twice; empty slots throw.
- Reward and status resolve per agent (component on the agent, then DFS children; nested `ScholaAgent` subtrees are skipped so a nested agent keeps its own hooks).
- `Reset` restores every initialize pose snapshot, clears finished agents, calls `OnEpisodeReset` on each agent's hooks, and optionally `SubmitInitialStates`.
- `SingleAgentEnvironmentAdapter` injects `DefaultAgentId = "SingleAgent"` (same key as Unreal's single-agent adapter) and implements the finished-agent omit/revive rule locally.
- `GymServiceImpl` sends the agent ids Unity declares (env index `0`) in `TrainingDefinition`.

Sources: `Runtime/Environment/`, `Runtime/TrainingDataTypes/`, `Runtime/Common/InteractionDefinition.cs`, `Samples~/TrainingDemo/Runtime/TrainingDemoTask.cs`.

---

## 4. Training through Schola (US4)

**What to take away:** Trainers speak the usual Schola `GymService` RPCs to a server Unity hosts, exactly as with Unreal. `GrpcTrainingServer` runs each request on the main thread against `IMultiAgentEnvironment`.

### 4.1 Shipped connection

```mermaid
flowchart LR
  subgraph pythonSide ["Python"]
    cli["schola unity train"]
    gymEnv["GymEnv / VecEnv / RayEnv"]
    grpcClient["GrpcProtocol"]
    cli --> gymEnv --> grpcClient
  end

  subgraph unitySide ["Unity"]
    server["GrpcTrainingServer"]
    gymService["GymServiceImpl"]
    session["TrainingSession"]
    wire["TrainingWire"]
    multi["IMultiAgentEnvironment"]
    server --> gymService --> session
    session --> wire
    session --> multi
  end

  grpcClient -->|"GymService RPCs"| server
```

Roles:

1. **`GrpcTrainingServer`** — MonoBehaviour (Unreal: `URPCGymConnector`); Grpc.Core server on loopback with insecure credentials (default port 8000, `-ScholaPort=` override); gRPC threads enqueue work and one request runs per `Update` on the main thread; requests not started by their deadline fail with `DEADLINE_EXCEEDED`. Serves either `ScholaEnvironment` or `ScholaMultiAgentEnvironment`. Optionally launches a training script on Play via `TrainingScriptSettings` → `LaunchableScript`, and kills it in `StopServer` (see [§4.2](#42-run-script-on-play)).
2. **`GymServiceImpl`** — Implements `StartGymConnector`, `RequestTrainingDefinition` and `UpdateState`; maps proto ↔ session types with `ProtoTrainingMapper` and session errors to gRPC status codes.
3. **`TrainingSession`** — Commands `start`, `definition`, `reset`, `step`, `close` against `IMultiAgentEnvironment`. Autoreset: `0=SAME_STEP`, `1=NEXT_STEP`, `2=DISABLED`. The environment is done only when every agent is done.
4. **`TrainingWire`** — In-memory request/response types and encode/decode/validate for spaces and points, with per-agent definition, action and state lists. Kinds: `"dict"` | `"box"` | `"discrete"` | `"multi_binary"` (`shape: [n]`, point `boolValues`).

Python `UpdateState` carries `Reset` or `Step` (or `CLOSED` status); `GymServiceImpl` maps those to session `reset` / `step` / `close`. Auto-reset is a `TrainingSession` concern; environments do not auto-reset. States return in the `State` response; `ITrainingStateSink` is unused.

Proto RPCs used by trainers: `StartGymConnector`, `RequestTrainingDefinition`, `UpdateState`.

### 4.2 Run Script On Play

**What to take away:** When **Run Script On Play** is ticked, `GrpcTrainingServer` starts the gRPC server first, then launches a configured child process. Training output appears in the Console as `[Schola script] …`. Stopping Play Mode calls `StopServer`, which kills the process tree. This matches Unreal’s **Run Script On Play** on the gRPC Gym Connector. Types mirror Unreal `EScriptType`, `EPythonEnvironmentType`, `EPythonScript`, `FCustomTrainingSettings`, and `FTrainingScriptSettings` (Unity has no Built-in Python env).

```mermaid
classDiagram
  direction TB

  class GrpcTrainingServer {
    +RunScriptOnPlay bool
    +ScriptSettings TrainingScriptSettings
    +IsScriptRunning bool
    +StartServer()
    +StopServer()
  }
  class TrainingScriptSettings {
    +ScriptType ScriptType
    +EnvType PythonEnvironmentType
    +PythonScriptType PythonScriptType
    +BuiltinSettings BuiltinTrainingSettings
    +CustomPythonScriptSettings CustomTrainingSettings
    +CustomScriptSettings CustomTrainingSettings
    +GetLaunchableScript(port, timeoutSeconds) LaunchableScript
  }
  class BuiltinTrainingSettings {
    +Timesteps int
    +Seed int
    +CheckpointPath string
    +ExportFinalModelToOnnx bool
    +OnnxPath string
  }
  class CustomTrainingSettings {
    +LaunchScript string
    +Args List~ScriptArgument~
    +Flags List~string~
  }
  class ScriptArgument {
    +Name string
    +Value string
  }
  class ScriptArgBuilder {
    +AddPositionalArgument(value)
    +AddFlag(name)
    +AddStringArg(name, value)
    +AddIntArg(name, value)
    +Build() string
  }
  class LaunchableScript {
    +ScriptUrl string
    +Args string
    +IsRunning bool
    +LaunchScript() bool
    +KillScript()
  }
  class ScriptType {
    <<enumeration>>
    Python
    Other
  }
  class PythonEnvironmentType {
    <<enumeration>>
    SystemPath
    Conda
    CustomPythonPath
  }
  class PythonScriptType {
    <<enumeration>>
    Builtin
    Custom
  }
  class GrpcTrainingServerEditor {
    <<Editor>>
  }

  GrpcTrainingServer *-- TrainingScriptSettings
  GrpcTrainingServer o-- LaunchableScript : at Play
  TrainingScriptSettings *-- BuiltinTrainingSettings
  TrainingScriptSettings *-- CustomTrainingSettings
  CustomTrainingSettings *-- ScriptArgument
  TrainingScriptSettings ..> ScriptArgBuilder : builds args
  TrainingScriptSettings ..> LaunchableScript : GetLaunchableScript
  TrainingScriptSettings --> ScriptType
  TrainingScriptSettings --> PythonEnvironmentType
  TrainingScriptSettings --> PythonScriptType
  GrpcTrainingServerEditor ..> GrpcTrainingServer : custom inspector
```

```mermaid
sequenceDiagram
  actor Play as PlayMode
  participant Server as GrpcTrainingServer
  participant Settings as TrainingScriptSettings
  participant Script as LaunchableScript

  Play->>Server: OnEnable StartServer
  Server->>Server: Start gRPC GymService on BoundPort
  alt RunScriptOnPlay and script not disabled
    Server->>Settings: GetLaunchableScript BoundPort timeout
    Settings->>Script: new LaunchableScript
    Server->>Script: LaunchScript
    Note over Script: stdout and stderr to Console with Schola script prefix
  else toggle off or ScholaDisableScript
    Note over Server: gRPC server still starts with no child process
  end
  Play->>Server: OnDisable StopServer
  Server->>Script: KillScript
```

Behavior:

- Builtin Python script runs `python -m schola.scripts.launch unity train …` (or conda / custom Python). Every script also receives `--port` (the bound `GymService` port) and `--timeout`.
- **Python Env:** System PATH, Conda (env name), or Custom Python Path. **Script Type Other** launches any executable instead of Python.
- **Custom Training Script** / Other use `Args` as `--Name Value` and `Flags` as `--Flag`.
- `GrpcTrainingServerEditor` greys **Script Settings** until Run Script On Play is ticked and only shows fields for the chosen options. Pasted paths are trimmed of spaces and quotes.
- Pass `-ScholaDisableScript` on the command line to skip the launch without changing the inspector setting.

Sources: `Training/Grpc/GrpcTrainingServer.cs`, `Training/TrainingScriptSettings.cs`, `Training/LaunchableScript.cs`, `Training/ScriptArgBuilder.cs`, `Training/Editor/GrpcTrainingServerEditor.cs`, `Documentation~/training.md`.

### 4.3 Protocol cardinality

**What to take away:** Proto and Unreal nest many envs and many agents. Unity’s shipped training stack is one env (index `0`) with one or many agents. `TrainingSession` drives `IMultiAgentEnvironment`. `ScholaMultiAgentEnvironment` returns `map<string, AgentState>` (and the matching definition and initial-state maps). `SingleAgentEnvironmentAdapter` injects the key `SingleAgent`, the same key Unreal's single-agent adapter uses, so a `ScholaEnvironment` stays one entry on that path. Python `GymEnv` still assumes 1 env, 1 agent. `GymVectorEnv` / SB3 flatten `(env, agent)` slots (shared spaces, finish together); `RayEnv` uses true multi-agent dicts.

Proto message nesting (identity lives in maps and repeated env slots):

```mermaid
classDiagram
  direction TB

  class ProtoTrainingState {
    <<protocol>>
    +environment_states EnvironmentState[]
  }
  class ProtoEnvironmentState {
    <<protocol>>
    +agent_states map~string AgentState~
  }
  class ProtoAgentState {
    <<protocol>>
    +observations Point
    +reward float
    +terminated bool
    +truncated bool
    +info map~string string~
  }
  class ProtoTrainingDefinition {
    <<protocol>>
    +environment_definitions EnvironmentDefinition[]
  }
  class ProtoEnvironmentDefinition {
    <<protocol>>
    +agent_definitions map~string AgentDefinition~
  }
  class ProtoStateUpdate {
    <<protocol>>
    +reset Reset
    +step Step
  }
  class ProtoStep {
    <<protocol>>
    +environments EnvironmentStep[]
  }
  class ProtoEnvironmentStep {
    <<protocol>>
    +updates map~string Point~
  }

  ProtoTrainingState *-- ProtoEnvironmentState : env index
  ProtoEnvironmentState *-- ProtoAgentState : agent_id
  ProtoTrainingDefinition *-- ProtoEnvironmentDefinition : env index
  ProtoStateUpdate *-- ProtoStep
  ProtoStep *-- ProtoEnvironmentStep : env index
  ProtoEnvironmentStep --> ProtoAgentState : agent_id keys actions
```

How Unity fits that nesting:

```mermaid
flowchart LR
  gym["GymServiceImpl forwards agent ids and env 0"]
  session["TrainingSession one env"]
  multiIface["IMultiAgentEnvironment"]
  state["AgentState has no agent-id field"]
  adapter["SingleAgentEnvironmentAdapter injects SingleAgent"]
  single["ScholaEnvironment one agent"]
  multi["ScholaMultiAgentEnvironment many agents by id"]
  gym --> session --> multiIface --> state
  adapter --> multiIface
  adapter --> single
  multi --> multiIface
```

`IEnvironment` stays one agent. `SingleAgentEnvironmentAdapter` is what injects the key `SingleAgent` onto the `TrainingSession` path. `ScholaMultiAgentEnvironment` is the many-agent environment on that same path.

| Layer | Environments | Agents per env | How identity is keyed |
| --- | --- | --- | --- |
| Proto `TrainingState` / `TrainingDefinition` | Many (`repeated`) | Many (`map<string, …>`) | env index, then `agent_id` |
| Unreal `IScholaEnvironment` | Connector holds `TArray` of envs | Many (`TMap<FString, …>`) | `agent_id` string |
| Unreal `ISingleAgentScholaEnvironment` | One | One, adapter injects `"SingleAgent"` | injected key |
| Unity `ScholaEnvironment` | One | One | none on the C# state; adapter injects `"SingleAgent"` |
| Unity `TrainingSession` (US4) | One | One or many | Per-agent lists; `ProtoTrainingMapper` maps to proto keys |
| Unity `ScholaMultiAgentEnvironment` | One | Many | `agent_id` string |
| Unity `SingleAgentEnvironmentAdapter` | One | One | injected key `SingleAgent` |
| Python `GymEnv` | One | One | 1:1 wrap |
| Python `GymVectorEnv` / `sb3.VecEnv` | Many slots | Flattened `(env, agent)`; agents in one env finish together | slot index |
| Python `RayEnv` | Many | True multi-agent dicts | `agent_id` |
| Unity `SimpleStepper` (US5) | N/A | Many `IAgent`s, one `IPolicy` | list index, no episode |

No competitive/cooperative configs exist in Unity.

### 4.4 Platform limits (`<<optional>>`)

`GrpcTrainingServer` and the generated bindings are Editor-only assemblies (plugins in `Plugins/Grpc/`). Grpc.Core 2.46.6 ships no osx-arm64 native library, so Apple Silicon Editors need Rosetta. Player/IL2CPP gRPC and the `-ScholaPort=` player smoke are future work.

### 4.5 Historical notes

Current tree is the authority. Context only:

1. **`origin/US4`** — native gRPC spike: generated proto C# plus `GymStartupServer` implementing `StartGymConnector` only. Step/reset unimplemented.
2. **PR #17 / revert PR #18** — early TCP + JSON bridge was reverted, then restored as a `TrainingServer` + `schola.unity.bridge` path, with Unity-hosted gRPC added beside it later.
3. **TCP phase-out** — `TrainingServer`, the Python bridge and `schola unity bridge` were removed so Unity matches Unreal: the engine hosts `GymService` and Python connects directly. `TrainingSession` speaks `IMultiAgentEnvironment` (wrapping single-agent envs through `SingleAgentEnvironmentAdapter`) and does not implement `ITrainingStateSink`.

Sources: `Proto/GymConnector.proto`, `Proto/State.proto`, `Proto/Definitions.proto`, `Proto/StateUpdates.proto`, `Training/README.md`, `Training/Grpc/GrpcTrainingServer.cs`, `Training/Grpc/GymServiceImpl.cs`, `TrainingSession.cs`, `TrainingWire.cs`, `Resources/python/schola/gym/env.py`.

---

## 5. Local inference (US5)

**What to take away:** Load an ONNX model in Unity and drive agents without Python. Same Observe/Act path as training; no reward, terminated/truncated, reset, or training sink.

### 5.1 Components

```mermaid
classDiagram
  direction TB

  class PolicyRunner {
    +Agents IReadOnlyList~ScholaAgent~
    +Model ModelAsset
    +StartRunning()
  }
  class StepperRunner {
    +IsRunning bool
  }
  class IStepper {
    <<interface>>
    +Step()
  }
  class SimpleStepper {
  }
  class IPolicy {
    <<interface>>
    +Init(InteractionDefinition)
    +Think(obs out action)
  }
  class SentisPolicy {
  }
  class IAgent {
    <<interface>>
    +Observe() Point
    +Act(Point)
  }

  PolicyRunner --> StepperRunner : requires
  PolicyRunner ..> SentisPolicy : builds from ModelAsset
  PolicyRunner ..> SimpleStepper : wires
  SimpleStepper ..|> IStepper
  StepperRunner ..> IStepper : drives each frame interval
  SimpleStepper ..> IPolicy : Think
  SimpleStepper ..> IAgent : Observe and Act
  SentisPolicy ..|> IPolicy
```

`PolicyRunner` is the inspector entry: assign agents and a `ModelAsset`, enter Play Mode. It builds `SentisPolicy`, wraps agents in `SimpleStepper`, and starts `StepperRunner`.

`SentisPolicy` supports Dict spaces with **Box** observations and **Box or Discrete** actions. It does **not** support MultiBinary. `SimpleStepper` can drive many `IAgent`s with one shared `IPolicy` (inference-only multi-agent by list index, not a training multi-agent environment).

### 5.2 Inference step flow

```mermaid
sequenceDiagram
  participant PolicyRunner as PolicyRunner
  participant Runner as StepperRunner
  participant Stepper as SimpleStepper
  participant Agent as IAgent
  participant Policy as SentisPolicy

  Note over PolicyRunner,Policy: Start wires SentisPolicy and SimpleStepper onto StepperRunner
  Runner ->> Stepper: Step
  loop each living IAgent by list index
    Stepper ->> Agent: Observe
  end
  loop each observation
    Stepper ->> Policy: Think obs to action
  end
  loop each agent
    Stepper ->> Agent: Act
  end
  Stepper -->> Runner: success or fail
  Note over Stepper,Policy: No reward, episode flags, Reset, or sink. Agents by list index.
```

Sources: `Inference/PolicyRunner.cs`, `Inference/SentisPolicy.cs`, `Runtime/Steppers/SimpleStepper.cs`, `Runtime/Steppers/StepperRunner.cs`, `Runtime/Policies/IPolicy.cs`.

---

## 6. Training vs inference

Both loops share `IAgent.Observe` / `IAgent.Act`. Only the environment/training path has reward, episode flags, reset, and the gRPC connection.

| Concern | Training (US3 + US4) | Inference (US5) |
| --- | --- | --- |
| Entry | `GrpcTrainingServer` / `TrainingSession` or direct `ScholaEnvironment` | `PolicyRunner` / `StepperRunner` |
| Action source | Python trainer via gRPC `GymService` | `SentisPolicy.Think` |
| Reward / terminated / truncated | Yes, via optional `IReward` / `IEpisodeStatus` | No |
| Reset | Env `Reset` (single or multi); autoreset in `TrainingSession` | No |
| Agent identity | Unity-declared agent ids (adapter injects `"SingleAgent"`) | List index |
| Multi-agent | `ScholaMultiAgentEnvironment` on the training path | Inference-only many agents, one policy |
| MultiBinary in training | Supported in `TrainingWire` + `ProtoTrainingMapper` | Not supported in `SentisPolicy` |

---

## 7. Unity vs Unreal

**What to take away:** Unity mirrors Unreal’s single- and multi-agent environment contracts, splits reward/status into interfaces, keeps `IAgent` minimal, and hosts `GymService` in-process like Unreal's `URPCGymConnector`.

```mermaid
classDiagram
  direction LR

  class UnityIAgent {
    +Observe() Point
    +Act(Point)
  }
  class UnrealIAgent {
    <<Unreal>>
    +Define()
    +GetStatus() EAgentStatus
    +SetStatus(EAgentStatus)
    +Observe()
    +Act()
  }

  class UnityIEnvironment {
    +Step(Point) AgentState
  }
  class UnityIMultiAgentEnvironment {
    +Step(map) map~string AgentState~
  }
  class SingleAgentEnvironmentAdapter {
    wraps under SingleAgent
  }
  class UnrealISingleAgent {
    <<Unreal>>
    +InitializeEnvironment()
    +Step()
    +Reset()
  }
  class UnrealIScholaEnvironment {
    <<Unreal>>
    +Step() AgentStateMap
  }
  class UnrealIMultiAgent {
    <<Unreal>>
    +Step() AgentStateMap
  }

  class UnityIReward {
    <<placeholder>>
  }
  class UnityIEpisodeStatus {
    <<placeholder>>
  }
  class UnityITrainingStateSink {
    <<placeholder>>
  }
  class URPCGymConnector {
    <<Unreal>>
    +RunScriptOnPlay
  }
  class GrpcTrainingServer {
    +hosts GymService
    +RunScriptOnPlay
  }
  class LaunchableScript

  UnrealISingleAgent ..|> UnrealIScholaEnvironment : adapter key SingleAgent
  UnrealIMultiAgent ..|> UnrealIScholaEnvironment
  URPCGymConnector ..> UnrealIScholaEnvironment : TArray of envs
  SingleAgentEnvironmentAdapter ..|> UnityIMultiAgentEnvironment
  SingleAgentEnvironmentAdapter --> UnityIEnvironment : key SingleAgent
  GrpcTrainingServer ..> UnityIMultiAgentEnvironment
  GrpcTrainingServer --> LaunchableScript : Run Script On Play
  UnityIEnvironment ..> UnityIReward
  UnityIEnvironment ..> UnityIEpisodeStatus
  UnityIMultiAgentEnvironment ..> UnityIReward
  UnityIMultiAgentEnvironment ..> UnityIEpisodeStatus
```

Differences that matter for Unity training:

- Unreal `IAgent` also has `Define`, `GetStatus`, `SetStatus`. Unity `IAgent` is Observe/Act only; `ScholaAgent.Define` is concrete.
- Unreal environments fill `FAgentState.Reward` / `bTerminated` / `bTruncated` inside `Step`. They have no `IReward` / `IEpisodeStatus`.
- Unity `IMultiAgentEnvironment` matches Unreal `IMultiAgentScholaEnvironment`: maps keyed by agent id, with reward and episode flags filled per agent inside `Step`. `TrainingSession` drives that multi-agent interface; a single-agent environment is wrapped by `SingleAgentEnvironmentAdapter`.
- Both engines host `GymService` in-process: Unreal via `URPCGymConnector` / `UCommunicationManager`, Unity via `GrpcTrainingServer` / `GymServiceImpl`. Same RPCs, default port 8000, `-ScholaPort=` override and Python `GrpcProtocol` client. Unreal serves several environments; Unity serves env index `0`.
- Unreal **Run Script On Play** on `URPCGymConnector` ↔ Unity on `GrpcTrainingServer`: both can launch the trainer on Play and stop it when the session ends.

Sources: `Source/Schola/Public/Agent/AgentInterface.h`, `Source/ScholaTraining/Public/Environment/`, `Source/ScholaProtobuf/Public/GymConnectors/gRPC/gRPCGymConnector.h`.

---

## 8. Type inventory

| Type | Story | Status | Notes |
| --- | --- | --- | --- |
| `ISensor` | US1 | implemented | `InitSensor`, `GetObservationSpace`, `CollectObservations` |
| `PositionSensor` | US1 | implemented | 3-float world `BoxPoint`, key `"position"` |
| `IActuator` | US2 | implemented | `InitActuator`, `GetActionSpace`, `TakeAction` |
| `TranslateActuator` | US2 | implemented | 3-float `BoxPoint` delta; `ValidateAction` then `TakeAction` |
| `IAgent` | US1–US2 | implemented | Observe / Act only |
| `ScholaAgent` | US1–US2 | implemented | Concrete sensor/actuator lists; `ValidateAction` before `Act` |
| `Point` / `BoxPoint` / `DictPoint` / `DiscretePoint` | US1–US2 | implemented | No MultiDiscrete or Text |
| `MultiBinaryPoint` | US1–US4 | implemented | `List<bool> Values`; training via `TrainingWire` + `ProtoTrainingMapper`; no Sentis |
| `Space` / `BoxSpace` / `DictSpace` / `DiscreteSpace` | US1–US2 | implemented | No `Contains` / bound enforcement on Runtime types |
| `MultiBinarySpace` | US1–US4 | implemented | `Shape` = Gymnasium `MultiBinary(n)`; node kind `multi_binary` |
| `IEnvironment` | US3 | implemented | Mirrors Unreal `ISingleAgentScholaEnvironment` |
| `ScholaEnvironment` | US3 | implemented | One `ScholaAgent`; `Seed` / `SetOptions` no-ops |
| `IReward` | US3 | placeholder | No Runtime class; test fakes; sample `TrainingDemoTask` |
| `IEpisodeStatus` | US3 | placeholder | Independent terminated / truncated; sample `TrainingDemoTask` |
| `AgentState` / `InitialAgentState` | US3 | implemented | Hand-written proto mirrors; no agent-id field |
| `InteractionDefinition` | US3 | implemented | ObservationSpace + ActionSpace |
| `ITrainingStateSink` | US4 | placeholder | Singular submit plus `SubmitStates` / `SubmitInitialStates` for agent-id maps; unused by the training connector |
| `TrainingScriptSettings` | US4 | implemented | Script type, Python env, builtin/custom args; builds `LaunchableScript` |
| `BuiltinTrainingSettings` | US4 | implemented | Timesteps, seed, checkpoint, ONNX export for builtin `schola … unity train` |
| `CustomTrainingSettings` | US4 | implemented | Launch path plus `--Name Value` args and `--Flag` flags |
| `ScriptArgument` | US4 | implemented | Name/value pair for custom scripts |
| `LaunchableScript` | US4 | implemented | Hidden child process; Console output; kill process tree |
| `ScriptArgBuilder` | US4 | implemented | Fluent `--name value` / flags; quotes paths with spaces |
| `ScriptType` / `PythonEnvironmentType` / `PythonScriptType` | US4 | implemented | Enums mirroring Unreal script settings (no Built-in Python) |
| `GrpcTrainingServerEditor` | US4 | implemented | Custom inspector; greys script settings until Run Script On Play |
| `TrainingSession` | US4 | implemented | Speaks `IMultiAgentEnvironment`; autoreset when every agent is done |
| `TrainingWire` | US4 | implemented | Per-agent request/response types; encode/decode/validate including `multi_binary` |
| `GymServiceImpl` / `ProtoTrainingMapper` | US4 | implemented | `GymService` RPCs mapped onto `TrainingSession`; forwards Unity agent ids |
| `IPolicy` / `SentisPolicy` | US5 | implemented | Local ONNX; Box obs; Box/Discrete actions; no MultiBinary |
| `PolicyRunner` | US5 | implemented | Inspector entry: agents + `ModelAsset` → Sentis + stepper |
| `IStepper` / `SimpleStepper` / `StepperRunner` | US5 | implemented | Observe-think-act; no reward or reset |
| `GrpcTrainingServer` / Unity-hosted `GymService` | US4 | implemented (Editor) | The training transport; loopback :8000, `-ScholaPort=`, one request per `Update`; optional Run Script On Play; player support still future |
| `IMultiAgentEnvironment` | multi-agent | implemented | Mirrors Unreal `IMultiAgentScholaEnvironment`; maps keyed by agent id; omit action to keep terminal state, send action to revive |
| `ScholaMultiAgentEnvironment` | multi-agent | implemented | Many `ScholaAgent`s by id; validates all actions before any `Act`; per-agent reward/status; on `TrainingSession` path |
| `SingleAgentEnvironmentAdapter` | multi-agent | implemented | Wraps `IEnvironment` under `DefaultAgentId` (`SingleAgent`) for `TrainingSession` |
| `IMultiAgentScholaEnvironment` | Unreal | Unreal | Comparison type. Unity equivalent is `IMultiAgentEnvironment` |
