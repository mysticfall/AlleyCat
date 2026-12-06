"""Locomotion measurements on sampled motion: gait cycles and stationary-turn references.

Every function works on joint positions sampled once per frame in the canonical SOMA frame: +Y up, the character
initially facing +Z, its left along +X. Frames are 0-based sample indices of the take, and ranges are
``[start, end)`` like a take's range. Nothing here needs Blender; the extension samples the take and converts its
Z-up world positions with :func:`from_blender`.
"""

from __future__ import annotations

import math
from dataclasses import dataclass

FPS = 30
HIPS = "Hips"
LEFT_LEG = "LeftLeg"
RIGHT_LEG = "RightLeg"
FEET = ("LeftFoot", "RightFoot")
TOES = {"LeftFoot": "LeftToeBase", "RightFoot": "RightToeBase"}
REQUIRED = (HIPS, LEFT_LEG, RIGHT_LEG, *FEET, *TOES.values())

MIN_PERIOD = 20
MAX_PERIOD = 60
MARGIN_SECONDS = 1.5
RECOVERY_WINDOW = 4
TURN_RATE = 0.25
TURN_GAP = 10
TURN_MIN_SPAN = math.radians(30.0)
FOOT_SPEED = 0.15
TURN_PAD = 20

FACING_CONVENTION = ("Facing is the horizontal direction perpendicular to RightLeg->LeftLeg, measured as "
                     "atan2(forward.x, forward.z); +Y up, canonical forward +Z, left positive.")
SIGN_CONVENTION = ("Angular progress is the unwrapped facing change from the range start; positive turns left, "
                   "negative turns right.")
LIFT_MEASUREMENT = ("Foot and toe height is the canonical joint origin +Y, including the source root; it is not "
                    "sole clearance or contact.")


class MeasureError(ValueError):
    pass


@dataclass
class Motion:
    """Joint positions per frame, ``rows[frame][index]`` ordered like ``names``."""

    names: list[str]
    rows: list[list[tuple[float, float, float]]]
    fps: int = FPS

    def __post_init__(self) -> None:
        missing = [name for name in REQUIRED if name not in self.names]
        if missing:
            raise MeasureError(f"The motion lacks the joints {', '.join(missing)}")
        self._index = {name: index for index, name in enumerate(self.names)}

    def __len__(self) -> int:
        return len(self.rows)

    def joint(self, frame: int, name: str) -> tuple[float, float, float]:
        return self.rows[frame][self._index[name]]


def from_blender(point) -> tuple[float, float, float]:
    """Convert a Blender world position (Z up, character facing -Y) to the canonical frame."""
    x, y, z = point
    return (x, z, -y)


def heading(motion: Motion, frame: int) -> float:
    left = _sub(motion.joint(frame, LEFT_LEG), motion.joint(frame, RIGHT_LEG))
    # forward = left x up, with up = +Y
    forward_x, forward_z = -left[2], left[0]
    return math.atan2(forward_x, forward_z)


def progression(motion: Motion, start: int, end: int) -> list[float]:
    """Unwrapped facing change from ``start`` for frames ``start..end`` inclusive."""
    values = [0.0]
    previous = heading(motion, start)
    for frame in range(start + 1, end + 1):
        current = heading(motion, frame)
        values.append(values[-1] + math.remainder(current - previous, math.tau))
        previous = current
    return values


def _sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def _rotate(vector, yaw: float):
    """Rotate a canonical vector by ``-yaw`` about +Y, into the frame of a character facing ``yaw``."""
    c, s = math.cos(yaw), math.sin(yaw)
    x, y, z = vector
    return (c * x - s * z, y, s * x + c * z)


def _check_range(motion: Motion, start: int, end: int, minimum: int) -> None:
    if not 0 <= start < end < len(motion):
        raise MeasureError(f"The range [{start}, {end}) must lie inside the take's {len(motion)} frames "
                           "with one frame after it")
    if end - start < minimum:
        raise MeasureError(f"The range [{start}, {end}) is shorter than {minimum} frames")


def _local(motion: Motion, frame: int) -> list[tuple[float, float, float]]:
    """Joints relative to the hips' floor point, in the character's own facing frame."""
    hips = motion.joint(frame, HIPS)
    origin = (hips[0], 0.0, hips[2])
    yaw = heading(motion, frame)
    return [_rotate(_sub(point, origin), yaw) for point in motion.rows[frame]]


def _pose_distance(a, b) -> float:
    return sum(math.dist(p, q) for p, q in zip(a, b)) / len(a)


def find_gait_cycle(motion: Motion, min_period: int = MIN_PERIOD, max_period: int = MAX_PERIOD,
                    margin: int | None = None) -> tuple[int, int]:
    """Propose the best repeating cycle away from the take's ends, as a ``[start, end)`` range."""
    if margin is None:
        margin = round(MARGIN_SECONDS * motion.fps)
    count = len(motion)
    first, last = margin, count - 1 - margin
    # A window too short for the longest period would force a short partial cycle; give up the margins instead.
    if last - first < max_period:
        first, last = 0, count - 1
    if last - first < min_period:
        raise MeasureError(f"The take is too short for a gait cycle of {min_period} frames")
    local = [_local(motion, frame) for frame in range(count)]
    middle = (first + last) / 2
    best = None
    for period in range(min_period, min(max_period, last - first) + 1):
        for start in range(first, last - period + 1):
            cost = _pose_distance(local[start], local[start + period])
            # Prefer cycles near the middle of the take when costs tie.
            key = (round(cost, 4), abs(start + period / 2 - middle))
            if best is None or key < best[0]:
                best = (key, start, start + period)
    return best[1], best[2]


