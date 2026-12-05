# Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

"""Policy mapping for heterogeneous Unity agent definitions."""

import pytest

from schola.core.protocols.protobuf.deserialize import from_proto
from schola.core.utils.id_manager import IdManager
from schola.generated.Definitions_pb2 import TrainingDefinition
from schola.generated.Spaces_pb2 import BoxSpace, Space


def _box_space(size):
    return Space(
        box_space=BoxSpace(
            shape_dimensions=[size],
            dimensions=[BoxSpace.BoxSpaceDimension(low=-1, high=1) for _ in range(size)],
        )
    )


@pytest.fixture
def unity_agent_ids():
    definition = TrainingDefinition()
    agents = definition.environment_definitions.add().agent_definitions
    # Unity leaves agent_type at the protobuf default (the empty string).
    agents["agent_0"].obs_space.CopyFrom(_box_space(1))
    agents["agent_0"].action_space.discrete_space.high = 2
    agents["agent_1"].obs_space.CopyFrom(_box_space(2))
    agents["agent_1"].action_space.CopyFrom(_box_space(1))

    ids, agent_types, _, _ = from_proto(definition)
    return IdManager(ids, agent_types)


def test_unity_agent_types_default_to_empty(unity_agent_ids):
    assert unity_agent_ids.agent_types_for_env(0) == {"agent_0": "", "agent_1": ""}


def test_heterogeneous_unity_agents_use_distinct_rllib_policies(unity_agent_ids):
    pytest.importorskip("ray.rllib")
    from schola.rllib.env import RayEnv

    # Populate the state used by BaseRayEnv.make_agent_to_policy without a simulator.
    env = object.__new__(RayEnv)
    env.id_manager = unity_agent_ids
    env.possible_agents = unity_agent_ids.ids[0]

    assert env.make_agent_to_policy() == {"agent_0": "agent_0", "agent_1": "agent_1"}
