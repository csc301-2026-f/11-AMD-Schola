# Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

"""Tests schola unity train --direct wiring without a Unity Editor."""

import contextlib

import gymnasium as gym
import numpy as np
from stable_baselines3.common.vec_env import DummyVecEnv

import schola.core.protocols.protobuf.grpc_protocol as grpc_protocol
import schola.sb3.env as sb3_env
import schola.unity.bridge as bridge
from schola.scripts.unity import train


class _ReachTarget(gym.Env):
    def __init__(self):
        box = gym.spaces.Box(-10.0, 10.0, shape=(3,), dtype=np.float32)
        self.observation_space = gym.spaces.Dict(
            {"agent_position": box, "target_position": box}
        )
        self.action_space = gym.spaces.Dict(
            {"translate": gym.spaces.Box(-0.1, 0.1, shape=(3,), dtype=np.float32)}
        )
        self.agent = np.ones(3, np.float32)

    def _obs(self):
        return {"agent_position": self.agent, "target_position": np.zeros(3, np.float32)}

    def reset(self, *, seed: int | None = None, options: dict | None = None):
        super().reset(seed=seed)
        self.agent = np.ones(3, np.float32)
        return self._obs(), {}

    def step(self, action):
        self.agent = (self.agent + np.asarray(action, np.float32)).astype(np.float32)
        return self._obs(), -float(np.linalg.norm(self.agent)), False, False, {}


def test_direct_connects_insecure_grpc_and_skips_bridge(monkeypatch, tmp_path):
    captured = {}

    def fake_protocol(url, port, credential_mode="local", **kwargs):
        captured["url"] = url
        captured["port"] = port
        captured["credential_mode"] = credential_mode
        return None

    @contextlib.contextmanager
    def fake_bridge(*args, **kwargs):
        raise AssertionError("UnityBridgeServer must not start in --direct mode")
        yield

    monkeypatch.setattr(bridge, "UnityBridgeServer", fake_bridge)
    monkeypatch.setattr(grpc_protocol, "GrpcProtocol", fake_protocol)
    monkeypatch.setattr(sb3_env, "VecEnv", lambda *args: DummyVecEnv([_ReachTarget]))

    train(
        direct=True,
        port=8000,
        timesteps=128,
        checkpoint=tmp_path / "grpc_ppo",
    )

    assert captured == {
        "url": "127.0.0.1",
        "port": 8000,
        "credential_mode": "insecure",
    }
    assert (tmp_path / "grpc_ppo.zip").exists()
