"""Kimodo constraint lists for locomotion recipes.

Each role is generated in its own run, so every list describes one role from frame 0. Coordinates follow Kimodo:
``smooth_root_2d`` holds ``[x, z]`` with the character facing ``+z`` at heading ``[1, 0]`` (``[cos, sin]`` of the yaw,
left positive). Gait roles pin a straight root path with a fixed heading; turns pin the heading only at the first and
last frame and keep the root in place in between; sidesteps add alternating foot pins so the feet never cross.

Full-body pose constraints are deliberately absent: pinning one pose at block boundaries leaned every generated walk
backwards and froze the arms. The foot-pin poses come from ``data/sidestep_pins.json`` and already clear the floor, so
building a list needs no Kimodo forward kinematics.
"""
from __future__ import annotations

import json
import math
from functools import cache
from pathlib import Path
from typing import Any

FPS = 30
STEP = 15
"""Frames between root-path samples."""

VELOCITIES = {
    "forward": (0.0, 0.596),
    "backward": (0.0, -0.596),
    "left_noncross": (0.3, 0.0),
    "right_noncross": (-0.3, 0.0),
    "left_cross": (0.447, 0.0),
    "right_cross": (-0.447, 0.0),
}
"""Root velocity per gait role in metres per second, ``(x, z)``. Positive x is the character's left."""

TURN_YAW = {"left_turn": math.pi / 2, "right_turn": -math.pi / 2}

PIN_DATA = Path(__file__).with_name("data") / "sidestep_pins.json"
_PIN_DIRECTIONS = {"left_noncross": "positive_x", "right_noncross": "negative_x"}


@cache
def _pins() -> dict[str, Any]:
    return json.loads(PIN_DATA.read_text(encoding="utf-8"))["directions"]


def frame_count(duration: float) -> int:
    count = int(round(duration * FPS))
    if count < 2:
        raise ValueError("A locomotion run needs at least two frames")
    return count


def _samples(count: int) -> list[int]:
    last = count - 1
    frames = list(range(0, last + 1, STEP))
    if frames[-1] != last:
        frames.append(last)
    return frames


def _heading(yaw: float) -> list[float]:
    return [round(math.cos(yaw), 6), round(math.sin(yaw), 6)]


def _position(velocity: tuple[float, float], frame: int) -> list[float]:
    seconds = frame / FPS
    return [round(velocity[0] * seconds, 6), round(velocity[1] * seconds, 6)]


def gait(role: str, duration: float) -> list[dict[str, Any]]:
    """Root path with a constant heading, plus foot pins for the two sidestep roles."""
    velocity = VELOCITIES[role]
    frames = _samples(frame_count(duration))
    constraints: list[dict[str, Any]] = [{
        "type": "root2d",
        "frame_indices": frames,
        "smooth_root_2d": [_position(velocity, frame) for frame in frames],
        "global_root_heading": [_heading(0.0) for _ in frames],
    }]
    if role in _PIN_DIRECTIONS:
        constraints.extend(_foot_pins(_pins()[_PIN_DIRECTIONS[role]], velocity, frame_count(duration)))
    return constraints


def _foot_pins(templates: dict[str, list[dict[str, Any]]], velocity: tuple[float, float],
               count: int) -> list[dict[str, Any]]:
    # The templates alternate feet every STEP frames from frame STEP; the cycle repeats for longer runs and stops
    # STEP frames before the end so the last step can settle.
    lead = min(templates, key=lambda foot: templates[foot][0]["offset"])
    order = [lead, next(foot for foot in templates if foot != lead)]
    pins: dict[str, dict[str, Any]] = {}
    used = {foot: 0 for foot in templates}
    for index, frame in enumerate(range(STEP, count - STEP, STEP)):
        foot = order[index % 2]
        template = templates[foot][used[foot] % len(templates[foot])]
        used[foot] += 1
        x, z = _position(velocity, frame)
        pin = pins.setdefault(foot, {"type": foot, "frame_indices": [], "smooth_root_2d": [],
                                     "root_positions": [], "local_joints_rot": []})
        pin["frame_indices"].append(frame)
        pin["smooth_root_2d"].append([x, z])
        pin["root_positions"].append([x, template["root_height"], z])
        pin["local_joints_rot"].append(template["local_joints_rot"])
    return [pins[foot] for foot in order if foot in pins]


def turn(role: str, duration: float) -> list[dict[str, Any]]:
    """Heading pinned at the first and last frame; the root stays in place throughout."""
    count = frame_count(duration)
    last = count - 1
    frames = _samples(count)
    return [
        {
            "type": "root2d",
            "frame_indices": [0, last],
            "smooth_root_2d": [[0.0, 0.0], [0.0, 0.0]],
            "global_root_heading": [_heading(0.0), _heading(TURN_YAW[role])],
        },
        {
            "type": "root2d",
            "frame_indices": [frame for frame in frames if 0 < frame < last],
            "smooth_root_2d": [[0.0, 0.0] for frame in frames if 0 < frame < last],
        },
    ]


def build(role: str, duration: float) -> list[dict[str, Any]]:
    if role in VELOCITIES:
        return gait(role, duration)
    if role in TURN_YAW:
        return turn(role, duration)
    raise ValueError(f"Unknown locomotion role {role!r}")
