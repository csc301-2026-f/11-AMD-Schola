# AMD Schola Unity — architecture overview (UML)

Simplified view of US1–US5 on `main`: Runtime agents and environments, the Python↔Unity gRPC training connection, and local inference. For exhaustive diagrams, sequences, and type inventory, see [`us1-us4-uml.md`](us1-us4-uml.md) (filename is historical; that file already covers US5).

**Training path (Unreal parity):** Unity hosts Schola's `GymService` in-process through `GrpcTrainingServer` (`Training/Grpc/`, `Training/Generated/`, `Plugins/Grpc/`; loopback, insecure credentials, default port 8000, `-ScholaPort=` override). Python connects with the same `GrpcProtocol` it uses for Unreal. States return in the RPC responses. There is no Python bridge or TCP training server.

---

## 1. Layered architecture

**Takeaway:** Runtime owns Observe/Act and episodes. Training reaches Runtime through Unity's in-process gRPC `GymService`, `TrainingBatchSession` and per-environment `TrainingSession`s. Inference reuses the same agent loop without rewards, reset, or Python.

```mermaid
classDiagram
  direction TB

  %% —— Python Integration ——
  class VecEnv {
    <<Python SB3>>
    one slot per agent
    ordered env indices
  }
  class GrpcProtocol {
    <<Python>>
    GymServiceStub
  }

  %% —— Unity Training US4 ——
  class GrpcTrainingServer {
    loopback :8000 insecure
    +StartServer()
    +PumpRequests()
    +StopServer()
    +RunScriptOnPlay bool
  }
  class GymServiceImpl {
    StartGymConnector
    RequestTrainingDefinition
    UpdateState
  }
  class TrainingBatchSession {
    +Handle(TrainingRequest) TrainingResponse
  }
  class TrainingSession {
    +Handle(TrainingRequest) TrainingResponse
  }
  class TrainingWire {
    <<static>>
    +EncodeSpace / EncodePoint
    +DecodePoint / Validate
  }
  class TrainingScriptSettings {
    +GetLaunchableScript(port, timeout)
  }
  class LaunchableScript {
    +LaunchScript()
    +KillScript()
  }

  %% —— Unity Runtime US1–US3 ——
  class IScholaEnvironment {
    <<interface>>
    +Initialize() map~string InteractionDefinition~
    +Reset() map~string InitialAgentState~
    +Step(map) map~string AgentState~
  }
  class ScholaEnvironment {
    +DefaultAgentId SingleAgent
    +SetAgent(ScholaAgent)
    +SetAgents(map)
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
    +Act(Point)
  }
  class ISensor {
    <<interface>>
    +GetObservationSpace() Space
    +CollectObservations() Point
  }
  class PositionSensor {
    +ObservationKey string
  }
  class IActuator {
    <<interface>>
    +GetActionSpace() Space
    +TakeAction(Point)
  }
  class TranslateActuator {
    +ActionKey string
  }
  class IReward {
    <<interface>>
    <<placeholder>>
    +ComputeReward() float
  }
  class IEpisodeStatus {
    <<interface>>
    <<placeholder>>
    +GetStatus(out terminated out truncated)
  }
  class AgentState {
    +Observations Point
    +Reward float
    +Terminated bool
    +Truncated bool
  }
  class IPolicy {
    <<interface>>
    +Init(InteractionDefinition) bool
    +Think(Point observations, out Point actions) bool
  }
  class IStepper {
    <<interface>>
    +Init(agents, policy) bool
    +Step() bool
  }
  class SimpleStepper

  %% —— Unity Inference US5 ——
  class PolicyRunner {
    +FramesPerStep int
    +IsRunning bool
    +StartRunning()
    +StopRunning()
  }
  class SentisPolicy {
    +Init(InteractionDefinition) bool
    +Think(observations, out actions) bool
  }

  %% Relationships
  VecEnv --> GrpcProtocol
  GrpcProtocol ..> GymServiceImpl : gRPC GymService

  GrpcTrainingServer *-- GymServiceImpl
  GymServiceImpl ..> GrpcTrainingServer : RunOnMainThread
  GymServiceImpl --> TrainingBatchSession
  TrainingBatchSession "1" *-- "1..*" TrainingSession : registration order
  GrpcTrainingServer ..> TrainingScriptSettings : Run Script On Play
  TrainingScriptSettings ..> LaunchableScript
  TrainingSession ..> TrainingWire
  TrainingSession --> IScholaEnvironment

  ScholaEnvironment ..|> IScholaEnvironment
  ScholaEnvironment "1" *-- "*" ScholaAgent : by agent id
  ScholaEnvironment ..> IReward : optional
  ScholaEnvironment ..> IEpisodeStatus : optional
  ScholaEnvironment ..> AgentState : Step

  ScholaAgent ..|> IAgent
  PositionSensor ..|> ISensor
  TranslateActuator ..|> IActuator
  ScholaAgent "1" *-- "*" PositionSensor
  ScholaAgent "1" *-- "*" TranslateActuator

  SimpleStepper ..|> IStepper
  SentisPolicy ..|> IPolicy
  PolicyRunner --> SentisPolicy
  PolicyRunner --> SimpleStepper : Step every N frames
  SimpleStepper --> IPolicy
  SimpleStepper --> IAgent
```