def measure_gait_cycle(motion: Motion, start: int, end: int) -> dict:
    """Measure one cycle ``[start, end)``: travel and facing from start to the excluded end."""
    _check_range(motion, start, end, 4)
    yaw = heading(motion, start)
    travel = _rotate(_sub(motion.joint(end, HIPS), motion.joint(start, HIPS)), yaw)
    period = end - start
    horizontal = math.hypot(travel[0], travel[2])
    direction = [travel[0] / horizontal, 0.0, travel[2] / horizontal] if horizontal > 1e-6 else [0.0, 0.0, 0.0]
    return {
        "period": period,
        "travel": [round(value, 6) for value in travel],
        "facing_radians": round(progression(motion, start, end)[-1], 6),
        "speed": round(horizontal / (period / motion.fps), 6),
        "direction": [round(value, 6) for value in direction],
    }


def _foot_speed(motion: Motion, frame: int) -> float:
    if frame <= 0:
        return 0.0
    return max(math.dist(motion.joint(frame, foot), motion.joint(frame - 1, foot)) for foot in FEET) * motion.fps


def find_turn_episode(motion: Motion, sign: int) -> tuple[int, int]:
    """Propose the turn episode nearest the take's middle that turns in ``sign``'s direction."""
    count = len(motion)
    progress = progression(motion, 0, count - 1)
    rate = [0.0] + [(progress[f] - progress[f - 1]) * motion.fps for f in range(1, count)]
    smooth = [sum(rate[max(0, f - 2):f + 3]) / len(rate[max(0, f - 2):f + 3]) for f in range(count)]
    episodes: list[list[int]] = []
    for frame, value in enumerate(smooth):
        if value * sign > TURN_RATE:
            if episodes and frame - episodes[-1][1] <= TURN_GAP:
                episodes[-1][1] = frame
            else:
                episodes.append([frame, frame])
    candidates = [(a, b) for a, b in episodes if (progress[b] - progress[a]) * sign >= TURN_MIN_SPAN]
    if not candidates:
        raise MeasureError("The take holds no turn in the role's direction")
    middle = (count - 1) / 2
    a, b = min(candidates, key=lambda episode: abs((episode[0] + episode[1]) / 2 - middle))
    # Include the steps that start and settle the turn while the feet still move.
    start, end = a, b + 1
    while start > max(0, a - TURN_PAD) and _foot_speed(motion, start) > FOOT_SPEED:
        start -= 1
    while end < min(count - 1, b + 1 + TURN_PAD) and _foot_speed(motion, end) > FOOT_SPEED:
        end += 1
    return start, min(end, count - 1)


def _landmark(frame: int, start: int, period: int, progress: list[float]) -> dict:
    return {"frame": frame, "phase": round((frame - start) / period, 6),
            "progress_radians": round(progress[frame - start], 6)}


def measure_turn(motion: Motion, start: int, end: int, sign: int) -> dict:
    """Measure the turn episode ``[start, end)``: span, rate and each foot's lift, toe and recovery."""
    _check_range(motion, start, end, RECOVERY_WINDOW + 1)
    period = end - start
    progress = progression(motion, start, end)
    span = progress[-1]
    if span * sign <= 0:
        raise MeasureError("The range turns the wrong way for the role")
    frames = range(start, end)

    def height(frame: int, name: str) -> float:
        return motion.joint(frame, name)[1]

    lifts = {foot: max(frames, key=lambda f, n=foot: height(f, n)) for foot in FEET}
    toes = {foot: max(frames, key=lambda f, n=TOES[foot]: height(f, n)) for foot in FEET}
    order = sorted(FEET, key=lambda foot: lifts[foot])
    if lifts[order[0]] == lifts[order[1]]:
        raise MeasureError("Both feet peak on the same frame")

    def clearance(frame: int) -> float:
        return max(height(frame, foot) for foot in FEET) - height(frame, HIPS)

    feet = []
    for index, foot in enumerate(order):
        incoming = lifts[order[1]] if index == 0 else lifts[order[0]] + period
        window = range(lifts[foot] + 1, min(incoming, end - RECOVERY_WINDOW + 1))
        if not window:
            raise MeasureError(f"{foot} has no recovery before the next lift")
        recovery = min(window, key=clearance)
        feet.append({
            "foot": foot,
            "lift": _landmark(lifts[foot], start, period, progress),
            "toe": _landmark(toes[foot], start, period, progress),
            "recovery": _landmark(recovery, start, period, progress),
        })
    duration = period / motion.fps
    return {
        "signed_span_radians": round(span, 6),
        "duration_seconds": round(duration, 6),
        "angular_rate_radians_per_second": round(span / duration, 6),
        "feet": feet,
        "conventions": {"facing": FACING_CONVENTION, "sign": SIGN_CONVENTION, "lift_measurement": LIFT_MEASUREMENT},
    }
