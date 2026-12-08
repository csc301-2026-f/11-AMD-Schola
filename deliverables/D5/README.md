# D5 demos

## FPS Defender

Extract **Schola-FPS-Defender-macOS.zip** and open **Schola FPS Defender.app**. It starts in spectator mode with the trained defender. Press **F1** to play, use **WASD** and the mouse to move and aim, and press **R** to restart the round. The game runs the bundled ONNX model in Unity and does not require Python.

The distributed build includes the Unity FPS Microgame assets as part of the game. See the third-party notices alongside the app and the [Unity Asset Store EULA](https://unity.com/legal/as-terms).

## Crossroads

1. Extract **Schola-Crossroads.zip** into this D5 directory so `Schola-Crossroads` sits beside the ZIP.
2. Open that folder as a project in **Unity 6000.3.24f1**. Its manifest loads AMD Schola from this checkout.
3. Open `Assets/Crossroads/Crossroads.unity` and press **Play**.

Crossroads demonstrates twelve Schola agents in a shared traffic environment. Each vehicle receives observations and acts through a scripted policy. The demo runs entirely in the Editor.
