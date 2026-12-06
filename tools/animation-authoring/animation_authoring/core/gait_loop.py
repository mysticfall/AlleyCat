"""Seamless gait loops: crossfade several strides of a walk take into their own continuation across the seam.

A gait loop repeats as a unit while the character travels, so the end of the loop must flow into its start moved by
the loop's travel. The loop keeps the take's interior untouched and, near the seam, blends every channel from the take
into the same take one loop period earlier (or later), like :mod:`idle_loop`. Local channels blend exactly as idle
channels do. The *carrier*, the topmost animated bone that holds the root travel, blends in world space against the
take one period away moved by the travel transform ``T``: a planar translation plus a yaw about the vertical axis.
Post-roll frames written into the loop start are moved back by ``T``'s inverse, and the duplicate last frame is
``T`` applied to the first, so each repeat continues where the previous one ended.

Everything here works on plain sampled values, without Blender:

- frames are 0-based sample indices into the take, and the loop covers ``start..end`` inclusive, the last sample
  duplicating the first (moved by ``T`` for the carrier), so playback covers the ``end - start`` frames of the period;
- the carrier's samples are world-space ``(location, rotation)`` pairs in Blender's frame: Z up, travel in XY;
- rotations are unit quaternions ``(w, x, y, z)``; locations and scales are 3-tuples;
- joints are per-frame lists of world positions, one per bone in a fixed order.
"""
from __future__ import annotations

import math
from collections.abc import Sequence
from dataclasses import dataclass, field

from . import idle_loop
from .idle_loop import LOCATION, PROPERTIES, ROTATION, SCALE, LoopError, Quaternion, Value, Vector

GAIT_ROLES = ("forward", "backward", "left_noncross", "right_noncross", "left_cross", "right_cross")

WIDTH = 15
SEARCH = 3
MARGIN_SECONDS = 1.5
MIN_TRAVEL = 0.10
MAX_YAW = 0.35
MAX_ROTATION = idle_loop.MAX_ROTATION
MAX_TRANSLATION = idle_loop.MAX_TRANSLATION
MAX_SCALE = idle_loop.MAX_SCALE
MAX_CARRIER_TRANSLATION = 0.05
MAX_CARRIER_ROTATION = idle_loop.MAX_ROTATION

LIMITS = {ROTATION: MAX_ROTATION, LOCATION: MAX_TRANSLATION, SCALE: MAX_SCALE}
CARRIER_LIMITS = {ROTATION: MAX_CARRIER_ROTATION, LOCATION: MAX_CARRIER_TRANSLATION}

Pose = tuple[Vector, Quaternion]


def require_gait_role(role: str) -> None:
    if role not in GAIT_ROLES:
        raise LoopError(f'Role "{role}" is not a gait role; walk loops are made from {", ".join(GAIT_ROLES)}')


# The travel transform: a yaw about Z followed by a planar translation; heights are left alone.

def _axis_angle_z(angle: float) -> Quaternion:
    return (math.cos(angle / 2.0), 0.0, 0.0, math.sin(angle / 2.0))


def yaw_of(q: Sequence[float]) -> float:
    """The twist of ``q`` about the vertical (Z) axis, in radians."""
    return 2.0 * math.atan2(q[3], q[0])


def yaw_delta(a: Sequence[float], b: Sequence[float]) -> float:
    """The yaw about Z of the world rotation taking ``a`` to ``b``, in ``(-pi, pi]``."""
    return math.remainder(yaw_of(idle_loop.rotation_delta(a, b)), math.tau)


@dataclass(frozen=True)
class Travel:
    """``p -> Rz(yaw) p + (x, y, 0)`` for locations and ``q -> Rz(yaw) q`` for rotations."""

    yaw: float
    x: float
    y: float

    def location(self, p: Sequence[float]) -> Vector:
        c, s = math.cos(self.yaw), math.sin(self.yaw)
        return (c * p[0] - s * p[1] + self.x, s * p[0] + c * p[1] + self.y, p[2])

    def rotation(self, q: Sequence[float]) -> Quaternion:
        return idle_loop._normalised(idle_loop._multiply(_axis_angle_z(self.yaw), q))

    def pose(self, pose: Pose) -> Pose:
        return self.location(pose[0]), self.rotation(pose[1])

    def inverse(self) -> Travel:
        c, s = math.cos(-self.yaw), math.sin(-self.yaw)
        return Travel(-self.yaw, -(c * self.x - s * self.y), -(s * self.x + c * self.y))

    @property
    def distance(self) -> float:
        return math.hypot(self.x, self.y)


