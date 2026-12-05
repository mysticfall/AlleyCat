"""Idle loop crossfade contract: the seam closes on the take's own continuation without a lurch.

Runs the loop maths inside Blender because ``kimodo_pipeline.idle_loop`` uses ``mathutils``. Requires ``blender``.
"""
from __future__ import annotations

import shutil
import subprocess
from pathlib import Path

import pytest

PIPELINE = Path(__file__).resolve().parents[1]

SCRIPT = r"""
import math
import sys

sys.path.insert(0, sys.argv[sys.argv.index("--") + 1])
from mathutils import Quaternion, Vector

from kimodo_pipeline.idle_loop import crossfade_spans, loop_channel


def check(condition, message):
    if not condition:
        raise SystemExit(f"FAIL: {message}")


# Width is split by the context on each side; a missing side hands its share to the other.
check(crossfade_spans(1, 300, 1, 240, 30) == (0, 60), "post-roll only should take the whole crossfade")
check(crossfade_spans(1, 240, 61, 240, 30) == (60, 0), "pre-roll only should take the whole crossfade")
check(crossfade_spans(1, 300, 31, 240, 30) == (30, 30), "both sides should share the crossfade")
check(crossfade_spans(1, 240, 1, 240, 30) == (0, 0), "no context leaves no crossfade")

# A slow drift plus sway whose period does not match the loop, so the range does not close by itself.
first, last, start, end = 1, 300, 1, 240
take = [Vector((0.02 * math.sin(f / 23.0) + 0.0001 * f, 0.01 * math.cos(f / 17.0), 0.0)) for f in range(first, last + 1)]
take_step = max((take[i + 1] - take[i]).length for i in range(len(take) - 1))
gap = (take[end - first] - take[start - first]).length
check(gap > 10 * take_step, "fixture must have a seam gap worth closing")

for begin in (start, 31):
    before, after = crossfade_spans(first, last, begin, end, 30)
    looped = loop_channel(take, first, begin, end, before, after, rotation=False)
    check((looped[-1] - looped[0]).length < 1e-9, "duplicate closing key must equal the opening")
    steps = [(looped[i + 1] - looped[i]).length for i in range(len(looped) - 1)]
    steps.append((looped[1] - looped[-1]).length)
    check(max(steps) < 2.0 * take_step, f"loop step {max(steps)} exceeds twice the take's {take_step}")
    for frame in range(begin + after + 1, end - before):
        check((looped[frame - begin] - take[frame - first]).length < 1e-9, "interior must stay untouched")

# Rotations close the same way.
rotations = [Quaternion((0.0, 0.0, 1.0), 0.15 * math.sin(f / 19.0) + 0.0005 * f) for f in range(first, last + 1)]
looped = loop_channel(rotations, first, start, end, 0, 60, rotation=True)
check(looped[-1].rotation_difference(looped[0]).angle < 1e-6, "rotation seam must close")
rotation_step = max(rotations[i].rotation_difference(rotations[i + 1]).angle for i in range(len(rotations) - 1))
check(max(looped[i].rotation_difference(looped[i + 1]).angle for i in range(len(looped) - 1)) < 2.0 * rotation_step,
      "rotation crossfade must not lurch")

# Without context the closing offset is spread across the loop instead of crammed into the ends.
short = take[: end - first + 1]
looped = loop_channel(short, first, start, end, 0, 0, rotation=False)
check((looped[-1] - looped[0]).length < 1e-9, "fallback must close the seam")
check(max((looped[i + 1] - looped[i]).length for i in range(len(looped) - 1)) < take_step + gap / (end - start) + 1e-9,
      "fallback must spread the offset evenly")
print("IDLE_LOOP_OK")
"""


@pytest.mark.skipif(shutil.which("blender") is None, reason="requires blender")
def test_crossfade_closes_the_seam_without_a_lurch() -> None:
    result = subprocess.run(
        ["blender", "--background", "--factory-startup", "--python-exit-code", "1", "--python-expr", SCRIPT, "--",
         str(PIPELINE)],
        text=True, capture_output=True, check=False, timeout=300,
    )
    assert result.returncode == 0 and "IDLE_LOOP_OK" in result.stdout, result.stdout[-4000:] + result.stderr[-4000:]
