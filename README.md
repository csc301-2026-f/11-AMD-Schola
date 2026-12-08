<p align="center">
  <img src="./Docs/Sphinx/_static/AMD_Schola_Lockup_RGB_Blk.png" alt="Schola Lockup" width="50%"/>
</p>

<div align="center">

[![GitHub License](https://img.shields.io/github/license/GPUOpen-LibrariesAndSDKs/Schola)](https://opensource.org/license/MIT)
[![Discord](https://img.shields.io/badge/Discord-Join_Us-5865F2?style=flat&logo=discord&logoColor=white)](https://discord.gg/amd-dev)
[![Codestyle](https://img.shields.io/badge/code%20style-black-000000.svg)](https://github.com/psf/black)
[![Python Version from PEP 621 TOML](https://img.shields.io/python/required-version-toml?tomlFilePath=https%3A%2F%2Fraw.githubusercontent.com%2FGPUOpen-LibrariesAndSDKs%2FSchola%2Frefs%2Fheads%2FAlex%2FBeautify-Readme%2FResources%2Fpython%2Fpyproject.toml)](https://www.python.org/downloads/)
[![Unreal Engine](https://img.shields.io/badge/Unreal%20Engine%20-%205.5%20%7C%205.6%20%7C%205.7%20-%20white?style=flat&logo=unrealengine&color=F26522)](https://www.unrealengine.com/download)
[![Unity](https://img.shields.io/badge/Unity-6000.3-black?style=flat&logo=unity)](https://unity.com/download)

</div>

---

Jump to [Demo video](#demo-video) · [About](#about-this-project) · [Project status](#project-status) · [Install](#install) · [Using the package](#using-the-package) · [How it works](#how-it-works) · [Deployment](#deployment) · [Quality and error handling](#quality-and-error-handling) · [Developer guide](#developer-guide) · [Handing over](#handing-over) · [License](#license) · [Unreal Engine plugin](#unreal-engine-plugin)

## Demo video

**[Watch the Schola for Unity demo](VIDEO_LINK_GOES_HERE)**

Permission: Teaching team only

## About this project

**Schola for Unity** brings AMD's open-source reinforcement learning toolkit, **Schola**, to the Unity game engine. It was built by CSC301 Team 11 ("Oscorp") at the University of Toronto for our partner **AMD** (GPUOpen team, contacts Alexander Cann and TianYue Liu).

**What is reinforcement learning (RL)?** An agent, such as a game character, learns by trial and error. It gets rewards for useful actions and gradually learns what to do. The result of training is a *model*, which is a file that looks at a situation and chooses an action.

**The problem.** Schola already connected Unreal Engine games to popular Python RL tools such as Gymnasium, Stable-Baselines3 and RLlib. Unity had no equivalent, so Unity developers who wanted those tools had to build the connection themselves, and AMD could not offer Schola to the large group of studios and researchers who work in Unity.

**Our solution.** A Unity package that lets a developer describe what an agent **sees** (sensors) and **does** (actuators), **train** it with Schola's existing Python tools, and then **run the trained model inside the game** with no Python. Unity talks to Python exactly as Unreal does, so the same training scripts work for both engines.

**Who it is for.**
- **Unity game developers** who want characters that learn behaviour instead of having it hand-coded. They work entirely in the Unity Editor.
- **RL researchers** who already use Schola's Python tools and want Unity scenes as training environments.
- **AMD**, who maintain Schola and plan to offer it across several game engines.

**What already existed and what we built.** AMD's Schola already had the Unreal Engine plugin in `Source/`, the shared protocol files in `Proto/`, and the Python package in `Resources/python/` with its Gymnasium, Stable-Baselines3 and RLlib wrappers. Our team built everything for Unity, which is the package in [`Unity/com.amd.schola`](Unity/com.amd.schola), the `schola unity train` command in `Resources/python/schola/scripts/unity.py`, small additions to the Python package so that Stable-Baselines3 handles resets shared by several Unity agents and RLlib can train on camera images, the Unity and Python tests in `Unity/com.amd.schola/Tests/` and `Test/unity/`, and the CI and release workflows in [`.github/workflows/`](.github/workflows/). We did not change the Unreal plugin.

## Project status

The full workflow works today. A developer can build agents in Unity, train them through Schola's Python tools, export the result as an ONNX model, and run that model in Unity with Python closed.

**What works**
- **Agents** with built-in sensors (`PositionSensor`, `RaycastSensor` and `CameraSensor`) and actuators (`TranslateActuator`, `MovementActuator`, `RotationActuator` and `TeleportActuator`). Developers can also write their own sensors and actuators by implementing `ISensor` or `IActuator`.
- **Data types** matching Schola's protocol, which are Box, Discrete, MultiDiscrete, MultiBinary and Dict.
- **Episodes** with one agent (`SingleAgentEnvironment`) or many (`MultiAgentEnvironment`), and several environments on one training connection. Agents that finish early behave as they do in Unreal, and all three of Schola's automatic reset modes work.
- **Training** from Unity's gRPC Training Server, either by pressing Play (**Run Script On Play**) or with `schola unity train` in a terminal. Stable-Baselines3 PPO and RLlib are supported, including camera images, and training can move objects directly or simulate Rigidbody physics (**Dedicated Physics**).
- **Running trained models** with `PolicyRunner` and `SentisPolicy`, including Rigidbody agents driven on Unity's physics tick.
- **Editor support** on Windows x64, Linux x64 and macOS (Intel and Apple Silicon).
- **A setup guide and the Training Demo sample**, with four ready-made scenes, two trained models and menu items that rebuild each scene.
- **CI** on every pull request with Unity, graphics, Python, formatting and code-generation checks, plus a release workflow.

**What is not done yet**
- Training inside a **built game** (a player or IL2CPP build). The training server runs in the Unity Editor only, so the CI jobs that build and run a player stay switched off until it does.
- **Batched inference.** `SentisPolicy` runs one agent per call, and it does not accept MultiBinary actions.
- **Untested setups**, which are HDRP for the camera sensor, GPU inference backends, 2D physics, and URP or HDRP materials for the sample scenes, which are tested with the Built-In render pipeline.
- **Image models** with memory (recurrent policies) or algorithms other than PPO.
- **Interface renames** AMD suggested in November, which are drafted in an open pull request ([#38](https://github.com/csc301-2026-f/11-AMD-Schola/pull/38)).
- **A published release.** The release workflow is ready, but no `unity-v` tag has been pushed yet.

## Install

There is no website or hosted version, because Schola for Unity is a package that you add to a project in the Unity Editor (see [Deployment](#deployment)). These steps take about ten minutes and are the same for every workflow below.

**You need** [Unity Hub](https://unity.com/download) with **Unity 6000.3** (CI uses 6000.3.24f1), [Git](https://git-scm.com/downloads) or the *Code → Download ZIP* button on GitHub, and an internet connection the first time so that Unity can download its dependencies. Training also needs Python **3.10 to 3.12**. No accounts or API keys are needed.

1. **Get the code.** Run `git clone https://github.com/csc301-2026-f/11-AMD-Schola.git`, or download and unzip the ZIP.
2. **Create a project.** In Unity Hub choose **New project**, pick the editor 6000.3 and the **3D (Built-In Render Pipeline)** template, and give the project any name.
3. **Add the package.** In Unity open **Window → Package Management → Package Manager**, click **+ → Install package from disk…**, and select `Unity/com.amd.schola/package.json` from the downloaded folder. When the import finishes, **AMD Schola** appears under **In Project**.
4. **Import the sample.** In the Package Manager, select **AMD Schola**, open **Samples**, and import **Training Demo**. Its files appear under `Assets/Samples/AMD Schola/0.1.0/Training Demo/`.
5. **Install the Python tools.** This is only needed for training. From the root of the downloaded folder, run the commands below.

```bash
python -m pip install -e "./Resources/python[sb3]"
python -c "import sys; print(sys.executable)"
```

The second command prints the full path of the Python you just installed into, such as `/Users/you/.venv/bin/python` or `C:\Python312\python.exe`. Copy it, because training from the Editor needs it. Use `[rllib]` instead of `[sb3]` for RLlib, or `[all]` for both.

Keep the downloaded folder where it is, because Unity reads a package installed from disk from that location. To install without cloning, use the Git URL in [Deployment](#deployment). The [setup guide](Unity/com.amd.schola/Documentation~/setup.md) has virtual-environment commands for each operating system and a troubleshooting table.

## Using the package

There are four workflows, from the quickest to the most involved. In the steps below, `Scenes/` means the `Scenes` folder of the imported Training Demo sample.

![The Danger Zone training scene in Play Mode. The blue agent, orange target and red danger zone are in the Game view, the panel above them counts episodes, successes and failures, and the Inspector shows the Training Server with Run Script On Play ticked.](deliverables/D4/images/danger-zone-training.png)

### 1. Try a trained agent (no Python)

This takes about a minute and is the quickest way to check that the install works. Nothing has to be trained, because the sample already contains trained models.

1. Open `Scenes/ScholaInferenceDemo.unity` and press **Play**. The bundled `reach_target.onnx` model moves the blue cube to the orange ball by itself, and the overlay changes to `Target reached` when it arrives. While it is still moving, you can drag the ball somewhere else and watch the cube follow.
2. For a harder task, open `Scenes/ScholaDangerZoneInference.unity` and press **Play**. The agent heads for a target while steering around a red circle, a new layout starts after every attempt, and a panel counts successes and failures.

| Scene in `Scenes/` | What it shows |
| --- | --- |
| `ScholaInferenceDemo.unity` | The bundled `reach_target.onnx` model moves a blue cube to an orange ball with no Python running, and an overlay announces when it arrives. |
| `ScholaTrainingDemo.unity` | The same task, ready to be trained as described in [workflow 2](#2-train-and-run-your-own-agent). |
| `ScholaDangerZoneTraining.unity` | A harder task, where the agent must reach a target while avoiding a red circle. Start and target positions change every episode, and an on-screen panel counts successes and failures. |
| `ScholaDangerZoneInference.unity` | The bundled `danger_zone.onnx` model playing the Danger Zone task. On 100 random layouts drawn with a different seed from training, it reached the target 80 times. |

The [Danger Zone guide](Unity/com.amd.schola/Documentation~/danger-zone.md) explains that task's rewards, randomized resets and scene wiring.

### 2. Train and run your own agent

This is the main workflow. You train a cube to reach a ball, save what it learned straight into your project, and then run it with Python closed. It takes about 15 minutes plus a short training run, and it needs step 5 of [Install](#install).

**Step 1. Prepare the scene.**
1. Open `Scenes/ScholaTrainingDemo.unity`. It holds a cube called `Agent`, a ball called `Target`, a camera, a light, and the training components. You can rebuild it at any time with **Tools → Schola → Create Training Demo Scene**.
2. In **Edit → Project Settings → Player**, turn on **Run In Background** so that training keeps going when Unity is not the focused window. Unity warns in the Console if this is off.

**Step 2. Train from the gRPC Training Server.** Everything is set in the Inspector, so no terminal is needed. The screenshot above shows the same component on the Danger Zone scene.
1. Select the `Schola Training Environment` object and find its **gRPC Training Server** component in the Inspector. Tick **Run Script On Play**.
2. Under **Python Env Settings**, set **Env Type** to **Custom Python Path**, and paste the path you copied in step 5 of [Install](#install) into **Custom Python Path**.
3. Leave **Python Script Type** on **Builtin Schola Unity Training Script** and **Timesteps** on 10000. Keep **Export Final Model To Onnx** ticked, and set **Onnx Path** to `Assets/Models/cube.onnx` so that the model is saved inside your project.
4. Press **Play**. Unity starts the Python trainer by itself, the cube starts moving while it learns, and the Console shows the training output with a `[Schola script]` prefix. When training finishes, the Console shows `Saved Unity policy to ckpt/unity_ppo` and `Exported ONNX policy to Assets/Models/cube.onnx`. Both paths are relative to the Unity project folder, so the checkpoint lands in a `ckpt` folder next to `Assets`. Stopping Play Mode early also stops the trainer.

If you prefer a terminal, leave **Run Script On Play** off, press **Play**, and run `schola unity train --port 8000 --timesteps 10000 --checkpoint ckpt/unity_ppo --export-onnx`.

**Step 3. Run what it learned, with Python closed.**
1. Stop Play Mode. `Assets/Models/cube.onnx` appears in the **Project** window, and if it does not, choose **Assets → Refresh**.
2. Open `Scenes/ScholaInferenceDemo.unity`, select `Schola Training Environment`, and drag `cube.onnx` into the **Model** field of its **Policy Runner**. In your own scene you would instead click **Add Component**, add a **Policy Runner**, put the agent's `ScholaAgent` in its **Agents** list, and assign the model.
3. Press **Play**. Your model now controls the cube with no Python running. If the model does not fit the agent, for example because its input or output names or sizes differ, the Console explains why instead of failing silently.

### 3. Train several agents at once

1. Choose **Tools → Schola → Create Multi-Agent Training Demo Scene** and save the scene. It builds two cubes, each with its own ball, under one `MultiAgentEnvironment`.
2. Turn on **Run In Background**, set up the scene's **gRPC Training Server** exactly as in step 2 of workflow 2, and press **Play**.

Both cubes share one policy while they train. This works because they see and act in the same way and their episodes end on the same step. When agents differ, or finish at different times, train them with RLlib as described in the [training guide](Unity/com.amd.schola/Documentation~/training.md#multi-agent-training). To train several copies of a scene at once, list each environment in the server's **Environments** field, as explained in [multiple environments on one connection](Unity/com.amd.schola/Documentation~/training.md#multiple-environments-on-one-connection).

By default the server handles one request per frame, which keeps the scene easy to watch. Raise **Max Requests Per Frame** for faster training when agents move without physics.

### 4. Use physics, raycasts and cameras

The sample scenes move objects directly. For games that need collisions and forces, the package also has physics-based actuators and richer sensors, all added through **Add Component → Schola**.

1. Give the agent a `Rigidbody` and add a **Movement Actuator** or **Rotation Actuator**, or a **Teleport Actuator** for grid-style moves. Add a **Raycast Sensor** to let it detect walls and tagged objects, or a **Camera Sensor** to let it see through a camera.
2. Drag each component into the matching **Sensors** or **Actuators** list on the agent's **Schola Agent**. Its **Auto-Populate** buttons can do this for you.
3. On the **gRPC Training Server**, tick **Dedicated Physics** so that every training step advances Unity's physics by a fixed amount, then train as in workflow 2.
4. To run the trained model, leave the **Policy Runner**'s **Environment** empty, assign its **Agents**, and tick **Physics Stepping**.

The [sensors and actuators guide](Unity/com.amd.schola/Documentation~/sensors-and-actuators.md) explains every setting, how camera images are trained, and how to write your own sensor or actuator.

### Configuration

There are no API keys or accounts to set up. The settings below are the main ones, none of them is a secret, and the defaults work if you change nothing.

| Setting | Default | Where to change it |
| --- | --- | --- |
| gRPC `GymService` port | `8000`, this machine only, same as Unreal | **Port** on the **gRPC Training Server**, or `-ScholaPort=` on the Unity command line, and `--port` on the command |
| Request timeout | 30 seconds | **Request Timeout Seconds** on the gRPC Training Server, and `--timeout` on the command |
| Requests handled per frame | 1 | **Max Requests Per Frame** on the gRPC Training Server |
| Physics during training | Off | **Dedicated Physics**, **Physics Delta Time** (0.02 seconds) and **Physics Substeps** (1) on the gRPC Training Server |
| Launch the trainer on Play | Off | **Run Script On Play** and **Python Env Settings** on the gRPC Training Server |
| Training length and seed | 10000 timesteps and seed 0 | **Timesteps** and **Seed** on the gRPC Training Server, or `--timesteps` and `--seed` on the command |
| Model files | `ckpt/unity_ppo.zip` and `ckpt/unity_ppo.onnx` | **Checkpoint Path** and **Onnx Path** on the gRPC Training Server, or `--checkpoint` and `--onnx-path` on the command |
| CI secrets (maintainers only) | `UNITY_LICENSE`, `UNITY_EMAIL` and `UNITY_PASSWORD` | GitHub repository secrets, and their values are never committed |

### When something goes wrong

Most problems show a clear message in the Unity Console. The common ones are listed below, and the [setup guide](Unity/com.amd.schola/Documentation~/setup.md#troubleshooting) has the full table.

| What you see | What to do |
| --- | --- |
| Python cannot connect, or the connection times out | Enter Play Mode first, turn on **Run In Background**, and make sure `--port` matches the server's **Port**. |
| "Port in use" | Stop the other trainer or scene, or choose another **Port** and pass the same number to `--port`. |
| Training will not start from Play | Check **Custom Python Path** points to the Python where Schola is installed. The Console shows the exact command Unity ran. |
| The model is rejected by the Policy Runner | The model's input or output names or sizes do not match the agent. The Console names the mismatch, so retrain with the same sensors and actuators. |
| The agent moves twice as fast or jitters | Two things are controlling it. Keep only the Training Server or only the Policy Runner active. |
| Pink materials | Your project uses URP or HDRP. Assign materials for that pipeline, or use a Built-In project. |

## How it works

The package has four layers. Training and inference both build on the agent and episode code but never on each other, so a game that only runs a trained model does not need the training code. The diagram follows a training run from left to right and then the trained model back into the game.

```mermaid
flowchart LR
    subgraph Unity["Unity (C#)"]
        Sensors["Sensors"] --> Agent["ScholaAgent"]
        Agent --> Actuators["Actuators"]
        Agent --> Env["SingleAgentEnvironment or<br/>MultiAgentEnvironment"]
        Hooks["Reward and episode-status<br/>components"] --> Env
        Env --> Session["TrainingSession per environment"]
        Session --> Batch["TrainingBatchSession"]
        Batch --> GrpcServer["GrpcTrainingServer<br/>GymService :8000"]
        Model[("ONNX model")] --> Runner["PolicyRunner + SentisPolicy"]
        Runner --> Agent
    end
    subgraph Python["Python (Schola)"]
        Client["GrpcProtocol client"] --> Trainer["Stable-Baselines3 PPO or RLlib"]
        Trainer --> Export["ONNX export"]
    end
    GrpcServer <-->|"gRPC GymService, this machine only"| Client
    Export -.-> Model
```

- **Agent layer** in `Runtime/`. `ScholaAgent` combines the readings of its sensors into one named group of observations and passes each part of an action to the matching actuator. Spaces describe the shape of the data (Box, Discrete, MultiDiscrete, MultiBinary and Dict) and points hold actual values, which mirrors Schola's protocol files in `Proto/`.
- **Episode layer** in `Runtime/Environment/`. On reset an environment puts every object back where it started. On each step it applies the actions, asks each agent's reward and episode-status components for results, and then reads fresh observations.
- **Training layer** in `Training/`. As in Unreal, Unity hosts Schola's gRPC `GymService` itself. `GrpcTrainingServer` receives each request on a gRPC thread and hands it to `TrainingBatchSession` and one `TrainingSession` per registered environment on Unity's main thread. With **Dedicated Physics** on, the batch also takes over Unity's physics clock and advances it once per step. Python trainers connect with Schola's existing `GrpcProtocol`, the same client they use for Unreal.
- **Inference layer** in `Inference/` and `Runtime/Steppers/`. `PolicyRunner` sets up a `SimpleStepper` that observes, asks `SentisPolicy` to run the ONNX model with Unity's Inference Engine, and acts, once every **Frames Per Step** frames, or on the physics tick when **Physics Stepping** is on.

The interfaces (`IAgent`, `ISensor`, `IActuator`, `IScholaEnvironment`, `IPolicy` and `IStepper`) follow Unreal Schola's, so someone who knows the Unreal plugin will recognise each piece. Authors pick `SingleAgentEnvironment`, whose one agent is always called `SingleAgent` as in Unreal, or `MultiAgentEnvironment`, where each agent has its own id and a blank id uses the GameObject name. Only `TrainingSession` decides what happens to an agent that finishes before the others, which keeps that rule in one place. Detailed class and sequence diagrams are in the [architecture overview](Unity/com.amd.schola/Documentation~/architecture/architecture-overview-uml.md).

**Tech stack.** The package is C# for Unity 6000.3 and uses Unity Inference Engine 2.6.1 for ONNX models, Grpc.Core 2.46.6 for the training server, and the Unity Test Framework for tests. The Python side runs on Python 3.10 to 3.12 with Schola's gRPC, protobuf, Gymnasium, Stable-Baselines3 and RLlib support. CI runs on GitHub Actions, with GameCI for the Unity tests.

## Deployment

**There is no website or server.** Schola for Unity is a package that developers add to their own Unity project, so deploying it means making a version available for Unity's Package Manager to install. There are three ways to get it.

| Channel | Who it is for | How to install | When it changes |
| --- | --- | --- | --- |
| Local checkout | Contributors and evaluators | **Install package from disk** and select `Unity/com.amd.schola/package.json` | Whenever you pull |
| Latest `main` | Anyone who wants the newest merged work | **Install package from git URL** with `https://github.com/csc301-2026-f/11-AMD-Schola.git?path=/Unity/com.amd.schola`, adding `#<commit-sha>` at the end to pin one exact commit | On every merge to `main` |
| Versioned release | Users who want a fixed, tested version | The same Git URL ending in `#unity-v<version>`, or the `.tgz` file attached to the GitHub Release | When a maintainer pushes a `unity-v<version>` tag |

The Git URL route downloads the whole repository the first time, which is about 170 MB because it includes the Unreal plugin. Pushing a `unity-v<version>` tag runs [`release.yml`](.github/workflows/release.yml), which checks that the tag matches the version in `package.json`, runs the Unity tests, and only then publishes a GitHub Release with the package file. The steps are in [Releasing a version](#releasing-a-version).

The bundled models and the ready-made scenes in the Training Demo sample act as seed data, so nothing has to be created by hand to try the package.

## Quality and error handling

Schola for Unity is a developer package rather than a web app, so we focused on input validation, clear errors, safe communication and reliability.

| Area | What we did | Where to see it in the code |
| --- | --- | --- |
| **Input validation** | Every action from Python is checked against the declared action space before anything in the scene moves. Keys, shapes, limits and discrete choices must match, and NaN or infinite numbers are rejected. Actions for unknown agents, or a missing action for an agent that is still running, are rejected before any agent moves, and a batch of environments is checked as a whole before any of them steps. | `Training/TrainingWire.cs`, `Training/TrainingBatchSession.cs`, `Runtime/Actuators/`, `Inference/SentisPolicy.cs` |
| **Meaningful errors** | Unity reports a failed request as a short message in a gRPC status such as "invalid argument", "failed precondition" or "deadline exceeded", and logs mistakes in user code to the Console. A model that does not fit an agent, a blank or duplicate sensor key, or a missing reward component produces a message that names the problem. After a failed step the environment must be reset, so training never continues from a half-applied step. | `Training/Grpc/GymServiceImpl.cs`, `Runtime/Agent/ScholaAgent.cs`, `Inference/PolicyRunner.cs` |
| **Secure communication** | The gRPC server listens on `127.0.0.1` only, as Unreal's does, one trainer connects at a time, and every exchange has a timeout. Nothing is sent over the internet. | `Training/Grpc/GrpcTrainingServer.cs` |
| **Secrets** | The repository contains no keys or passwords, and CI reads the Unity license from GitHub secrets rather than from workflow files. | [Configuration](#configuration), `.github/workflows/` |
| **Reliability** | Scene changes run only on Unity's main thread. A request Unity has not started by its deadline is cancelled, so a late reply is never applied. Stopping Play Mode releases all queued work, gives back the physics clock, and stops a trainer started by **Run Script On Play** together with any processes it started. | `Training/Grpc/GrpcTrainingServer.cs`, `Training/LaunchableScript.cs` |
| **Testing** | About 350 Unity tests and about 30 Python tests run in CI on every pull request, and every CI job has a time limit. | [Run the tests](#run-the-tests) |
| **Accessibility** | There is no end-user UI to audit. The sample overlays report arrival, success or failure in text rather than through colour alone, and README images have alt text. | `InferenceDemoStatus.cs` and `DangerZoneTask.cs` in the Training Demo sample |

## Developer guide

This section is for whoever continues the project, whether that is AMD or a new team.

### Where things live

| Path | Unity assembly | What it holds |
| --- | --- | --- |
| `Unity/com.amd.schola/Runtime/` | `AMD.Schola.Runtime` | Agents, sensors, actuators, spaces, points, environments and steppers. It depends on nothing else in the package. |
| `Unity/com.amd.schola/Inference/` | `AMD.Schola.Inference` | `SentisPolicy` and `PolicyRunner`, which use Unity Inference Engine |
| `Unity/com.amd.schola/Training/` | `AMD.Schola.Training`, plus `Grpc`, `Generated` and `Editor` | `GrpcTrainingServer` and `GymServiceImpl` in `Grpc/`, `TrainingBatchSession`, `TrainingSession`, `TrainingWire`, the generated protobuf code in `Generated/`, and the trainer launcher with its Inspector in `Editor/` |
| `Unity/com.amd.schola/Plugins/Grpc/` | None | The Grpc.Core runtime and native plugins for each operating system, described in its [README](Unity/com.amd.schola/Plugins/Grpc/README.md) |
| `Unity/com.amd.schola/Tests/` | `AMD.Schola.Tests.EditMode` and `AMD.Schola.Tests.Training` | The Unity tests |
| `Unity/com.amd.schola/Samples~/TrainingDemo/` | Sample runtime, editor and test assemblies | The Training Demo sample, with its scripts, scene builders, `Scenes/`, `Materials/`, bundled `Models/` and tests. Unity skips folders whose names end in `~` until a user imports the sample, so CI does not build or test this code. |
| `Unity/com.amd.schola/Documentation~/` | None | The [setup guide](Unity/com.amd.schola/Documentation~/setup.md), [training guide](Unity/com.amd.schola/Documentation~/training.md), [sensors and actuators guide](Unity/com.amd.schola/Documentation~/sensors-and-actuators.md), [Danger Zone guide](Unity/com.amd.schola/Documentation~/danger-zone.md), [architecture diagrams](Unity/com.amd.schola/Documentation~/architecture/) and the [validation record](Unity/com.amd.schola/Documentation~/validation.md) |
| `Resources/python/schola/scripts/unity.py` | None | The `schola unity train` command |
| `Test/unity/` | None | Python tests for training, ONNX export, image models and live Unity runs |
| `.github/workflows/` and `.github/scripts/` | None | CI, the release workflow and the small check scripts they run |
| `deliverables/` | None | Course documents, which are not part of the product |

### Set up a development copy

1. Follow [Install](#install), and add `testables` as shown in [Run the tests](#run-the-tests) so that the package tests appear in Test Runner.
2. Create a Python environment and install the package with its test tools. This needs pip 25.1 or newer.

```bash
python -m venv .venv
source .venv/bin/activate          # On Windows use .venv\Scripts\Activate.ps1
python -m pip install --upgrade pip
python -m pip install --group Resources/python/pyproject.toml:test -e "./Resources/python[sb3]"
```

3. Before pushing C# changes, format them with the same CSharpier version as CI. This needs the .NET 8 SDK.

```bash
dotnet tool restore
dotnet csharpier format Unity/
```

Python code follows [Black](https://black.readthedocs.io/), and [CONTRIBUTING.md](CONTRIBUTING.md) has the general coding standards.

### Run the tests

**Unity tests.** There are about 350 tests, in the `AMD.Schola.Tests.EditMode` and `AMD.Schola.Tests.Training` assemblies.

1. In the project's `Packages/manifest.json`, add the line below next to `dependencies`.

```json
"testables": [ "com.amd.schola" ]
```

2. Open **Window → General → Test Runner** (or search for "Test Runner") and choose **EditMode**.
3. Click **Run All**.

The tests cover sensors and actuators (including bad values, raycasts and physics), environments with one or many agents, resets and early finishers, `SentisPolicy` and `PolicyRunner` with ONNX models, the stepper, the gRPC training server and sessions, dedicated physics, and the trainer launcher. Some tests log errors on purpose to check failure handling, so what matters is that every test shows a green check. Two camera tests in the `Graphics` category need a project with graphics and URP installed, and they skip themselves elsewhere. CI runs them in a separate graphics job.

**Python tests.** The Unity training tests live in `Test/unity/`. From the repository root, after step 2 of [Set up a development copy](#set-up-a-development-copy), run the command below.

```bash
python -m pytest Test/unity --confcutdir=Test/unity --import-mode=importlib -n 0 --timeout=60
```

The live tests need a running Unity Editor and skip themselves when none is running, so this command works anywhere. How to start a live test host is in the [training guide](Unity/com.amd.schola/Documentation~/training.md#verification). CI also runs upstream Schola's own Python tests in `Test/core`, `Test/scripts` and `Test/sb3`.

### Common changes

- **Add a sensor or actuator.** Write a MonoBehaviour that implements `ISensor` or `IActuator` and drag it into the agent's list. No change to `ScholaAgent` is needed. The rules and an example are in the [sensors and actuators guide](Unity/com.amd.schola/Documentation~/sensors-and-actuators.md) and the [setup guide](Unity/com.amd.schola/Documentation~/setup.md#custom-sensors-and-actuators).
- **Add a space or point type.** The MultiBinary change in [#25](https://github.com/csc301-2026-f/11-AMD-Schola/pull/25) is a good template. Add the classes under `Runtime/Spaces/` and `Runtime/Points/`, teach `TrainingWire.cs` to encode, decode and validate the new kind, map it to and from the protobuf messages in `Training/Grpc/ProtoTrainingMapper.cs`, and test both sides. If trained models should produce it too, `SentisPolicy` needs a case for it.
- **Change the messages between Unity and Python.** Edit the shared `.proto` files in `Proto/`, regenerate the Unity code with `python .github/scripts/generate_csharp.py`, and regenerate the Python and Unreal code the way upstream Schola does. The details are in [`Training/README.md`](Unity/com.amd.schola/Training/README.md).
- **Add any Unity file or folder.** Commit the `.meta` file that Unity creates next to it, because CI fails without it.
- **Change a sample scene.** Import the sample into a test project, rebuild the scene with its **Tools → Schola** menu item, save it into the sample's `Scenes/` folder, and copy the scene and material files back into `Samples~/TrainingDemo/` together with their `.meta` files so that references keep working.
- **Replace a bundled model.** Overwrite the `.onnx` file but keep its `.meta` file, and update the training details and SHA-256 hash in the sample's `Models/README.md`. The repository ignores `.onnx` files in general, so a new model file also needs its own exception in `.gitignore`.
- **Test sample changes.** Because CI never imports the sample, import it into a test project with `com.amd.schola` listed in `testables` and run its tests in Test Runner before opening the PR.

### CI and secrets

The `ci-ok` job sums up every other check, so branch protection on `main` should require only `ci-ok`. The formatting and file checks run on every PR, while the Unity, graphics, Python, codegen and smoke-test jobs run only when files they cover change, which keeps CI time low. The Unity jobs need three repository secrets, `UNITY_LICENSE`, `UNITY_EMAIL` and `UNITY_PASSWORD`, and anyone who forks or takes over the repository has to add their own, because secrets are not copied with a fork. If a run fails before Unity starts, for example because the GitHub API returned an error, choose **Re-run failed jobs** rather than changing code.

### Releasing a version

1. In a PR, raise `version` in `Unity/com.amd.schola/package.json`, then merge it.
2. Tag that commit on `main` and push the tag, for example `git tag unity-v0.1.0` followed by `git push origin unity-v0.1.0`.
3. The [release workflow](.github/workflows/release.yml) checks the tag, runs the Unity tests and publishes the GitHub Release. A version with a hyphen, such as `0.2.0-beta`, is marked as a pre-release.

### Git/GitHub workflow

Each change goes through the steps below.

1. **Track the work.** We kept one card per task on a shared Trello board, moving through *Backlog → Ready → In Progress → In Review → Done*. Any board works, as long as each task has one owner and clear acceptance criteria.
2. **Branch from `main`.** Each task gets one short-lived branch, for example `feat/unity-sensor-actuator-parity`. Nobody commits directly to `main`.
3. **Commit with Conventional Commits,** for example `feat(unity): add SentisPolicy to run ONNX models`.
4. **Open a pull request into `main`** and fill in the [PR template](.github/pull_request_template.md) with what changed, how it was tested, and the checklist. The PR **title** must start with `feat`, `fix`, `docs`, `test`, `refactor`, `build`, `chore` or `ci`, and CI checks this.
5. **Get a teammate's review.** Every PR needs at least one reviewer who is not the author, including for AI-assisted code, and the author must be able to explain every change. Review comments are fixed on the same branch.
6. **Pass the automated checks.** GitHub Actions runs formatting, `.meta`-file, manifest and PR-title checks, the Unity EditMode and graphics tests, the Python tests, a protobuf-to-C# codegen check and an end-to-end smoke test, and sums them up in `ci-ok`.
7. **Merge into `main`** with the *Merge pull request* button once the review is approved and the checks are green. If a merge turns out to be wrong, revert it with a new PR rather than rewriting history.

New source files carry AMD's copyright header. More detail is in [CONTRIBUTING.md](CONTRIBUTING.md).

## Handing over

The code is MIT-licensed and lives in a fork of AMD's Schola repository, so AMD can merge `Unity/com.amd.schola`, `Resources/python/schola/scripts/unity.py` and `Test/unity/` back into upstream Schola with contributor attribution. Nothing runs on a server and no cloud accounts were used, so taking over needs only access to this GitHub repository and, for CI, a Unity license stored as the three secrets in [CI and secrets](#ci-and-secrets).

The work we suggest next, roughly in order of value, is the interface renames in [#38](https://github.com/csc301-2026-f/11-AMD-Schola/pull/38), training inside built players, batched inference, a published `unity-v0.1.0` release, and testing the camera sensor and sample scenes with HDRP and URP. Each item is described under [What is not done yet](#project-status).

## License

This project is released under the **MIT License**. See [LICENSE.txt](LICENSE.txt) (Copyright (c) 2023-2026 Advanced Micro Devices, Inc.).

**Why MIT.**
- Upstream Schola is MIT-licensed. Our work is a fork and extension of it, so we keep the same license and copyright notice.
- At our 1 October 2026 meeting, AMD's representative said the proposed work is acceptable under the MIT license, and AMD anticipated that it could later be merged back into the upstream repository with contributor attribution.
- It is permissive, so studios and researchers can use, modify and ship Schola for Unity in their own games and tools with no extra obligations beyond keeping the notice.
- By contributing, you agree that your contributions are licensed under the same terms.

Third-party dependencies such as Unity Inference Engine, gRPC and Protobuf keep their own licenses.

## Unreal Engine plugin

The rest of this README is upstream Schola's guide to the Unreal Engine plugin, which our team did not change. For Unity, see [Install](#install) above.

### Install Unreal Engine

As the upstream Schola plugin is an Unreal Engine project, you will need to first install Unreal Engine. Refer to the table below to identify the correct version of Unreal Engine for each version of Schola.

>[!NOTE]
> Each Schola release may be compatible with other versions of Unreal Engine beyond the ones listed here, however these are the version(s) tested for each release.

| Schola version | Unreal Version |
| -------------- | -------------- |
| **2.1** | **5.5-5.7** |
| 2.0 | 5.5-5.6 |
| 1.3 | 5.5-5.6 |
| 1.2 | 5.5 |
| 1.1 | 5.5 |
| 1.0 | 5.4 |

### Installing Schola Into Your Unreal Project

To use the Unreal plugin in an existing Unreal Engine project, copy this repository to the `/Plugins` folder of your project, and pip install the Schola python package in `/Resources/python` using `pip install -e <path-to-plugin>/Resources/python[all]` (the folder that contains `pyproject.toml`).

> [!IMPORTANT]
> Since Schola is provided as C++ source you must recompile your project after adding it. Otherwise, you will receive a warning about Schola being built for another version of Unreal Engine regardless of what version you are using.

### Dependencies

#### Python

See `Resources/python/pyproject.toml` for a comprehensive list of dependencies. The following **optional dependency extras** are available when installing with pip (for example `pip install -e ./Resources/python[sb3]`):

| Extra | Description |
| ----- | ----------- |
| `sb3` | Dependencies for running training with Stable Baselines 3 |
| `rllib` | Dependencies for running training with RLlib |
| `minari` | Dependencies for collecting Minari datasets with Schola |
| `all` | Equivalent to installing `sb3`, `rllib`, and `minari` together |
| `docs` | Dependencies for building documentation with Sphinx |

Test dependencies are declared under `[dependency-groups]` in `pyproject.toml`, not as a pip extra. Install them with **`pip install --group test`** (for example `pip install --group test -e ./Resources/python[all]` from your project, or the same with `cd` into `Resources/python` first).

#### C++

All C++ dependencies for using Schola are bundled with the plugin under `/Source/ThirdParty` and do not need to be installed separately. These consist of `gRPC`, `protobuf` and `absl` (a dependency of gRPC).

### Build and Test

>[!IMPORTANT]
> Schola comes with all dependencies included. Only run these if you encounter issues during the setup.

#### Building Third Party Dependencies

Third party dependencies, specifically gRPC and Protobuf can be built using `Schola\Plugins\Schola\Resources\Build\windows_dependencies.bat` or `Schola\Plugins\Schola\Resources\Build\linux_dependencies.sh` depending on your OS. This will update the plugin ThirdParty folder to include copies of the dependencies including .lib/.a files, and copy protoc, and relevant plugins to the tools directory.

#### Generating gRPC/Protobuf Code

To generate code for gRPC and Protobuf run `schola compile-proto`. This will generate `*.pb.cc`, `*.pb.h` and `*.pb.py` files to the correct folders as well as fix several bugs in the default generator (e.g. ignore warnings in C++ code, and fix relative imports for python).

#### Generating Documentation

Documentation for Schola is built using a combination of Doxygen + Sphinx + Breathe.

1. Install Doxygen from [the website](https://www.doxygen.nl/).
2. Install documentation requirements for Schola using pip, for example `pip install -e "./Resources/python[docs]"` from the plugin root (or `pip install -e ".[docs]"` after `cd` into `Resources/python`).
3. Run the command `schola build-docs --builder html` from the root of this project (or supply the path to the plugin folder).

## Contact

For questions about Schola, contact the team at [Schola@amd.com](mailto:Schola@amd.com).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for issue and pull request guidelines, coding standards, and testing expectations.
