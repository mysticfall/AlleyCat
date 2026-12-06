"""Locomotion category: six gait cycles and two stationary turns, each generated in its own run."""
from __future__ import annotations

from . import locomotion_constraints
from .categories import GAIT_CYCLE, TURN_REFERENCE, Category, Recipe, Role, register

GAIT_ROLES = ("forward", "backward", "left_noncross", "right_noncross", "left_cross", "right_cross")
TURN_ROLES = ("left_turn", "right_turn")

_LABELS = {
    "forward": "Forward",
    "backward": "Backward",
    "left_noncross": "Left sidestep",
    "right_noncross": "Right sidestep",
    "left_cross": "Left crossover",
    "right_cross": "Right crossover",
    "left_turn": "Left turn",
    "right_turn": "Right turn",
}

_PROMPTS = {
    "forward": "A person walks forward.",
    "backward": "A person walks backwards.",
    "left_noncross": "A person sidesteps left without crossing feet.",
    "right_noncross": "A person sidesteps right without crossing feet.",
    "left_cross": "A person crosses the right foot in front while stepping left.",
    "right_cross": "A person crosses the left foot in front while stepping right.",
    "left_turn": "A person takes steps to turn left in place.",
    "right_turn": "A person takes steps to turn right in place.",
}

LOCOMOTION = register(Category(
    name="locomotion",
    label="Locomotion",
    roles=tuple(Role(role, _LABELS[role], GAIT_CYCLE, loops=True) for role in GAIT_ROLES)
    + tuple(Role(role, _LABELS[role], TURN_REFERENCE, loops=False) for role in TURN_ROLES),
    recipes={role: Recipe(prompt=_PROMPTS[role], duration=8.0 if role in GAIT_ROLES else 6.0,
                          constraints=lambda duration, role=role: locomotion_constraints.build(role, duration))
             for role in (*GAIT_ROLES, *TURN_ROLES)},
))
