# US1–US5 Unity architecture (UML)

US1 (observations), US2 (actions), US3 (episodes), US4 (train through Schola), and US5 (run a trained policy) are implemented on `main`.

## Overview

The Unity package has three cooperating layers:

1. **Runtime agent and environment (US1–US3)** — Sensors collect observations, actuators apply actions, `ScholaAgent` aggregates them. Authors attach **Single Agent Environment** (one agent, box API) or **Multi Agent Environment** (dictionary API, agents keyed by id). Both extend `ScholaEnvironmentComponent` and share `EnvironmentAgentBinder` for reward/status lookup. Optional `IReward` / `IEpisodeStatus` per agent.
2. **Training connection (US4)** — As in Unreal, Unity hosts Schola’s `GymService` gRPC API in-process: `GrpcTrainingServer` → `GymServiceImpl` → `TrainingSession` → `IScholaEnvironment`, resolved from each view via `AsTrainingEnvironment()` (`SingleAgentAdapter` or `MultiAgentEnvironment`). Python connects with `GrpcProtocol`, the same client it uses for Unreal. The server can launch the trainer on Play (**Run Script On Play**). Python `GymEnv` remains one agent per env; `schola unity train` uses SB3 `VecEnv` so it can also train a scene with several agents (shared policy, agents finish together). **Single Agent Environment** always wires the lone agent as `"SingleAgent"`.
3. **Local inference (US5)** — `PolicyRunner` / `SentisPolicy` drive the same `IAgent.Observe` / `IAgent.Act` loop without rewards, episode flags, or Python.

Both training and inference share the agent’s observation and action path. Only training uses the environment’s reward, terminated/truncated, reset, and gRPC connection.

```mermaid
flowchart LR
  subgraph shared ["Shared Runtime US1 to US3"]
    Agent["ScholaAgent"]
    Single["SingleAgentEnvironment"]
    Multi["MultiAgentEnvironment"]
    Adapter["SingleAgentAdapter"]
    Single --> Adapter
    Multi --> Agent
    Adapter --> Agent
  end

  subgraph train ["Training US4"]
    Py["Python GrpcProtocol"]
    Server["GrpcTrainingServer GymService"]
    Session["TrainingSession"]
    EnvIface["IScholaEnvironment"]
    Py --> Server --> Session --> EnvIface
    EnvIface --> Adapter
    EnvIface --> Multi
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
4. [Episodes and environment (US3)](#3-episodes-and-environment-us3) ([agents and ids](#32-agents-and-ids))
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
| placeholder | `<<placeholder>>` | Contract on `main` with no Runtime framework class (`IReward`, `IEpisodeStatus`) |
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
    batch["TrainingBatchSession ordered environments"]
    server --> gymService --> batch --> session --> wire
    server -.-> scriptSettings
    server -.-> launchableScript
  end

  subgraph unityRuntime ["Unity Runtime US1 to US3 — implemented"]
    singleView["SingleAgentEnvironment"]
    multiView["MultiAgentEnvironment"]
    adapter["SingleAgentAdapter"]
    envIface["IScholaEnvironment"]
    agent["ScholaAgent"]
    sensors["ISensor / PositionSensor"]
    actuators["IActuator / TranslateActuator"]
    reward["IReward placeholder"]
    status["IEpisodeStatus placeholder"]
    singleView --> adapter --> envIface
    multiView --> envIface
    multiView -->|"many, by id"| agent
    adapter -->|"SingleAgent"| agent
    multiView -.->|"per agent"| reward
    multiView -.->|"per agent"| status
    adapter -.->|"per agent"| reward
    adapter -.->|"per agent"| status
    sensors --> agent
    agent --> actuators
  end

  subgraph unityInference ["Unity Inference US5 — implemented"]
    policyRunner["PolicyRunner"]
    stepper["SimpleStepper"]
    policy["IPolicy / SentisPolicy"]
    policyRunner --> stepper
    policyRunner --> policy
    stepper --> policy
  end

  proto["Proto GymService contract"]
  grpcClient -->|"gRPC loopback :8000"| server
  session --> envIface
  stepper --> agent
  gymService --- proto
  grpcClient --- proto
```

Training entry: `schola unity train` connects `GrpcProtocol(..., credential_mode="insecure")` to `GrpcTrainingServer` (default port 8000, `-ScholaPort=` override). With **Run Script On Play**, entering Play Mode launches that trainer as a child process instead of using a terminal (skip with `-ScholaDisableScript`). States return in RPC responses. Python `GymEnv` remains one agent per env; `schola unity train` reaches one or many agents on env index `0` via SB3 `VecEnv`.

Sources: `Unity/com.amd.schola/Runtime/`, `Inference/`, `Training/`, `Training/README.md`, `Proto/GymConnector.proto`, `Resources/python/schola/scripts/unity.py`.

---

## 2. Observations and actions (US1–US2)

**What to take away:** Developers attach sensors and actuators to a `ScholaAgent`. The agent exposes Dict-shaped observation and action spaces/points. Built-in sensors use Box observations; actuators use Box or Teleport’s native MultiDiscrete actions. Discrete, MultiDiscrete and MultiBinary also exist as data types for training and nesting under Dict.

### 2.1 Agent composition

