"""Shared fixtures for core tests: a small, valid animation project."""
from __future__ import annotations

import copy
import sys
from pathlib import Path

TOOL_ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOL_ROOT))

GENERATED = {"kind": "generated", "prompt": "A person walks forward.", "seed": 7, "durations": [8.0],
             "model": "Kimodo-SOMA-RP-v1", "diffusion_steps": 100, "sample": 2}
GAIT_ROLES = ("forward", "backward", "left_noncross", "right_noncross", "left_cross", "right_cross")


def _turn(role: str, start: int) -> dict:
    sign = 1 if role == "left_turn" else -1
    landmark = {"frame": start + 10, "phase": 0.1, "progress_radians": 0.2 * sign}
    return {"signed_span_radians": 1.5 * sign, "duration_seconds": 3.0, "angular_rate_radians_per_second": 0.5 * sign,
            "feet": [{"foot": "LeftFoot", "lift": landmark, "toe": landmark, "recovery": landmark},
                     {"foot": "RightFoot", "lift": landmark, "toe": landmark, "recovery": landmark}],
            "conventions": {"facing": "f", "sign": "s", "lift_measurement": "l"}}


def _take(take_id: str, category: str, role: str, body: str, measurement: str, record: dict) -> dict:
    return {"id": take_id, "category": category, "role": role, "body": body, "provenance": dict(GENERATED),
            "frames": {"count": 240, "rate": 30}, "range": [60, 120], "approval": "approved",
            "measurements": {measurement: record}}


def project_data() -> dict:
    """Idle ``default`` with per-body loops; locomotion ``default`` with shared takes for both bodies."""
    takes = [_take("idle_default_female", "idle", "loop", "female", "idle_loop", {}),
             _take("idle_default_male", "idle", "loop", "male", "idle_loop", {})]
    roles = {}
    for role in GAIT_ROLES:
        takes.append(_take(f"walk_{role}", "locomotion", role, "both", "gait_cycle",
                           {"period": 60, "travel": [0.0, 0.0, 2.0], "facing_radians": 0.0, "speed": 1.0,
                            "direction": [0.0, 0.0, 1.0]}))
        roles[role] = {"both": f"walk_{role}"}
    for role in ("left_turn", "right_turn"):
        takes.append(_take(f"walk_{role}", "locomotion", role, "both", "turn_reference", _turn(role, 60)))
        roles[role] = {"both": f"walk_{role}"}
    return {
        "schema": "animation_project_v1",
        "variants": [
            {"category": "idle", "id": "default", "tags": ["calm"], "description": "stands calmly",
             "roles": {"loop": {"female": "idle_default_female", "male": "idle_default_male"}}},
            {"category": "locomotion", "id": "default", "tags": ["relaxed"], "description": "walks easily",
             "roles": roles},
        ],
        "takes": takes,
    }


def fresh() -> dict:
    return copy.deepcopy(project_data())
