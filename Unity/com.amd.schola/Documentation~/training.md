# Train Unity agents through Schola (US4)

US4 connects Unity observations, actions, rewards and episode lifecycle to the
existing Schola Python environment adapters. Users configure their environment
and reward logic; the package supplies the communication layer.

## Quick start

Use Unity **6000.3.24f1** and Python **3.10–3.12**. Install `com.amd.schola`
through Package Manager, then install the Python tools from this repository root:

```powershell
python -m pip install -e "./Resources/python[sb3]"
```

Import **Training Demo** in Package Manager. Select **Tools > Schola > Create
Training Demo Scene**, save the scene, and enter Play Mode. Enable **Run In
Background** in Player settings so the Editor continues processing requests when
another window has focus. In the installed Python environment, run:

```powershell
schola unity train --timesteps 10000 --checkpoint ckpt/unity_ppo --export-onnx
```

This starts the packaged adapter automatically, trains PPO using Schola's existing
`VecEnv` and `VecMergeDictActionWrapper`, and saves `ckpt/unity_ppo.zip`. The
trainer rounds the requested number of timesteps up to complete 128-step rollouts.
Ctrl+C interrupts training; a checkpoint is saved on normal completion. There is
no Unity-native gRPC library to install. A checkpoint is an SB3 model, not a Unity
inference asset; model export and loading belong to US5.

## Run training on Play

Like Unreal's **Run Script On Play** on the gRPC Gym Connector, the **Training
Server** can launch the trainer itself, so no terminal is needed.

1. Select the object with the **Training Server** and tick **Run Script On Play**.
2. Under **Python Env Settings**, choose the Python that has Schola installed:
   **System PATH Python Env**, **Conda Env** (enter the env name), or **Custom
   Python Path** (for example `C:/path/to/repo/.venv/Scripts/python.exe`).
3. Leave **Python Script** on **Builtin Schola Unity Training Script** and set
   **Timesteps**, **Seed**, **Checkpoint Path** and **Export Final Model To Onnx**.
   Set **Onnx Path** to, for example, `Assets/Models/cube.onnx` to save the model
   inside the project. Relative paths start from the Unity project folder.
4. Enter Play Mode. The Console shows the launch command and the training output,
   prefixed with `[Schola script]`. Stopping Play Mode kills the script.

Choose **Custom Training Script** to run your own Python file, or set **Script Type**
to **Other** to launch any executable. Their **Args** are passed as `--Name Value`
and **Flags** as `--Flag`. Every script also receives `--unity-port` and
`--timeout`. Pass `-ScholaDisableScript` on the command line to skip the launch
without changing the setting.

## Connect an existing scene

1. Configure each `ScholaAgent` with sensors and actuators (US1/US2).
2. Add a `ScholaEnvironment` (US3) and put the agent under its GameObject, or
   assign the agent in its **Agents** list. Provide `IReward` and
   `IEpisodeStatus` on the agent (or under that agent). With a single agent they
   may sit anywhere under the environment, including its own GameObject. Without
   them rewards remain zero and that agent never finishes, and Unity logs a
   warning at startup. One component may implement both, and it is reset once
   per episode.
3. Add **Schola > Training Server** to the environment GameObject, or assign its
   **Environment** field explicitly. Default Port is **8001**.
4. For PPO with `TranslateActuator`, set **Max Displacement** above zero, e.g.
   **0.1**. This publishes and enforces per-axis finite bounds. Zero retains the
   existing unbounded action behavior, which the PPO convenience command rejects.
5. Disable any deterministic sample controller or inference stepper that also
   controls these agents. Enable Run In Background and enter Play Mode.
6. Run `schola unity train --unity-port 8001`, optionally setting `--seed`,
   `--timesteps`, `--checkpoint`, `--timeout` (seconds per Unity exchange),
   `--export-onnx` and `--onnx-path`.

Scene changes happen only on Unity's main thread. Each network step calls the
environment's synchronous `Step` exactly once, applying live agents' actions
and immediately collecting reward, status and observations. **It does not advance
Unity physics by a fixed interval.** Use this release with synchronous,
Transform-based environments. Rigidbody simulation requires a separate stepper
that advances physics before reward and observation collection.

## Use the existing Python training tools

To manage the trainer separately, keep Unity in Play Mode and run:

```powershell
schola unity bridge --unity-port 8001 --port 8000
```

The adapter exposes the existing `GymService` protobuf contract at
`127.0.0.1:8000`, using gRPC local credentials. Connect existing Schola wrappers
with an `ExternalSimulator` (Unity is already running):

```python
from schola.core.protocols.protobuf.grpc_protocol import GrpcProtocol
from schola.core.simulators.external_simulator import ExternalSimulator
from schola.sb3.env import VecEnv
from schola.sb3.utils import VecMergeDictActionWrapper

env = VecMergeDictActionWrapper(VecEnv(
    ExternalSimulator(), GrpcProtocol("127.0.0.1", port=8000)
))
try:
    observations = env.reset()
    # Pass env to SB3 PPO, or call env.step with batches of compatible actions.
finally:
    env.close()
```

The adapter uses the shared `.proto` messages without modifying generated Python
bindings. Internally it converts messages to versioned, length-prefixed UTF-8
JSON consumed by Unity's `JsonUtility`. Flat trees preserve dictionary keys,
shapes, optional bounds, FLOAT32 Box values and MultiBinary bools without
recursive serialization. This adapter is part of Schola; environment authors do
not implement it.

## Scope and lifecycle

