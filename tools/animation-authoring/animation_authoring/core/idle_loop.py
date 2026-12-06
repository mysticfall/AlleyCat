"""Seamless idle loops: crossfade a take into its own continuation across the seam.

The loop keeps the take's interior untouched. Near the seam, each channel blends from the take into the same take one
period earlier (or later), so the motion arriving at the end of the loop flows into its start the way the take itself
would have continued. Context frames outside the chosen range feed the crossfade; when there is none, the closing
offset is spread linearly over the whole loop instead.

Everything here works on plain sampled values, without Blender:

- frames are 0-based sample indices into the take;
- rotations are unit quaternions ``(w, x, y, z)``, locations and scales are 3-tuples;
- joints are per-frame lists of world positions, one per bone in a fixed order.

The looped channels cover ``start..end`` inclusive; the last sample duplicates the first, so playback covers the
``end - start`` frames of the period.
"""
from __future__ import annotations

import math
from collections.abc import Sequence
from dataclasses import dataclass, field

ROTATION = "rotation"
LOCATION = "location"
SCALE = "scale"
PROPERTIES = (ROTATION, LOCATION, SCALE)

ROOT = "Root"
FEET = ("LeftFoot", "RightFoot", "LeftToeBase", "RightToeBase")

WIDTH = 30
MAX_ROTATION = 0.20
MAX_TRANSLATION = 0.025
MAX_SCALE = 0.01
MAX_FOOT_DRIFT = 0.020

Vector = tuple[float, float, float]
Quaternion = tuple[float, float, float, float]
Value = tuple[float, ...]
Channel = tuple[str, str]


class LoopError(ValueError):
    """The take or range cannot make a loop within the limits."""


# Small vector and quaternion helpers.

def _sub(a: Sequence[float], b: Sequence[float]) -> tuple[float, ...]:
    return tuple(x - y for x, y in zip(a, b))


def _distance(a: Sequence[float], b: Sequence[float]) -> float:
    return math.sqrt(sum((x - y) ** 2 for x, y in zip(a, b)))


def _lerp(a: Sequence[float], b: Sequence[float], t: float) -> tuple[float, ...]:
    return tuple(x + (y - x) * t for x, y in zip(a, b))


def _normalised(q: Sequence[float]) -> Quaternion:
    length = math.sqrt(sum(c * c for c in q))
    if length == 0.0:
        return (1.0, 0.0, 0.0, 0.0)
    return tuple(c / length for c in q)  # type: ignore[return-value]


def _multiply(a: Sequence[float], b: Sequence[float]) -> Quaternion:
    aw, ax, ay, az = a
    bw, bx, by, bz = b
    return (aw * bw - ax * bx - ay * by - az * bz,
            aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw)


def _conjugate(q: Sequence[float]) -> Quaternion:
    return (q[0], -q[1], -q[2], -q[3])


def rotation_delta(a: Sequence[float], b: Sequence[float]) -> Quaternion:
    """The shortest rotation taking ``a`` to ``b``."""
    delta = _normalised(_multiply(b, _conjugate(a)))
    return delta if delta[0] >= 0.0 else tuple(-c for c in delta)  # type: ignore[return-value]


def rotation_angle(a: Sequence[float], b: Sequence[float]) -> float:
    return 2.0 * math.acos(min(1.0, abs(rotation_delta(a, b)[0])))


def slerp(a: Sequence[float], b: Sequence[float], t: float) -> Quaternion:
    dot = sum(x * y for x, y in zip(a, b))
    if dot < 0.0:
        b = tuple(-c for c in b)
        dot = -dot
    if dot > 0.9995:
        return _normalised(_lerp(a, b, t))
    theta = math.acos(dot)
    sin = math.sin(theta)
    wa = math.sin((1.0 - t) * theta) / sin
    wb = math.sin(t * theta) / sin
    return _normalised(tuple(wa * x + wb * y for x, y in zip(a, b)))


