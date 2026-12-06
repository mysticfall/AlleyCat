"""Category plug-in contract and the registered categories.

A category declares its roles and the body types they need, the measurement record each role carries once a take is
approved, how Godot presents the kept Animation (looping or not), its variant metadata fields, and its generation
recipe templates. New categories register here; nothing outside a category's module branches on its name.
"""
from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any, Callable, Iterable

GAIT_CYCLE = "gait_cycle"
TURN_REFERENCE = "turn_reference"
IDLE_LOOP = "idle_loop"


@dataclass(frozen=True)
class Problem:
    """A category-level validation problem relative to the record it checks."""

    path: str
    message: str


@dataclass(frozen=True)
class Role:
    """A required part of a variant."""

    id: str
    label: str
    measurement: str
    loops: bool
    """Godot loop mode of the kept Animation. Presentation only: repetition comes from the measurement record."""


@dataclass(frozen=True)
class Recipe:
    """A starting point for generating one role, edited by the author before a run."""

    prompt: str
    duration: float
    constraints: Callable[[float], list[dict[str, Any]]] | None = None
    """Builds a Kimodo constraint list for a run of the given duration in seconds, or ``None`` for an
    unconstrained run."""


@dataclass(frozen=True)
class Category:
    name: str
    label: str
    roles: tuple[Role, ...]
    metadata_fields: tuple[str, ...] = ()
    recipes: dict[str, Recipe] = field(default_factory=dict)

    @property
    def role_ids(self) -> tuple[str, ...]:
        return tuple(role.id for role in self.roles)

    def role(self, role_id: str) -> Role:
        return next(role for role in self.roles if role.id == role_id)

    def validate_metadata(self, metadata: dict[str, Any]) -> Iterable[Problem]:
        return ()

    def validate_measurements(self, role: Role, take) -> Iterable[Problem]:
        """Check a take's measurement record. Approved takes must carry the role's record."""
        measurements = take.measurements
        for name in measurements:
            if name != role.measurement:
                yield Problem(name, f'is not the {role.id} measurement "{role.measurement}"')
        if role.measurement not in measurements:
            if take.approval == "approved":
                yield Problem(role.measurement, "an approved take needs its measurement record")
            return
        record = measurements[role.measurement]
        checker = MEASUREMENT_CHECKS[role.measurement]
        for problem in checker(record, take):
            yield Problem(f"{role.measurement}.{problem.path}" if problem.path else role.measurement,
                          problem.message)


# --- Measurement records ---------------------------------------------------------------------------------------------


def _number(value: Any) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def _vector(value: Any) -> bool:
    return isinstance(value, list) and len(value) == 3 and all(_number(v) for v in value)


def _fields(record: Any, required: tuple[str, ...]) -> list[Problem]:
    if not isinstance(record, dict):
        return [Problem("", "must be an object")]
    problems = [Problem(name, "unknown field") for name in record if name not in required]
    problems += [Problem(name, "missing field") for name in required if name not in record]
    return problems


GAIT_FIELDS = ("period", "travel", "facing_radians", "speed", "direction")


def check_gait_cycle(record: Any, take) -> list[Problem]:
    """One complete cycle: period equals the range length; travel and facing run start to excluded end."""
    problems = _fields(record, GAIT_FIELDS)
    if problems:
        return problems
    if take.range is not None and record["period"] != take.range[1] - take.range[0]:
        problems.append(Problem("period", "must equal the length of the take's range"))
    for name in ("travel", "direction"):
        if not _vector(record[name]):
            problems.append(Problem(name, "must be an [x, y, z] vector"))
    for name in ("facing_radians", "speed"):
        if not _number(record[name]):
            problems.append(Problem(name, "must be a number"))
    if _number(record["speed"]) and record["speed"] < 0:
        problems.append(Problem("speed", "must not be negative"))
    return problems


TURN_FIELDS = ("signed_span_radians", "duration_seconds", "angular_rate_radians_per_second", "feet", "conventions")
FOOT_FIELDS = ("foot", "lift", "toe", "recovery")
LANDMARK_FIELDS = ("frame", "phase", "progress_radians")
CONVENTION_FIELDS = ("facing", "sign", "lift_measurement")


def check_turn_reference(record: Any, take) -> list[Problem]:
    """One turn episode with each foot's lift, toe and recovery landmarks."""
    problems = _fields(record, TURN_FIELDS)
    if problems:
        return problems
    for name in ("signed_span_radians", "duration_seconds", "angular_rate_radians_per_second"):
        if not _number(record[name]):
            problems.append(Problem(name, "must be a number"))
    expected = {"left_turn": 1, "right_turn": -1}.get(take.role)
    span = record["signed_span_radians"]
    if expected and _number(span) and span * expected <= 0:
        problems.append(Problem("signed_span_radians", f"has the wrong sign for {take.role}"))
    feet = record["feet"]
    if not (isinstance(feet, list) and len(feet) == 2):
        problems.append(Problem("feet", "must list both feet"))
    else:
        names = []
        for index, foot in enumerate(feet):
            for problem in _fields(foot, FOOT_FIELDS):
                problems.append(Problem(f"feet[{index}].{problem.path}", problem.message))
            if not isinstance(foot, dict) or any(name not in foot for name in FOOT_FIELDS):
                continue
            names.append(foot["foot"])
            for landmark in ("lift", "toe", "recovery"):
                path = f"feet[{index}].{landmark}"
                for problem in _fields(foot[landmark], LANDMARK_FIELDS):
                    problems.append(Problem(f"{path}.{problem.path}", problem.message))
                value = foot[landmark]
                if isinstance(value, dict) and isinstance(value.get("frame"), int) and take.range is not None:
                    if not take.range[0] <= value["frame"] < take.range[1]:
                        problems.append(Problem(f"{path}.frame", "lies outside the take's range"))
        if sorted(names) != ["LeftFoot", "RightFoot"]:
            problems.append(Problem("feet", "must cover LeftFoot and RightFoot once each"))
    for problem in _fields(record["conventions"], CONVENTION_FIELDS):
        problems.append(Problem(f"conventions.{problem.path}", problem.message))
    return problems


def check_idle_loop(record: Any, take) -> list[Problem]:
    """The range is the whole prepared loop; nothing else is recorded."""
    return _fields(record, ())


MEASUREMENT_CHECKS = {GAIT_CYCLE: check_gait_cycle, TURN_REFERENCE: check_turn_reference, IDLE_LOOP: check_idle_loop}


# --- Registry --------------------------------------------------------------------------------------------------------

_REGISTRY: dict[str, Category] = {}


def register(category: Category) -> Category:
    if category.name in _REGISTRY:
        raise ValueError(f'Category "{category.name}" is already registered')
    _REGISTRY[category.name] = category
    return category


def get(name: Any) -> Category | None:
    return _REGISTRY.get(name) if isinstance(name, str) else None


def require(name: str) -> Category:
    category = get(name)
    if category is None:
        raise KeyError(f'Unknown animation category "{name}"')
    return category


def all_categories() -> tuple[Category, ...]:
    return tuple(_REGISTRY.values())


def _register_builtin() -> None:
    from . import idle, locomotion  # noqa: F401  (registration side effect)


_register_builtin()