`ScholaAgent` implements `IAgent` and composes any MonoBehaviour that implements `ISensor` / `IActuator`, exposed as `IReadOnlyList<ISensor>` / `IReadOnlyList<IActuator>`. A custom sensor or actuator needs no change to the agent. Unity cannot serialize interface fields, so the Inspector lists are `List<MonoBehaviour>`. A component that does not implement the list's interface logs a warning in the Editor and throws `InvalidOperationException` when the agent uses it. Empty or destroyed slots read as `null` and are skipped. Dropping a GameObject with exactly one matching component into a list replaces it with that component. `Init()` initialises every sensor and actuator and warns if a list is empty. `PositionSensor` and `TranslateActuator` take a `Coordinates` option (`CoordinateSpace.World` by default, or `Local` for parent-relative positions). Blank keys throw. Duplicate keys warn, and the last component with that key wins.

```mermaid
classDiagram
  direction TB

  class ISensor {
    <<interface>>
    +ObservationKey string
    +InitSensor()
    +GetObservationSpace() Space
    +CollectObservations() Point
  }
  class PositionSensor
  class IActuator {
    <<interface>>
    +ActionKey string
    +InitActuator()
    +GetActionSpace() Space
    +ValidateAction(Point)
    +TakeAction(Point)
  }
  class TranslateActuator
  class IAgent {
    <<interface>>
    +Define() Space
    +DefineActionSpace() Space
    +Observe() Point
    +Act(Point)
  }
  class ScholaAgent {
    +Sensors IReadOnlyList~ISensor~
    +Actuators IReadOnlyList~IActuator~
    +SetSensors(IEnumerable~ISensor~)
    +SetActuators(IEnumerable~IActuator~)
    +Define() Space
    +DefineActionSpace() Space
    +Observe() Point
    +ValidateAction(Point)
    +Act(Point)
  }

  PositionSensor ..|> ISensor
  TranslateActuator ..|> IActuator
  ScholaAgent ..|> IAgent
  ScholaAgent "1" o-- "*" ISensor : Sensors
  ScholaAgent "1" o-- "*" IActuator : Actuators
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
  class MultiDiscreteSpace {
    +List~int~ High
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
  class MultiDiscretePoint {
    +List~int~ Values
  }
  class MultiBinaryPoint {
    +Values List~bool~
  }

  Space <|-- BoxSpace
  Space <|-- DictSpace
  Space <|-- DiscreteSpace
  Space <|-- MultiDiscreteSpace
  Space <|-- MultiBinarySpace
  BoxSpace *-- BoxSpaceDimension
  DictSpace o-- Space

  Point <|-- BoxPoint
  Point <|-- DictPoint
  Point <|-- DiscretePoint
  Point <|-- MultiDiscretePoint
  Point <|-- MultiBinaryPoint
  DictPoint o-- Point
```

### 2.3 Behavior and limits