IDENTITY: Quaternion = (1.0, 0.0, 0.0, 0.0)


def smoothstep(x: float) -> float:
    x = min(1.0, max(0.0, x))
    return x * x * (3.0 - 2.0 * x)


# Loop construction.

def crossfade_spans(take_last: int, start: int, end: int, width: int) -> tuple[int, int]:
    """Frames of crossfade before the end (pre-roll) and after it (post-roll), up to ``2 * width`` in total.

    Context before ``start`` feeds the pre-roll, context after ``end`` the post-roll; a side lacking context hands its
    share to the other. The crossfade never reaches across the whole loop.
    """
    pre = start
    post = take_last - end
    before = min(width, pre)
    after = min(2 * width - before, post)
    before = min(2 * width - after, pre)
    while before + after > end - start - 2:
        if before >= after:
            before -= 1
        else:
            after -= 1
    return max(before, 0), max(after, 0)


def _blend(a: Value, b: Value, t: float, rotation: bool) -> Value:
    return slerp(a, b, t) if rotation else _lerp(a, b, t)


def loop_channel(samples: Sequence[Value], start: int, end: int, before: int, after: int,
                 rotation: bool) -> list[Value]:
    """Loop one channel over ``start..end`` inclusive; the last value duplicates the first."""
    period = end - start
    looped = [tuple(samples[f]) for f in range(start, end + 1)]
    if before + after == 0:
        first, last = samples[start], samples[end]
        if rotation:
            offset = rotation_delta(last, first)
            looped = [_normalised(_multiply(slerp(IDENTITY, offset, i / period), v)) for i, v in enumerate(looped)]
        else:
            offset = _sub(first, last)
            looped = [tuple(x + o * i / period for x, o in zip(v, offset)) for i, v in enumerate(looped)]
        looped[-1] = tuple(samples[start])
        return looped

    span = before + after

    def unrolled(t: int) -> Value:
        weight = smoothstep((t - (end - before)) / span)
        return _blend(tuple(samples[t]), tuple(samples[t - period]), weight, rotation)

    for f in range(end - before, end + 1):
        looped[f - start] = unrolled(f)
    for f in range(start, start + after + 1):
        looped[f - start] = unrolled(f + period)
    looped[-1] = looped[0]
    return looped


def seam_cost(joints: Sequence[Sequence[Vector]], start: int, end: int, before: int, after: int) -> float:
    """Mean joint mismatch between the take and itself one period on, per crossfade frame.

    Dividing by the crossfade length once more favours longer crossfades, which spread the same mismatch thinner.
    """
    period = end - start
    times = list(range(end - before, end + after + 1)) if before + after else [end]
    total = 0.0
    for t in times:
        a, b = joints[t], joints[t - period]
        total += sum(_distance(p, q) for p, q in zip(a, b)) / max(len(a), 1)
    return total / len(times) / len(times)


def minimum_length(width: int) -> int:
    return 2 * width + 3


def choose_range(joints: Sequence[Sequence[Vector]], start: int, end: int, width: int,
                 search: int = 0) -> tuple[int, int, int, int]:
    """The range near ``start..end`` (within ``search`` frames each way) whose seam matches best."""
    take_last = len(joints) - 1
    best: tuple[tuple[float, int], tuple[int, int, int, int]] | None = None
    for s in range(max(0, start - search), min(take_last, start + search) + 1):
        for e in range(max(0, end - search), min(take_last, end + search) + 1):
            if e - s < minimum_length(width):
                continue
            before, after = crossfade_spans(take_last, s, e, width)
            key = (seam_cost(joints, s, e, before, after), abs(s - start) + abs(e - end))
            if best is None or key < best[0]:
                best = (key, (s, e, before, after))
    if best is None:
        raise LoopError(f"No loop of at least {minimum_length(width)} frames fits the take near {start}..{end}.")
    return best[1]