- One environment, ID **0**, per endpoint. The environment may declare one or
  many agents. A lone agent with no id is presented under the id
  **SingleAgent**. With several agents, an agent with no id uses its
  GameObject name.
  Run independent Unity instances/ports for independent endpoints. In-process
  vector environments are outside this implementation.
- Supported values/spaces: **Dict**, **Box** with FLOAT32, **Discrete**, and
  **MultiBinary** (boolean vector; wire kind `multi_binary` with `shape` /
  `boolValues`). Unsupported types, mismatched action keys/shapes/lengths,
  NaN/infinity, and actions outside declared bounds fail explicitly before the
  environment is stepped.
- Startup initializes sensors/actuators and snapshots reset poses once. A reset
  is required before the first step and after an operation fails. Disconnecting
  and reconnecting, or restarting the Training Server, preserves the original
  snapshot while requiring a fresh reset.
- The environment is complete only when **every** agent has reported terminated
  or truncated. Until then a finished agent may be omitted from the action map.
  `TrainingSession` then leaves it unstepped and reports its terminal state
  again. If an action is sent for that agent, it is stepped again. Matches
  Unreal's gym connector.
- **SAME_STEP** (SB3 default): when every agent is done, return final states and
  separate reset observations for every agent in the same response.
  **NEXT_STEP**: the next step ignores its actions and returns the reset state
  for every agent with zero reward and cleared flags. **DISABLED**: reject
  further steps after episode end until explicit reset.
- Reset seeds/options are forwarded to `Seed`/`SetOptions` (options only when
  the request has some). The current
  `ScholaEnvironment` implements those as no-ops; randomized seeded resets require environment support. The Python seed
  still configures PPO.
  SB3 exposes one slot per agent, but resets belong to environments. The sync
  and async SB3 adapters use each environment's first agent-slot seed for that
  shared reset. Per-slot options must match in Python values and types within an
  environment; conflicting options fail before any environment resets. With
  two agents per environment, `env.seed(7)` supplies environment seeds `7`, `9`,
  and so on. Pending seeds/options are consumed after a successful reset.
  Both adapters validate option-list lengths and element types in `set_options`
  before replacing any pending settings. `None` means no options, including in
  a list entry. Values retain their Python types until the protocol serializes
  them; integer `1` and string `"1"` are different shared reset options.
- Both listeners bind to loopback. One trainer owns an endpoint at a time. Pause,
  disconnection, an oversized frame or an exchange timeout produces an error;
  reconnect/start/reset to resume. Stopping Play Mode closes the listener and
  releases queued work. No background thread reads or mutates Unity scene state.
- The maximum frame size is 4 MiB. Match the component's Request Timeout Seconds
  to the Python `--timeout` if changing it. Optimizer time between requests has
  no idle timeout. Wire format version **2** keys every definition, action and
  state by agent id; keep the Python package and Unity package on the same
  release.

## Multi-agent training

1. Add a `ScholaEnvironment` and put each `ScholaAgent` under its GameObject,
   or list them in its **Agents** field with a stable string id each. An agent
   with no id uses its GameObject name, and the one that was called
   **SingleAgent** is renamed when a second agent is added, so set explicit ids.
   Put `IReward` and `IEpisodeStatus` on
   each agent (or under that agent, but not under a nested agent). Hooks on the
   environment's own GameObject are ignored once there are several agents. An
   agent with no episode status never finishes, so the environment never ends.
2. Add **Schola > Training Server** to the same GameObject, or assign its
   **Environment** field.
3. For `schola unity train` (SB3), every agent must share the same observation
   and action spaces, and every agent must finish an episode on the same step.
   The command trains one shared policy; each agent is one vectorized slot, so
   one 128-step rollout collects 128 steps per agent. Use
   **Tools > Schola > Create Multi-Agent Training Demo Scene** for a ready
   example.
4. When agents differ or finish at different times, run `schola unity bridge`
   and train with RLlib's `RayEnv`, which keeps true multi-agent dicts and stops
   sending actions for finished agents.

## Verification

Run Unity EditMode tests, including assembly `AMD.Schola.Tests.Training`, in Test
Runner. Python adapter tests are in `Test/unity/test_bridge.py`; the optional live
tests exercise the real Unity transport, Schola's existing gRPC client, episode
boundaries, PPO updates and checkpoint reload.

For a batch integration host, create a dedicated Unity project that installs this
package and lists `com.amd.schola` in the manifest's `testables`. Then run the
installed Editor with `-batchmode -nographics -projectPath <project>` and
`-executeMethod AMD.Schola.Tests.Training.TrainingIntegrationHost.Run`. Set
`SCHOLA_TEST_UNITY_PORT` to an unused port in both the Editor process and test
terminal. Set `SCHOLA_TEST_UNITY_AGENTS=2` on the Editor process for the
two-agent live tests (omit it for the single-agent suite). Once the Editor log
contains `SCHOLA_US4_READY:<port>`, run:

```powershell
python -m pytest Test/unity --confcutdir=Test/unity -n 0
```

The integration host uses real agent, sensor, actuator, environment and training
server components. It pumps requests through Editor updates rather than Play
Mode and stays alive until its dedicated process is terminated. Without the
port environment variable the live tests skip. This verifies the connection and a
short optimizer run; it does not measure task convergence or player/IL2CPP support.

Run EditMode tests in Unity Test Runner and `Test/unity` under pytest before
merging training changes. Live Editor numbers vary by host; treat CI
`unity-tests` and `python` jobs as the source of truth.