def estimate_travel(carrier: Sequence[Pose], start: int, end: int, before: int, after: int) -> Travel:
    """The transform taking the carrier one period back onto itself, averaged over the crossfade frames.

    Averaging over the frames the crossfade blends keeps a single frame's sway out of the per-repeat travel.
    """
    period = end - start
    times = list(range(end - before, end + after + 1)) if before + after else [end]
    yaw = sum(yaw_delta(carrier[t - period][1], carrier[t][1]) for t in times) / len(times)
    c, s = math.cos(yaw), math.sin(yaw)
    x = y = 0.0
    for t in times:
        p, q = carrier[t - period][0], carrier[t][0]
        x += q[0] - (c * p[0] - s * p[1])
        y += q[1] - (s * p[0] + c * p[1])
    return Travel(yaw, x / len(times), y / len(times))


def _blend_pose(a: Pose, b: Pose, t: float) -> Pose:
    return idle_loop._lerp(a[0], b[0], t), idle_loop.slerp(a[1], b[1], t)  # type: ignore[return-value]


def loop_carrier(carrier: Sequence[Pose], start: int, end: int, before: int, after: int,
                 travel: Travel) -> list[Pose]:
    """Loop the carrier's world poses over ``start..end`` inclusive; the last pose is ``travel`` of the first."""
    period = end - start
    looped: list[Pose] = [(tuple(carrier[f][0]), tuple(carrier[f][1]))  # type: ignore[misc]
                          for f in range(start, end + 1)]
    back = travel.inverse()
    if before + after == 0:
        target = travel.pose(carrier[start])
        offset = idle_loop._sub(target[0], carrier[end][0])
        turn = idle_loop.rotation_delta(carrier[end][1], target[1])
        for i, (p, q) in enumerate(looped):
            w = i / period
            looped[i] = (tuple(x + o * w for x, o in zip(p, offset)),
                         idle_loop._normalised(idle_loop._multiply(idle_loop.slerp(idle_loop.IDENTITY, turn, w), q)))
        looped[-1] = travel.pose(looped[0])
        return looped

    span = before + after

    def unrolled(t: int) -> Pose:
        weight = idle_loop.smoothstep((t - (end - before)) / span)
        return _blend_pose(carrier[t], travel.pose(carrier[t - period]), weight)

    for f in range(end - before, end + 1):
        looped[f - start] = unrolled(f)
    for f in range(start, start + after + 1):
        looped[f - start] = back.pose(unrolled(f + period))
    looped[-1] = travel.pose(looped[0])
    return looped


# Range choice on joints with the travel removed.

def local_joints(joints: Sequence[Sequence[Vector]], carrier: Sequence[Pose]) -> list[list[Vector]]:
    """Joints relative to the carrier's floor point and yaw, so strides compare regardless of where they happen."""
    rows = []
    for row, (location, rotation) in zip(joints, carrier):
        yaw = yaw_of(rotation)
        c, s = math.cos(-yaw), math.sin(-yaw)
        rows.append([(c * (p[0] - location[0]) - s * (p[1] - location[1]),
                      s * (p[0] - location[0]) + c * (p[1] - location[1]), p[2]) for p in row])
    return rows


def window(count: int, fps: int) -> tuple[int, int]:
    """Frames a loop range may cover: the take without its start and stop, like the gait cycle search."""
    margin = round(MARGIN_SECONDS * fps)
    first, last = margin, count - 1 - margin
    if last <= first:
        return 0, count - 1
    return first, last


def propose_range(local: Sequence[Sequence[Vector]], stride: int, width: int = WIDTH, search: int = SEARCH,
                  fps: int = 30) -> tuple[int, int, int]:
    """The longest ``k * stride`` range (ends moved by up to ``search`` frames) whose seam matches best.

    The range keeps to the middle of the take (see :func:`window`); the crossfade may read context outside it. Returns
    ``(start, end, strides)``.
    """
    if stride < 1:
        raise LoopError("The stride must be at least one frame")
    count = len(local)
    take_last = count - 1
    first, last = window(count, fps)
    minimum = idle_loop.minimum_length(width)
    strides = (last - first) // stride
    if strides < 1 or strides * stride + search < minimum:
        raise LoopError(f"The take's middle ({first}..{last}) holds no whole number of {stride}-frame strides of at "
                        f"least {minimum} frames; shorten the crossfade or use a longer take")
    middle = (first + last) / 2
    best = None
    for start in range(first, last + 1):
        for e in range(start + strides * stride - search, start + strides * stride + search + 1):
            if e > last or e - start < minimum or e > take_last:
                continue
            before, after = idle_loop.crossfade_spans(take_last, start, e, width)
            cost = idle_loop.seam_cost(local, start, e, before, after)
            key = (round(cost, 6), abs(e - start - strides * stride), abs((start + e) / 2 - middle))
            if best is None or key < best[0]:
                best = (key, start, e)
    if best is None:
        raise LoopError(f"No {strides}-stride range fits the take's middle ({first}..{last})")
    return best[1], best[2], strides