def largest_step(rows: Sequence[Sequence[Vector]]) -> float:
    """The largest distance any joint moves between consecutive rows."""
    return max((_distance(p, q) for a, b in zip(rows, rows[1:]) for p, q in zip(a, b)), default=0.0)


@dataclass
class LoopPlan:
    start: int
    end: int
    before: int
    after: int
    channels: dict[Channel, list[Value]] = field(default_factory=dict)

    @property
    def period(self) -> int:
        return self.end - self.start

    def summary(self, joints: Sequence[Sequence[Vector]], looped_joints: Sequence[Sequence[Vector]]) -> dict:
        wrap = list(looped_joints[-3:-1]) + list(looped_joints[:3])
        return {
            "start": self.start,
            "end": self.end,
            "crossfade_before": self.before,
            "crossfade_after": self.after,
            "seam_gap_m": max((_distance(p, q) for p, q in zip(joints[self.end], joints[self.start])), default=0.0),
            "largest_step_m": largest_step(list(looped_joints) + list(looped_joints[1:2])),
            "take_largest_step_m": largest_step(joints),
            "wrap_largest_step_m": largest_step(wrap),
        }


def _correction(original: Value, looped: Value, prop: str) -> float:
    if prop == ROTATION:
        return rotation_angle(original, looped)
    return _distance(original, looped)


LIMITS = {ROTATION: MAX_ROTATION, LOCATION: MAX_TRANSLATION, SCALE: MAX_SCALE}


def plan_loop(names: Sequence[str], joints: Sequence[Sequence[Vector]], channels: dict[Channel, Sequence[Value]],
              start: int, end: int, width: int = WIDTH, search: int = 0) -> LoopPlan:
    """Choose the range and loop every channel, refusing seams that need too much correction.

    ``names`` orders the bones in each ``joints`` row; ``channels`` maps ``(bone, property)`` to per-frame values.
    """
    if width < 3:
        raise LoopError("The crossfade window needs at least 3 frames.")
    if not 0 <= start < end < len(joints):
        raise LoopError(f"The range {start}..{end} lies outside the take's {len(joints)} frames.")
    if end - start < minimum_length(width):
        raise LoopError(f"A loop needs at least {minimum_length(width)} frames with a {width}-frame window.")
    missing = [name for name in (ROOT, *FEET) if name not in names]
    if missing:
        raise LoopError(f"The rig lacks {', '.join(missing)}.")
    start, end, before, after = choose_range(joints, start, end, width, search)

    root = list(names).index(ROOT)
    used = [joints[f][root] for f in range(start - before, end + after + 1)]
    travel = max(math.hypot(p[0] - used[0][0], p[1] - used[0][1]) for p in used)
    if travel > MAX_TRANSLATION:
        raise LoopError(f"The take has root travel of {travel:.3f} m over the loop; an idle must stay in place.")

    plan = LoopPlan(start, end, before, after)
    for (bone, prop), samples in channels.items():
        if prop not in PROPERTIES:
            raise LoopError(f'Unsupported channel "{prop}" on "{bone}".')
        looped = loop_channel(samples, start, end, before, after, prop == ROTATION)
        worst = max(_correction(samples[start + i], value, prop) for i, value in enumerate(looped[:-1]))
        if worst > LIMITS[prop]:
            raise LoopError(f'The seam needs too much {prop} correction on "{bone}".')
        plan.channels[(bone, prop)] = looped
    return plan


def check_feet(names: Sequence[str], joints: Sequence[Sequence[Vector]], looped_joints: Sequence[Sequence[Vector]],
               start: int) -> None:
    """Refuse loops that move a foot further than ``MAX_FOOT_DRIFT`` from where the take had it."""
    indices = [list(names).index(foot) for foot in FEET]
    for i, row in enumerate(looped_joints):
        for index in indices:
            drift = _distance(row[index], joints[start + i][index])
            if drift > MAX_FOOT_DRIFT:
                raise LoopError(f"The loop moves {names[index]} by {drift:.3f} m at frame {start + i}.")