**Cardinality:** One Unity environment per server (index 0). Agents are keyed by id, and a lone agent with no id is called `"SingleAgent"`. Python `GymEnv` stays one agent per env; `schola unity train` uses SB3 `VecEnv` and can train many agents on that single env (shared policy).

**Sensor/actuator lists:** `ScholaAgent` stores concrete `PositionSensor` / `TranslateActuator` lists, not `ISensor` / `IActuator`. New sensor or actuator types require an agent code change.

**Shared loop:** Training and inference both call `IAgent.Observe` / `IAgent.Act`. Only training uses environment reward, terminated/truncated, reset, and the gRPC connection.

Sources: `Runtime/`, `Training/`, `Inference/`, `Proto/GymConnector.proto`, `Resources/python/schola/scripts/unity.py`.

---

## 2. Space / Point model

**Takeaway:** Spaces describe legal shapes; points carry values. Default agents are Box leaves under Dict. Discrete and MultiBinary exist for nesting and training; `SentisPolicy` has no MultiBinary.

```mermaid
classDiagram
  direction TB

  class Space {
    <<abstract>>
  }
  class BoxSpace {
    +Dimensions
    +Shape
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
  DictSpace o-- Space

  Point <|-- BoxPoint
  Point <|-- DictPoint
  Point <|-- DiscretePoint
  Point <|-- MultiBinaryPoint
  DictPoint o-- Point
```

Session node kinds: `"dict"` | `"box"` | `"discrete"` | `"multi_binary"`, mapped to and from proto by `ProtoTrainingMapper`. Proto `MultiDiscrete` / `Text` are unimplemented in Unity.

Sources: `Runtime/Spaces/`, `Runtime/Points/`, `Training/TrainingWire.cs`, `Training/Grpc/ProtoTrainingMapper.cs`.

---

## 3. One training step (behavioral anchor)

```mermaid
sequenceDiagram
  participant Py as GrpcProtocol
  participant Impl as GymServiceImpl
  participant Srv as GrpcTrainingServer
  participant Ses as TrainingSession
  participant Env as IScholaEnvironment
  participant Ag as ScholaAgent

  Py->>Impl: UpdateState(step)
  Impl->>Srv: RunOnMainThread (queued)
  Srv->>Ses: via TrainingBatchSession in Update (one session per env)
  Ses->>Env: Step(actions for live agents)
  Env->>Ag: Act then Observe
  Env-->>Ses: AgentState map for those agents
  Ses->>Ses: add the saved terminal state of each finished agent
  Ses-->>Impl: TrainingResponse
  Impl-->>Py: State (training_state)
```

`TrainingBatchSession` validates the whole batch before stepping and gathers responses in registration order. Each `TrainingSession` may autoreset when every agent in its environment is done. Environments do not auto-reset inside `Step`.

---

## 4. Unity vs Unreal (parity notes)

Short comparison for partner discussions (no full Unreal UML here):

1. **Environments** — Unity has one `IScholaEnvironment` contract keyed by agent id, like Unreal's type-erased `IScholaEnvironment`. Unreal needs separate single- and multi-agent interfaces for Blueprints, but Unity does not, so one `ScholaEnvironment` serves both and a lone agent with no id is called `"SingleAgent"`. The finished-agent rule that Unreal keeps in `TScholaEnvironment::Step` lives in `TrainingSession`.
2. **Agent surface** — Unreal `IAgent` includes `Define` / status; Unity `IAgent` is Observe/Act only (`Define` is concrete on `ScholaAgent`).
3. **Reward / done** — Unreal fills reward and flags inside env `Step`; Unity splits them into optional `IReward` / `IEpisodeStatus` (no Runtime framework class; samples implement them).
4. **Connector** — Both engines host `GymService` in-process: Unreal through `URPCGymConnector`, Unity through `GrpcTrainingServer`. Same RPCs, default port 8000, `-ScholaPort=` override and Python client. Both serve multiple environments on one connection; Unity uses the ordered Environments list for ids.
5. **Run Script On Play** — Same idea on both sides (`URPCGymConnector` ↔ `GrpcTrainingServer` + `LaunchableScript`): launch the trainer on Play, stop when the session ends.

---

## Legend

| Marker | Meaning |
| --- | --- |
| Solid types | On `main` in Runtime, Training, Inference, or Python |
| `<<placeholder>>` | Contract with no Runtime framework class (`IReward`, `IEpisodeStatus`) |
| Dashed links | Optional binding or cross-process dependency |