# The plan.

@dataclass
class GaitLoopPlan:
    start: int
    end: int
    before: int
    after: int
    travel: Travel
    carrier: list[Pose] = field(default_factory=list)
    channels: dict[idle_loop.Channel, list[Value]] = field(default_factory=dict)

    @property
    def period(self) -> int:
        return self.end - self.start

    def summary(self, local: Sequence[Sequence[Vector]], looped_local: Sequence[Sequence[Vector]]) -> dict:
        """Seam figures on travel-removed joints: the source's own gap and steps against the loop's wrap."""
        wrap = list(looped_local[-3:-1]) + list(looped_local[:3])
        return {
            "start": self.start,
            "end": self.end,
            "crossfade_before": self.before,
            "crossfade_after": self.after,
            "travel_m": round(self.travel.distance, 6),
            "yaw_radians": round(self.travel.yaw, 6),
            "seam_gap_m": max((idle_loop._distance(p, q) for p, q in zip(local[self.end], local[self.start])),
                              default=0.0),
            "take_largest_step_m": idle_loop.largest_step(local),
            "wrap_largest_step_m": idle_loop.largest_step(wrap),
        }


def _correction(original: Value, looped: Value, prop: str) -> float:
    if prop == ROTATION:
        return idle_loop.rotation_angle(original, looped)
    return idle_loop._distance(original, looped)


def plan_gait_loop(role: str, channels: dict[idle_loop.Channel, Sequence[Value]], carrier_name: str,
                   carrier: Sequence[Pose], start: int, end: int, width: int = WIDTH) -> GaitLoopPlan:
    """Loop every channel and the carrier over ``start..end``, refusing seams that need too much correction.

    ``channels`` maps ``(bone, property)`` to per-frame local values and must not hold the carrier's location or
    rotation, which come from ``carrier``'s world poses instead.
    """
    require_gait_role(role)
    if width < 3:
        raise LoopError("The crossfade window needs at least 3 frames.")
    if not 0 <= start < end < len(carrier):
        raise LoopError(f"The range {start}..{end} lies outside the take's {len(carrier)} frames.")
    if end - start < idle_loop.minimum_length(width):
        raise LoopError(f"A loop needs at least {idle_loop.minimum_length(width)} frames with a {width}-frame window.")
    for bone, prop in channels:
        if prop not in PROPERTIES:
            raise LoopError(f'Unsupported channel "{prop}" on "{bone}".')
        if bone == carrier_name and prop in (LOCATION, ROTATION):
            raise LoopError(f'The carrier "{bone}" {prop} must come from its world poses.')

    before, after = idle_loop.crossfade_spans(len(carrier) - 1, start, end, width)
    travel = estimate_travel(carrier, start, end, before, after)
    if travel.distance < MIN_TRAVEL:
        raise LoopError(f"The range travels only {travel.distance:.3f} m; a walk loop must move the character.")
    if abs(travel.yaw) > MAX_YAW:
        raise LoopError(f"The range turns by {math.degrees(travel.yaw):.0f} degrees; "
                        "a walk loop must keep its heading.")

    plan = GaitLoopPlan(start, end, before, after, travel)
    plan.carrier = loop_carrier(carrier, start, end, before, after, travel)
    for i, (location, rotation) in enumerate(plan.carrier[:-1]):
        original = carrier[start + i]
        if idle_loop._distance(original[0], location) > CARRIER_LIMITS[LOCATION]:
            raise LoopError(f'The seam needs too much travel correction on "{carrier_name}" at frame {start + i}.')
        if idle_loop.rotation_angle(original[1], rotation) > CARRIER_LIMITS[ROTATION]:
            raise LoopError(f'The seam needs too much rotation correction on "{carrier_name}" at frame {start + i}.')

    for (bone, prop), samples in channels.items():
        looped = idle_loop.loop_channel(samples, start, end, before, after, prop == ROTATION)
        worst = max(_correction(samples[start + i], value, prop) for i, value in enumerate(looped[:-1]))
        if worst > LIMITS[prop]:
            raise LoopError(f'The seam needs too much {prop} correction on "{bone}".')
        plan.channels[(bone, prop)] = looped
    return plan