- `Define()` builds a `DictSpace` keyed by each sensor's `ISensor.ObservationKey` (`PositionSensor` defaults to `"position"`).
- `Observe()` builds a matching `DictPoint` from each sensor's `CollectObservations`.
- `DefineActionSpace()` builds a `DictSpace` keyed by each actuator's `IActuator.ActionKey` (`TranslateActuator` defaults to `"translate"`). Duplicate keys warn and last-write-wins.
- `ScholaAgent.ValidateAction(Point)` and `IActuator.ValidateAction(Point)` check payload shape without moving. `ValidateAction` is on `IActuator` but not on `IAgent`.
- `Act(Point)` calls `ValidateAction` first (requires a `DictPoint`, every actuator key present, and every actuator's `ValidateAction` to pass), then calls each actuator's `TakeAction`. A bad payload for any actuator throws and leaves the scene unchanged. The environment binder validates every agent in a step first and then applies the actions without validating them again.
- `MultiBinarySpace` / `MultiBinaryPoint` mirror Gymnasium `MultiBinary(n)` (`Shape`, `List<bool> Values`). They nest under Dict and round-trip through training (`shape: [n]`, `boolValues`). There is no dedicated MultiBinary sensor or actuator; built-in sensors emit Box observations; native Teleport emits MultiDiscrete actions. `SentisPolicy` does not support MultiBinary.
- `MultiDiscreteSpace` / `MultiDiscretePoint` use per-axis category counts (`High`) and integer values. They round-trip through training (`multi_discrete`), native Teleport and integer Sentis outputs. Proto `Text` remains unimplemented in Unity.
- No `Space.Contains` / bound enforcement on Runtime types; training validation lives in `TrainingWire.Validate`.
- Unity `IAgent` has `Define` / `DefineActionSpace` / `Observe` / `Act`. It has no `GetStatus` / `SetStatus` (those exist on Unreal `IAgent`; see [Unity vs Unreal](#7-unity-vs-unreal)). A stepper uses `Define` / `DefineActionSpace` to initialise its policy.

Sources: `Runtime/Sensors/`, `Runtime/Actuators/`, `Runtime/Agent/`, `Runtime/Points/`, `Runtime/Spaces/`, `Training/TrainingWire.cs`.

---

## 3. Episodes and environment (US3)

**What to take away:** User-facing **Single Agent Environment** and **Multi Agent Environment** components extend `ScholaEnvironmentComponent`. Training hosts resolve `IScholaEnvironment` through `AsTrainingEnvironment()`. The adapter path always keys the lone agent `"SingleAgent"`; the multi path keys agents by string id (blank id → GameObject name only, never `"SingleAgent"`). `Initialize`, `Reset` and `Step` on `IScholaEnvironment` take and return maps keyed by that id, because `AgentState` has no agent-id field. Reward and episode status come from optional components that `EnvironmentAgentBinder` finds for each agent. The environment only moves the agents it is given actions for, and the rule for agents that finish before the others lives in `TrainingSession` (see [§4.1](#41-shipped-connection)).

### 3.1 Environment types

`IReward` and `IEpisodeStatus` have no Runtime framework class, so tests supply fakes and the samples (`TrainingDemoTask`, `DangerZoneTask` and `MultiAgentTrainingDemoTask` in `Samples~/`) implement them.

```mermaid
classDiagram
  direction TB

  class ScholaEnvironmentComponent {
    <<abstract>>
    +AsTrainingEnvironment() IScholaEnvironment
  }
  class SingleAgentEnvironment {
    +SetAgent(ScholaAgent)
  }
  class SingleAgentAdapter {
    +DefaultAgentId SingleAgent
  }
  class MultiAgentEnvironment {
    -m_Agents List~AgentSlot~
    +SetAgent(id ScholaAgent)
    +AddAgent(id ScholaAgent)
    +SetAgents(pairs of id and ScholaAgent)
  }
  class EnvironmentAgentBinder {
  }
  class IScholaEnvironment {
    <<interface>>
    +Initialize() map~string InteractionDefinition~
    +Seed(int)
    +SetOptions(IReadOnlyDictionary)
    +Reset() map~string InitialAgentState~
    +Step(map~string Point~) map~string AgentState~
  }
  class AgentSlot {
    +Id string
    +Agent ScholaAgent
  }
  class ScholaAgent {
    +Define() Space
    +DefineActionSpace() Space
    +ValidateAction(Point)
    +Act(Point)
    +Observe() Point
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

  ScholaEnvironmentComponent <|-- SingleAgentEnvironment
  ScholaEnvironmentComponent <|-- MultiAgentEnvironment
  SingleAgentEnvironment --> SingleAgentAdapter : AsTrainingEnvironment
  SingleAgentAdapter ..|> IScholaEnvironment
  MultiAgentEnvironment ..|> IScholaEnvironment
  MultiAgentEnvironment "1" *-- "*" AgentSlot
  AgentSlot --> ScholaAgent
  SingleAgentAdapter --> EnvironmentAgentBinder
  MultiAgentEnvironment --> EnvironmentAgentBinder
  SingleAgentAdapter ..> InteractionDefinition : Initialize
  MultiAgentEnvironment ..> InteractionDefinition : Initialize
  SingleAgentAdapter ..> InitialAgentState : Reset
  MultiAgentEnvironment ..> InitialAgentState : Reset
  SingleAgentAdapter ..> AgentState : Step
  MultiAgentEnvironment ..> AgentState : Step
  EnvironmentAgentBinder ..> IReward : per agent optional
  EnvironmentAgentBinder ..> IEpisodeStatus : per agent optional
```

`IScholaEnvironment` matches Unreal's type-erased `IScholaEnvironment`, with C# return values instead of out-params. Unity mirrors Unreal's view/adapter split: **Single Agent Environment** for authors, **SingleAgentAdapter** on the training path (fixed `"SingleAgent"` key); **Multi Agent Environment** implements `IScholaEnvironment` directly with per-agent ids.

### 3.2 Agents and ids

`Initialize` decides which agents the environment runs and what each one is called. It runs once, so calling it again returns the same definitions and keeps the first pose snapshot. Reconfiguring agents invalidates bindings so the next `Initialize` binds again.

**Single Agent Environment** — assign one agent (`SetAgent` or the **Agent** field). `SingleAgentAdapter.Initialize` always registers that agent under `"SingleAgent"`.

**Multi Agent Environment** — `Initialize` uses the following flow:

```mermaid
flowchart TD
  start["Initialize"] --> list{"Agents list empty?"}
  list -->|yes| found["every active ScholaAgent under this GameObject"]
  list -->|no| assigned["the agents in the list"]
  found --> any{"at least one agent?"}
  assigned --> any
  any -->|no| fail["throw InvalidOperationException"]
  any -->|yes| ids["blank id becomes the GameObject name only"]
  ids --> check{"empty slot, same agent twice, or duplicate id?"}
  check -->|yes| fail
  check -->|no| bound["agents bound by id"]
```

- **Single Agent Environment:** training always uses the `"SingleAgent"` key (`SingleAgentAdapter.DefaultAgentId`), matching Unreal's single-agent adapter.
- **Multi Agent Environment:** a blank id resolves to the agent's GameObject name; this path never emits `"SingleAgent"`. An empty **Agents** list auto-collects every active `ScholaAgent` under the GameObject.
- `SetAgent(id, agent)`, `AddAgent`, and `SetAgents` configure the multi-agent list; `RemoveAgent` / `ClearAgents` clear entries.
- A duplicate id throws with a message that asks for unique ids.

### 3.3 Finding reward and episode status

The environment looks for each agent's `IReward` and `IEpisodeStatus` on every `Reset` and `Step`, so components added or removed while the game runs are picked up.

```mermaid
flowchart TD
  start["hook for one agent"] --> onAgent{"on the agent's GameObject?"}
  onAgent -->|yes| use["use it"]
  onAgent -->|no| children{"on an active child, searched depth first, skipping nested ScholaAgents?"}
  children -->|yes| use
  children -->|no| lone{"exactly one agent and the hook is anywhere under the environment?"}
  lone -->|yes| use
  lone -->|no| none["no hook, so reward is 0 and both flags are false"]
```

With one agent, a hook anywhere under the environment is found, including on the environment's own GameObject or on a sibling of the agent. With several agents, only the agent and its children are searched, and `Initialize` logs a warning when hooks sit on the environment's own GameObject. `Initialize` also warns about each agent that has no `IReward` (its reward is always 0) or no `IEpisodeStatus` (its episodes never end on their own).

### 3.4 Step flow

Every id and action is checked before any agent moves, so one bad action leaves the whole scene unchanged. Observations are taken only after every agent has acted.

```mermaid
sequenceDiagram
  actor Caller
  participant Env as IScholaEnvironment
  participant Agent as ScholaAgent
  participant Actuator as TranslateActuator
  participant Reward as IReward
  participant Status as IEpisodeStatus

  Caller ->> Env: Step with a map of actions by agent id
  Note over Env: Throws if Initialize has not run
  loop each action
    Env ->> Env: check the id is known and the action is not null
    Env ->> Agent: ValidateAction
  end
  Note over Env,Agent: Any bad id or action throws before an agent moves
  loop each action
    Env ->> Agent: Act
    Agent ->> Agent: ValidateAction
    Agent ->> Actuator: TakeAction BoxPoint
  end
  loop each stepped agent
    Env ->> Reward: ComputeReward
    Env ->> Status: GetStatus
    Env ->> Agent: Observe
  end
  Env -->> Caller: map of AgentState for the stepped agents only
```

### 3.5 Reset flow

```mermaid
sequenceDiagram
  actor Caller
  participant Env as IScholaEnvironment
  participant Reward as IReward
  participant Status as IEpisodeStatus
  participant Agent as ScholaAgent

  Caller ->> Env: Reset
  alt Initialize has not run
    Env -->> Caller: empty map
  else initialized
    Env ->> Env: RestorePoses
    loop each agent
      Env ->> Reward: OnEpisodeReset
      Env ->> Status: OnEpisodeReset, skipped when it is the same component as Reward
    end
    loop each agent
      Env ->> Agent: Observe
    end
    Env -->> Caller: map of InitialAgentState by agent id
  end
```

Unity also calls a method named `Reset` when the component is added in the Editor, which is why `Reset` does nothing before `Initialize`.

### 3.6 Behavior details

- Dictionary key is agent identity; `AgentState` / `InitialAgentState` have no agent-id field.
- Agent set is fixed by `Initialize`. Every `Reset` returns one entry per those ids.
- Config: non-empty unique ids; the same `ScholaAgent` cannot be registered twice; empty slots throw.

- `Initialize()` inits every agent's sensors and actuators, snapshots the local poses of each agent's hierarchy plus its actuator transforms (actuators may sit on a parent or sibling), and returns `InteractionDefinition(agent.Define(), agent.DefineActionSpace())` for each id. Later calls return the same definitions, so a reconnecting trainer cannot replace the snapshot mid-episode.
- `Reset()` restores the snapshot, calls `OnEpisodeReset` once on each agent's hooks (once in total when one component is both the reward and the status) and returns observations only, with no reward or done flags. The environment never resets itself after a terminal step, so the caller or `TrainingSession` autoreset has to call `Reset`.
- `Step()` moves only the agents in the action map. An agent that is left out is not moved, its hooks are not called and it is missing from the result.
- The environment keeps no record of which agents have finished. `TrainingSession` does that, and the episode is complete only when every agent is terminated or truncated.
- `Seed` and `SetOptions` are no-ops, and `AgentState.Info` stays empty. `TrainingSession` calls `SetOptions` only when the reset request carries options, like Unreal.
- `GymServiceImpl` forwards the agent ids Unity declares under each registered environment index and does not add ids of its own.

Sources: `Runtime/Environment/`, `Runtime/TrainingDataTypes/`, `Runtime/Common/InteractionDefinition.cs`, `Samples~/TrainingDemo/Runtime/`.

---

## 4. Training through Schola (US4)

**What to take away:** Trainers speak the usual Schola `GymService` RPCs to a server Unity hosts, exactly as with Unreal. `GrpcTrainingServer` serializes `ScholaEnvironmentComponent` views and resolves each through `AsTrainingEnvironment()` before running requests on the main thread against `IScholaEnvironment`.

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
    envIface["IScholaEnvironment"]
    views["SingleAgentEnvironment or MultiAgentEnvironment"]
    batch["TrainingBatchSession ordered environments"]
    server --> gymService --> batch --> session
    session --> wire
    session --> envIface
    views -->|AsTrainingEnvironment| envIface
  end

  grpcClient -->|"GymService RPCs"| server
```

Roles:

1. **`GrpcTrainingServer`** — MonoBehaviour (Unreal: `URPCGymConnector`); Grpc.Core server on loopback with insecure credentials (default port 8000, `-ScholaPort=` override); gRPC threads enqueue work and one request runs per `Update` on the main thread; requests not started by their deadline fail with `DEADLINE_EXCEEDED`. Serializes `ScholaEnvironmentComponent` (`SingleAgentEnvironment` / `MultiAgentEnvironment`) and resolves `AsTrainingEnvironment()` for each entry in the ordered Environments list through `TrainingBatchSession`, with ids starting at 0. An empty list falls back to the Environment field or the component on its own GameObject. Optionally launches a training script on Play via `TrainingScriptSettings` → `LaunchableScript`, and kills it in `StopServer` (see [§4.2](#42-run-script-on-play)).
2. **`GymServiceImpl`** — Implements `StartGymConnector`, `RequestTrainingDefinition` and `UpdateState`; maps proto ↔ session types with `ProtoTrainingMapper` and session errors to gRPC status codes.
3. **`TrainingSession`** — Commands `start`, `definition`, `reset`, `step`, `close` against `IScholaEnvironment`. Autoreset: `0=SAME_STEP`, `1=NEXT_STEP`, `2=DISABLED`. The environment is done only when every agent is done. It is also the only place that remembers which agents have finished, as the diagram below shows.
4. **`TrainingWire`** — In-memory request/response types and encode/decode/validate for spaces and points, with per-agent definition, action and state lists. Kinds: `"dict"` | `"box"` | `"discrete"` | `"multi_binary"` (`shape: [n]`, point `boolValues`).

Python `UpdateState` carries `Reset` or `Step` (or `CLOSED` status); `GymServiceImpl` maps those to session `reset` / `step` / `close`. Auto-reset is a per-environment `TrainingSession` concern; `TrainingBatchSession` validates actions across all sessions before stepping and collects their results. Environments never reset themselves. States return in the `State` response, with no per-environment callback.

How `TrainingSession` handles an agent that finishes before the others, matching Unreal `TScholaEnvironment::Step` and RLlib:

```mermaid
sequenceDiagram
  participant Py as Python trainer
  participant Ses as TrainingSession
  participant Env as IScholaEnvironment

  Py ->> Ses: step with actions for agentA and agentB
  Ses ->> Env: Step(agentA, agentB)
  Env -->> Ses: agentA terminated, agentB live
  Ses ->> Ses: save agentA's terminal state
  Py ->> Ses: step with an action for agentB only
  Ses ->> Env: Step(agentB)
  Env -->> Ses: state for agentB
  Ses -->> Py: agentB's new state plus agentA's saved terminal state
  Py ->> Ses: step with actions for agentA and agentB
  Note over Ses: An action for a finished agent steps it again
  Ses ->> Env: Step(agentA, agentB)
```

A live agent with no action, an unknown id or a duplicate id is rejected before the environment is touched. A reset clears the saved terminal states.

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
  class TrainingScriptSettingsDrawer {
    <<Editor>>
    +Draw(settings)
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
  GrpcTrainingServerEditor ..> TrainingScriptSettingsDrawer : draws Script Settings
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
- `GrpcTrainingServerEditor` draws **Script Settings** through `TrainingScriptSettingsDrawer`, greys them until Run Script On Play is ticked and only shows fields for the chosen options. Pasted paths are trimmed of spaces and quotes.
- Pass `-ScholaDisableScript` on the command line to skip the launch without changing the inspector setting.

Sources: `Training/Grpc/GrpcTrainingServer.cs`, `Training/TrainingScriptSettings.cs`, `Training/LaunchableScript.cs`, `Training/ScriptArgBuilder.cs`, `Training/Editor/GrpcTrainingServerEditor.cs`, `Training/Editor/TrainingScriptSettingsDrawer.cs`, `Documentation~/training.md`.

### 4.3 Protocol cardinality

**What to take away:** Proto and Unreal nest many envs and many agents. Unity’s training stack registers one or more `ScholaEnvironmentComponent` views in a stable order (indices `0..N-1`), resolves each to `IScholaEnvironment`, and steps one or many agents per env. **Single Agent Environment** always returns a one-entry map keyed `SingleAgent` via `SingleAgentAdapter`; **Multi Agent Environment** returns `map<string, AgentState>` keyed by agent id (blank id → GameObject name). Python `GymEnv` still assumes 1 env, 1 agent. `GymVectorEnv` / SB3 flatten `(env, agent)` slots (shared spaces, finish together); `RayEnv` uses true multi-agent dicts.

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
  gym["GymServiceImpl forwards ordered envs and agent ids"]
  batch["TrainingBatchSession"]
  session["TrainingSession one env"]
  envIface["IScholaEnvironment"]
  state["AgentState has no agent-id field"]
  views["SingleAgentEnvironment or MultiAgentEnvironment"]
  gym --> batch --> session --> envIface --> state
  views -->|AsTrainingEnvironment| envIface
```

`GrpcTrainingServer` resolves each registered view to `IScholaEnvironment` before `TrainingSession` runs. The single-agent path always exposes one id: `SingleAgent`.

| Layer | Environments | Agents per env | How identity is keyed |
| --- | --- | --- | --- |
| Proto `TrainingState` / `TrainingDefinition` | Many (`repeated`) | Many (`map<string, …>`) | env index, then `agent_id` |
| Unreal `IScholaEnvironment` | Connector holds `TArray` of envs | Many (`TMap<FString, …>`) | `agent_id` string |
| Unreal `ISingleAgentScholaEnvironment` | One | One, adapter injects `"SingleAgent"` | injected key |
| Unity `SingleAgentEnvironment` + `SingleAgentAdapter` | One view | One | always `"SingleAgent"` |
| Unity `MultiAgentEnvironment` | One view | Many | `agent_id` string; blank id → GameObject name |
| Unity `TrainingSession` (US4) | One | One or many | Per-agent lists; `ProtoTrainingMapper` maps to proto keys |
| Unity `TrainingBatchSession` (US4) | Many per connection | One or many per env | Ordered registration index, then agent id |
| Python `GymEnv` | One | One | 1:1 wrap |
| Python `GymVectorEnv` / `sb3.VecEnv` | Many slots | Flattened `(env, agent)`; agents in one env finish together | slot index |
| Python `RayEnv` | Many | True multi-agent dicts | `agent_id` |
| Unity `SimpleStepper` (US5) | N/A | Many `IAgent`s, one `IPolicy` | list index, no episode |

No competitive/cooperative configs exist in Unity.

Resets belong to environments, not agent slots. When several SB3 slots share one environment, the sync and async SB3 adapters reset it once, using the first slot's seed, and every slot in it must pass the same reset options or the reset fails before anything resets (see [training guide](../training.md)). `Seed` and `SetOptions` on the built-in `IScholaEnvironment` implementations stay no-ops.

### 4.4 Platform limits (`<<optional>>`)

`GrpcTrainingServer` and the generated bindings are Editor-only assemblies (plugins in `Plugins/Grpc/`). The bundled macOS native library is universal (x86_64 and arm64), so Apple Silicon Editors run it natively. Player/IL2CPP gRPC and the `-ScholaPort=` player smoke are future work.

### 4.5 Historical notes

Current tree is the authority. Context only:

1. **`origin/US4`** — native gRPC spike: generated proto C# plus `GymStartupServer` implementing `StartGymConnector` only. Step/reset unimplemented.
2. **PR #17 / revert PR #18** — early TCP + JSON bridge was reverted, then restored as a `TrainingServer` + `schola.unity.bridge` path, with Unity-hosted gRPC added beside it later. `TrainingSession` first spoke `IMultiAgentEnvironment` and wrapped single-agent environments in a `SingleAgentEnvironmentAdapter` (since removed).
3. **Environment refactor** — `IEnvironment`, `IMultiAgentEnvironment`, `SingleAgentEnvironmentAdapter`, `ScholaMultiAgentEnvironment` and the unused `ITrainingStateSink` were merged into `IScholaEnvironment` and one unified `ScholaEnvironment`, and the finished-agent rule moved into `TrainingSession`.
4. **Inference runner merge** — `StepperRunner` was merged into `PolicyRunner`, which now steps `SimpleStepper` itself every `FramesPerStep` frames.
5. **TCP phase-out** — `TrainingServer`, the Python bridge and `schola unity bridge` were removed so Unity matches Unreal: the engine hosts `GymService` and Python connects directly. `TrainingSession` speaks `IScholaEnvironment`.
6. **View/adapter split (current)** — The unified `ScholaEnvironment` was removed again for Unreal parity: user-facing `SingleAgentEnvironment` / `MultiAgentEnvironment` extend `ScholaEnvironmentComponent`; training resolves `SingleAgentAdapter` or `MultiAgentEnvironment` through `AsTrainingEnvironment()`. Shared agent binding lives in `EnvironmentAgentBinder`.

Sources: `Proto/GymConnector.proto`, `Proto/State.proto`, `Proto/Definitions.proto`, `Proto/StateUpdates.proto`, `Training/README.md`, `Training/Grpc/GrpcTrainingServer.cs`, `Training/Grpc/GymServiceImpl.cs`, `TrainingSession.cs`, `TrainingWire.cs`, `Resources/python/schola/gym/env.py`.

---

## 5. Local inference (US5)

**What to take away:** Load an ONNX model in Unity and drive agents without Python. Same Observe/Act path as training; no reward, terminated/truncated or reset.

### 5.1 Components

```mermaid
classDiagram
  direction TB

  class PolicyRunner {
    +Agents IReadOnlyList~ScholaAgent~
    +Model ModelAsset
    +FramesPerStep int
    +IsRunning bool
    +StartRunning()
  }
  class IStepper {
    <<interface>>
    +Init(agents, policy) bool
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
    +Define() Space
    +DefineActionSpace() Space
    +Observe() Point
    +Act(Point)
  }

  PolicyRunner ..> SentisPolicy : builds from ModelAsset
  PolicyRunner --> IStepper : steps every N frames
  SimpleStepper ..|> IStepper
  SimpleStepper ..> IPolicy : Think
  SimpleStepper ..> IAgent : Observe and Act
  SentisPolicy ..|> IPolicy
```

`PolicyRunner` is the inspector entry: assign agents and a `ModelAsset`, enter Play Mode. It builds `SentisPolicy` and hands it with the agents to `SimpleStepper`, whose `Init` initialises the policy from the first agent's `Define` / `DefineActionSpace`. It then calls `Step` on it every `FramesPerStep` frames from its own `Update`. If a step fails or throws, it logs once and stops.

`SentisPolicy` supports Dict spaces with **Box** observations and **Box, Discrete or MultiDiscrete** actions. It does **not** support MultiBinary. `SimpleStepper` can drive many `IAgent`s with one shared `IPolicy` (inference-only multi-agent by list index, not a training multi-agent environment).

### 5.2 Inference step flow

```mermaid
sequenceDiagram
  participant PolicyRunner as PolicyRunner
  participant Stepper as SimpleStepper
  participant Agent as IAgent
  participant Policy as SentisPolicy

  Note over PolicyRunner,Policy: Start builds SentisPolicy and SimpleStepper
  PolicyRunner ->> Stepper: Init(agents, policy)
  Stepper ->> Policy: Init(first agent's spaces)
  PolicyRunner ->> Stepper: Step every N frames
  loop each living IAgent by list index
    Stepper ->> Agent: Observe
  end
  loop each observation
    Stepper ->> Policy: Think obs to action
  end
  loop each agent
    Stepper ->> Agent: Act
  end
  Stepper -->> PolicyRunner: success or fail
  Note over Stepper,Policy: No reward, episode flags or Reset. Agents by list index.
```

Sources: `Inference/PolicyRunner.cs`, `Inference/SentisPolicy.cs`, `Runtime/Steppers/SimpleStepper.cs`, `Runtime/Policies/IPolicy.cs`.

---

## 6. Training vs inference

Both loops share `IAgent.Observe` / `IAgent.Act`. Only the environment/training path has reward, episode flags, reset, and the gRPC connection.

| Concern | Training (US3 + US4) | Inference (US5) |
| --- | --- | --- |
| Entry | `GrpcTrainingServer` / `TrainingSession` or direct `IScholaEnvironment` | `PolicyRunner` |
| Action source | Python trainer via gRPC `GymService` | `SentisPolicy.Think` |
| Reward / terminated / truncated | Yes, via optional `IReward` / `IEpisodeStatus` | No |
| Reset | `IScholaEnvironment.Reset`; autoreset in `TrainingSession` | No |
| Agent identity | `"SingleAgent"` on single-agent path; multi-agent ids (blank → GameObject name) | List index |
| Multi-agent | Several agents in one `MultiAgentEnvironment` | Inference-only many agents, one policy |
| MultiBinary in training | Supported in `TrainingWire` + `ProtoTrainingMapper` | Not supported in `SentisPolicy` |

---

## 7. Unity vs Unreal

**What to take away:** Unity mirrors Unreal's view/adapter split at the component level while training speaks one type-erased `IScholaEnvironment`. Reward/status stay on optional interfaces; `IAgent` stays minimal; `GymService` is hosted in-process like Unreal's `URPCGymConnector`.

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

  class UnityIScholaEnvironment {
    +Step(map) map~string AgentState~
  }
  class UnitySingleView {
    SingleAgentEnvironment
  }
  class UnitySingleAdapter {
    SingleAgentAdapter key SingleAgent
  }
  class UnityMultiView {
    MultiAgentEnvironment by id
  }
  class TrainingSession {
    finished-agent rule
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
  UnitySingleView --> UnitySingleAdapter
  UnitySingleAdapter ..|> UnityIScholaEnvironment
  UnityMultiView ..|> UnityIScholaEnvironment
  GrpcTrainingServer --> TrainingBatchSession
  TrainingBatchSession "1" *-- "1..*" TrainingSession
  TrainingSession ..> UnityIScholaEnvironment
  GrpcTrainingServer --> LaunchableScript : Run Script On Play
  UnitySingleAdapter ..> UnityIReward : per agent
  UnityMultiView ..> UnityIReward : per agent
  UnitySingleAdapter ..> UnityIEpisodeStatus : per agent
  UnityMultiView ..> UnityIEpisodeStatus : per agent
```

Differences that matter for Unity training:

- Unreal `IAgent` also has `GetStatus`, `SetStatus`. Unity `IAgent` has `Define` / `DefineActionSpace` / `Observe` / `Act` only.
- Unreal environments fill `FAgentState.Reward` / `bTerminated` / `bTruncated` inside `Step`. They have no `IReward` / `IEpisodeStatus`.
- Unity `IScholaEnvironment` matches Unreal's type-erased `IScholaEnvironment`, with maps keyed by agent id and reward and episode flags filled per agent inside `Step`. Unity again exposes separate user-facing single- and multi-agent components (like Unreal's Blueprint-facing split), resolved through `SingleAgentAdapter` or direct `MultiAgentEnvironment` on the training path.
- Unreal keeps the finished-agent rule inside `TScholaEnvironment::Step`. Unity keeps it in `TrainingSession`, so the environment only moves the agents it is given actions for.
- Both engines host `GymService` in-process: Unreal via `URPCGymConnector` / `UCommunicationManager`, Unity via `GrpcTrainingServer` / `GymServiceImpl`. Same RPCs, default port 8000, `-ScholaPort=` override and Python `GrpcProtocol` client. Both engines serve several environments; Unity assigns ids by the ordered Environments list.
- Unreal **Run Script On Play** on `URPCGymConnector` ↔ Unity on `GrpcTrainingServer`: both can launch the trainer on Play and stop it when the session ends.

Sources: `Source/Schola/Public/Agent/AgentInterface.h`, `Source/ScholaTraining/Public/Environment/`, `Source/ScholaProtobuf/Public/GymConnectors/gRPC/gRPCGymConnector.h`.

---

## 8. Type inventory

| Type | Story | Status | Notes |
| --- | --- | --- | --- |
| `ISensor` | US1 | implemented | `ObservationKey`, `InitSensor`, `GetObservationSpace`, `CollectObservations` |
| `PositionSensor` | US1 | implemented | 3-float world `BoxPoint`, key `"position"` |
| `IActuator` | US2 | implemented | `ActionKey`, `InitActuator`, `GetActionSpace`, `ValidateAction`, `TakeAction` |
| `TranslateActuator` | US2 | implemented | 3-float `BoxPoint` delta; `ValidateAction` then `TakeAction` |
| `IAgent` | US1–US2 | implemented | Define / DefineActionSpace / Observe / Act |
| `ScholaAgent` | US1–US2 | implemented | Any `ISensor` / `IActuator` component; `Init()`; `ValidateAction` before `Act`; last-write-wins on duplicate keys |
| `Point` / `BoxPoint` / `DictPoint` / `DiscretePoint` | US1–US2 | implemented | MultiDiscrete is implemented; Text is not supported |
| `MultiDiscretePoint` / `MultiDiscreteSpace` | US1–US5 | implemented | Integer categories; per-axis `High` counts; training, native Teleport and Sentis support |
| `MultiBinaryPoint` | US1–US4 | implemented | `List<bool> Values`; training via `TrainingWire` + `ProtoTrainingMapper`; no Sentis |
| `Space` / `BoxSpace` / `DictSpace` / `DiscreteSpace` | US1–US2 | implemented | No `Contains` / bound enforcement on Runtime types |
| `MultiBinarySpace` | US1–US4 | implemented | `Shape` = Gymnasium `MultiBinary(n)`; node kind `multi_binary` |
| `IScholaEnvironment` | US3 | implemented | Matches Unreal `IScholaEnvironment`; maps keyed by agent id; steps only the agents it is given actions for |
| `ScholaEnvironmentComponent` | US3 | implemented | Abstract view; `AsTrainingEnvironment()` resolves training glue |
| `SingleAgentEnvironment` | US3 | implemented | User-facing single agent; **Schola/Single Agent Environment**; `SetAgent` |
| `SingleAgentAdapter` | US3 | implemented | Wraps single view; always keys `SingleAgent`; used by training servers |
| `MultiAgentEnvironment` | US3 | implemented | User-facing multi-agent; dictionary API; blank id → GameObject name; auto-collect children when list empty |
| `EnvironmentAgentBinder` | US3 | implemented | Shared reward/status lookup and validation for both paths |
| `IReward` | US3 | placeholder | No Runtime class; test fakes; sample `TrainingDemoTask` |
| `IEpisodeStatus` | US3 | placeholder | Independent terminated / truncated; sample `TrainingDemoTask` |
| `AgentState` / `InitialAgentState` | US3 | implemented | Hand-written proto mirrors; no agent-id field |
| `InteractionDefinition` | US3 | implemented | ObservationSpace + ActionSpace |
| `TrainingScriptSettings` | US4 | implemented | Script type, Python env, builtin/custom args; builds `LaunchableScript` |
| `BuiltinTrainingSettings` | US4 | implemented | Timesteps, seed, checkpoint, ONNX export for builtin `schola … unity train` |
| `CustomTrainingSettings` | US4 | implemented | Launch path plus `--Name Value` args and `--Flag` flags |
| `ScriptArgument` | US4 | implemented | Name/value pair for custom scripts |
| `LaunchableScript` | US4 | implemented | Hidden child process; Console output; kill process tree |
| `ScriptArgBuilder` | US4 | implemented | Fluent `--name value` / flags; quotes paths with spaces |
| `ScriptType` / `PythonEnvironmentType` / `PythonScriptType` | US4 | implemented | Enums mirroring Unreal script settings (no Built-in Python) |
| `GrpcTrainingServerEditor` | US4 | implemented | Custom inspector; greys script settings until Run Script On Play |
| `TrainingScriptSettingsDrawer` | US4 | implemented | Editor helper that draws the Script Settings fields for the chosen options |
| `TrainingBatchSession` | US4 | implemented | Ordered sessions; independent autoreset; batch validation before stepping; full reset after failure |
| `TrainingSession` | US4 | implemented | Speaks `IScholaEnvironment`; keeps finished agents' terminal states; autoreset when every agent is done |
| `TrainingWire` | US4 | implemented | Per-agent request/response types; encode/decode/validate including `multi_binary` |
| `GymServiceImpl` / `ProtoTrainingMapper` | US4 | implemented | `GymService` RPCs mapped onto `TrainingBatchSession`; forwards ordered environment ids and Unity agent ids |
| `IPolicy` / `SentisPolicy` | US5 | implemented | Local ONNX; Box obs; Box/Discrete/MultiDiscrete actions; no MultiBinary |
| `PolicyRunner` | US5 | implemented | Inspector entry: agents + `ModelAsset` → Sentis + stepper; steps every `FramesPerStep` frames and stops on a failed step |
| `IStepper` / `SimpleStepper` | US5 | implemented | Observe-think-act; no reward or reset |
| `GrpcTrainingServer` / Unity-hosted `GymService` | US4 | implemented (Editor) | The training transport; loopback :8000, `-ScholaPort=`, up to **Max Requests Per Frame** requests per `Update` (default 1); optional Run Script On Play; player support still future |
| `IScholaEnvironment` (Unreal) | Unreal | Unreal | Comparison type. Unity equivalent is `IScholaEnvironment` |
