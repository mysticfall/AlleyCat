"""Animation project manifest: parsing, validation and canonical serialisation.

The manifest is the text half of an animation project (see `specs/tooling/animation-authoring/project-format.md`).
This module never imports Blender. Validation collects every problem it finds and raises one `ManifestError`
listing them, each naming the offending field by its path, for example `takes[2].range`.
"""
from __future__ import annotations

import json
import re
from dataclasses import dataclass, field
from typing import Any, Iterable

from . import categories

SCHEMA = "animation_project_v1"
ID_PATTERN = re.compile(r"[a-z][a-z0-9_]*")
TAG_PATTERN = re.compile(r"[a-z][a-z0-9_-]*")
BODIES = ("female", "male")
BOTH = "both"
BODY_KEYS = (*BODIES, BOTH)
APPROVALS = ("candidate", "approved", "rejected")
PROVENANCE_FIELDS = {
    "generated": ("kind", "prompt", "seed", "durations", "constraints", "model", "diffusion_steps", "sample"),
    "imported": ("kind", "file", "action"),
    "derived": ("kind", "take", "range", "operation"),
    "authored": ("kind", "range", "take"),
}
OPTIONAL_PROVENANCE_FIELDS = {"authored": ("take",), "generated": ("constraints",)}
TOP_FIELDS = ("schema", "variants", "takes")
VARIANT_FIELDS = ("category", "id", "tags", "description", "roles")
TAKE_FIELDS = ("id", "category", "role", "body", "provenance", "frames", "range", "approval", "measurements")
FRAME_FIELDS = ("count", "rate")


@dataclass(frozen=True)
class Issue:
    """One validation problem, located by a field path such as ``variants[0].roles.loop.both``."""

    path: str
    message: str

    def __str__(self) -> str:
        return f"{self.path}: {self.message}" if self.path else self.message


class ManifestError(ValueError):
    """Raised with every problem found in a manifest."""

    def __init__(self, issues: Iterable[Issue], owner: str = "") -> None:
        self.issues = tuple(issues)
        self.owner = owner
        prefix = f"Animation project of {owner}: " if owner else "Animation project: "
        super().__init__(prefix + "; ".join(str(issue) for issue in self.issues))


@dataclass
class Variant:
    category: str
    id: str
    tags: list[str]
    description: str
    roles: dict[str, dict[str, str]]
    metadata: dict[str, Any] = field(default_factory=dict)

    @property
    def key(self) -> tuple[str, str]:
        return self.category, self.id


@dataclass
class Take:
    id: str
    category: str
    role: str
    body: str
    provenance: dict[str, Any]
    frames: dict[str, int]
    range: list[int] | None = None
    approval: str = "candidate"
    measurements: dict[str, Any] = field(default_factory=dict)

    @property
    def action(self) -> str:
        return action_name(self.id)


@dataclass
class Manifest:
    variants: list[Variant] = field(default_factory=list)
    takes: list[Take] = field(default_factory=list)

    def take(self, take_id: str) -> Take | None:
        return next((take for take in self.takes if take.id == take_id), None)

    def variant(self, category: str, variant_id: str) -> Variant | None:
        return next((v for v in self.variants if v.key == (category, variant_id)), None)


def action_name(take_id: str) -> str:
    """The Blender Action name of a take."""
    return f"take.{take_id}"


GODOT_LOOP_SUFFIXES = ("loop_mode", "loop", "cycle")


def reserved_take_id(take_id: str) -> bool:
    """Whether Godot would rename the take's Animation because its id ends with a reserved looping suffix."""
    return godot_animation_name(take_id) != f"take_{take_id}"


def godot_animation_name(take_id: str) -> str:
    """The Animation name Godot's scene import gives a take's Action.

    Like Godot's ``ResourceImporterScene``, the dot becomes an underscore and a trailing ``_loop``, ``_cycle`` or
    ``_loop_mode`` (after trailing digits and underscores) is removed, so ``walk_loop`` and ``walk`` would collide.
    """
    name = f"take_{take_id}"
    for suffix in GODOT_LOOP_SUFFIXES:
        stem = name.rstrip("0123456789_ ")
        ending = name[len(stem):]
        for separator in ("_", "-"):
            if stem.lower().endswith(separator + suffix):
                name = stem[:-len(suffix) - 1] + ending
                break
    return name


def take_id_of(action: str) -> str | None:
    """The take id an Action name refers to, or ``None`` when it is not a take Action."""
    if not action.startswith("take."):
        return None
    take_id = action[len("take."):]
    return take_id if ID_PATTERN.fullmatch(take_id) else None


# --- Parsing ---------------------------------------------------------------------------------------------------------


def _reject_duplicates(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    result: dict[str, Any] = {}
    for key, value in pairs:
        if key in result:
            raise ManifestError([Issue("", f'repeated field "{key}"')])
        result[key] = value
    return result


def loads(text: str, owner: str = "") -> Manifest:
    """Parse and validate manifest text."""
    try:
        data = json.loads(text, object_pairs_hook=_reject_duplicates)
    except ManifestError as error:
        raise ManifestError(error.issues, owner) from None
    except json.JSONDecodeError as error:
        raise ManifestError([Issue("", f"invalid JSON: {error}")], owner) from None
    return from_data(data, owner)


def load(path, owner: str = "") -> Manifest:
    with open(path, encoding="utf-8") as stream:
        return loads(stream.read(), owner)


def from_data(data: Any, owner: str = "") -> Manifest:
    """Build a manifest from decoded JSON, validating it completely."""
    issues: list[Issue] = []
    manifest = _parse(data, issues)
    if not issues:
        issues.extend(validate(manifest))
    if issues:
        raise ManifestError(issues, owner)
    return manifest


def _check_fields(record: Any, path: str, required: Iterable[str], issues: list[Issue],
                  optional: Iterable[str] = ()) -> bool:
    if not isinstance(record, dict):
        issues.append(Issue(path, "must be an object"))
        return False
    required, optional = tuple(required), tuple(optional)
    for name in record:
        if name not in required and name not in optional:
            issues.append(Issue(_join(path, name), "unknown field"))
    ok = True
    for name in required:
        if name not in record:
            issues.append(Issue(_join(path, name), "missing field"))
            ok = False
    return ok


def _join(path: str, name: str) -> str:
    return f"{path}.{name}" if path else name


def parse(data: Any) -> tuple[Manifest, list[Issue]]:
    """Read decoded JSON without validating it, returning the model and any structural problems.

    Editors use this for work in progress, which may be invalid until the author finishes it.
    """
    issues: list[Issue] = []
    return _parse(data, issues), issues


def _parse(data: Any, issues: list[Issue]) -> Manifest:
    manifest = Manifest()
    if not _check_fields(data, "", TOP_FIELDS, issues):
        return manifest
    if data["schema"] != SCHEMA:
        issues.append(Issue("schema", f'must be "{SCHEMA}"'))
    for name in ("variants", "takes"):
        if not isinstance(data[name], list):
            issues.append(Issue(name, "must be an array"))
    if issues:
        return manifest
    for index, record in enumerate(data["variants"]):
        variant = _parse_variant(record, f"variants[{index}]", issues)
        if variant is not None:
            manifest.variants.append(variant)
    for index, record in enumerate(data["takes"]):
        take = _parse_take(record, f"takes[{index}]", issues)
        if take is not None:
            manifest.takes.append(take)
    return manifest


def _parse_variant(record: Any, path: str, issues: list[Issue]) -> Variant | None:
    category = categories.get(record.get("category")) if isinstance(record, dict) else None
    extra = category.metadata_fields if category else ()
    if not _check_fields(record, path, VARIANT_FIELDS, issues, extra):
        return None
    return Variant(category=record["category"], id=record["id"], tags=record["tags"],
                   description=record["description"], roles=record["roles"],
                   metadata={name: record[name] for name in extra if name in record})


def _parse_take(record: Any, path: str, issues: list[Issue]) -> Take | None:
    if not _check_fields(record, path, TAKE_FIELDS, issues):
        return None
    return Take(id=record["id"], category=record["category"], role=record["role"], body=record["body"],
                provenance=record["provenance"], frames=record["frames"], range=record["range"],
                approval=record["approval"], measurements=record["measurements"])


# --- Validation ------------------------------------------------------------------------------------------------------


def _is_int(value: Any) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def _is_number(value: Any) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def _check_range(value: Any, path: str, issues: list[Issue], count: int | None = None) -> bool:
    if not (isinstance(value, list) and len(value) == 2 and all(_is_int(v) for v in value)):
        issues.append(Issue(path, "must be [start, end] frame integers"))
        return False
    start, end = value
    if not 0 <= start < end:
        issues.append(Issue(path, "needs 0 <= start < end"))
        return False
    if count is not None and end > count:
        issues.append(Issue(path, f"ends after the Action's {count} frames"))
        return False
    return True


def validate(manifest: Manifest) -> list[Issue]:
    """Return every problem in a manifest model; an empty list means it is valid."""
    issues: list[Issue] = []
    takes: dict[str, Take] = {}
    for index, take in enumerate(manifest.takes):
        _validate_take(take, f"takes[{index}]", issues)
        if take.id in takes:
            issues.append(Issue(f"takes[{index}].id", f'repeats take "{take.id}"'))
        if reserved_take_id(take.id):
            issues.append(Issue(f"takes[{index}].id", "ends with a suffix Godot reserves for looping (_loop, _cycle, "
                                "_loop_mode); looping follows the take's role, so rename the take"))
        takes[take.id] = take
    seen: set[tuple[str, str]] = set()
    for index, variant in enumerate(manifest.variants):
        path = f"variants[{index}]"
        _validate_variant(variant, path, takes, issues)
        if variant.key in seen:
            issues.append(Issue(f"{path}.id", f'repeats {variant.category} variant "{variant.id}"'))
        seen.add(variant.key)
    return issues


def _validate_variant(variant: Variant, path: str, takes: dict[str, Take], issues: list[Issue]) -> None:
    category = categories.get(variant.category)
    if category is None:
        issues.append(Issue(f"{path}.category", f'unknown category "{variant.category}"'))
    if not (isinstance(variant.id, str) and ID_PATTERN.fullmatch(variant.id)):
        issues.append(Issue(f"{path}.id", f"must match {ID_PATTERN.pattern}"))
    elif variant.id.rsplit("_", 1)[-1] in BODY_KEYS and "_" in variant.id:
        issues.append(Issue(f"{path}.id", "must not name a body type; use per-body takes instead"))
    if not (isinstance(variant.tags, list) and variant.tags):
        issues.append(Issue(f"{path}.tags", "must be a non-empty array"))
    else:
        for position, tag in enumerate(variant.tags):
            if not (isinstance(tag, str) and TAG_PATTERN.fullmatch(tag)):
                issues.append(Issue(f"{path}.tags[{position}]", f"must match {TAG_PATTERN.pattern}"))
    if not (isinstance(variant.description, str) and variant.description.strip()):
        issues.append(Issue(f"{path}.description", "must be non-empty text"))
    if not isinstance(variant.roles, dict):
        issues.append(Issue(f"{path}.roles", "must be an object"))
        return
    if category is not None:
        for role in variant.roles:
            if role not in category.role_ids:
                issues.append(Issue(f"{path}.roles.{role}", f'is not a {category.name} role'))
        for issue in category.validate_metadata(variant.metadata):
            issues.append(Issue(_join(path, issue.path), issue.message))
    for role, bodies in variant.roles.items():
        role_path = f"{path}.roles.{role}"
        if not (isinstance(bodies, dict) and bodies):
            issues.append(Issue(role_path, "must be a non-empty body map"))
            continue
        if BOTH in bodies and len(bodies) > 1:
            issues.append(Issue(role_path, '"both" excludes other body keys'))
        for body, take_id in bodies.items():
            body_path = f"{role_path}.{body}"
            if body not in BODY_KEYS:
                issues.append(Issue(body_path, f"body must be one of {', '.join(BODY_KEYS)}"))
                continue
            take = takes.get(take_id) if isinstance(take_id, str) else None
            if take is None:
                issues.append(Issue(body_path, f'refers to missing take "{take_id}"'))
            elif (take.category, take.role, take.body) != (variant.category, role, body):
                issues.append(Issue(body_path, f'take "{take_id}" is a {take.category}/{take.role} take for '
                                               f'"{take.body}", not {variant.category}/{role} for "{body}"'))


def _validate_take(take: Take, path: str, issues: list[Issue]) -> None:
    if not (isinstance(take.id, str) and ID_PATTERN.fullmatch(take.id)):
        issues.append(Issue(f"{path}.id", f"must match {ID_PATTERN.pattern}"))
    category = categories.get(take.category)
    if category is None:
        issues.append(Issue(f"{path}.category", f'unknown category "{take.category}"'))
    elif take.role not in category.role_ids:
        issues.append(Issue(f"{path}.role", f'is not a {category.name} role'))
    if take.body not in BODY_KEYS:
        issues.append(Issue(f"{path}.body", f"must be one of {', '.join(BODY_KEYS)}"))
    if take.approval not in APPROVALS:
        issues.append(Issue(f"{path}.approval", f"must be one of {', '.join(APPROVALS)}"))
    _validate_provenance(take.provenance, f"{path}.provenance", issues)
    count = None
    if _check_fields(take.frames, f"{path}.frames", FRAME_FIELDS, issues):
        if _is_int(take.frames["count"]) and take.frames["count"] > 0:
            count = take.frames["count"]
        else:
            issues.append(Issue(f"{path}.frames.count", "must be a positive integer"))
        if not (_is_number(take.frames["rate"]) and take.frames["rate"] > 0):
            issues.append(Issue(f"{path}.frames.rate", "must be a positive number"))
    if take.range is not None:
        _check_range(take.range, f"{path}.range", issues, count)
    elif take.approval == "approved":
        issues.append(Issue(f"{path}.range", "an approved take needs a range"))
    if not isinstance(take.measurements, dict):
        issues.append(Issue(f"{path}.measurements", "must be an object"))
    elif category is not None and take.role in category.role_ids:
        role = category.role(take.role)
        for issue in category.validate_measurements(role, take):
            issues.append(Issue(_join(f"{path}.measurements", issue.path), issue.message))


def _validate_provenance(provenance: Any, path: str, issues: list[Issue]) -> None:
    if not isinstance(provenance, dict):
        issues.append(Issue(path, "must be an object"))
        return
    kind = provenance.get("kind")
    if kind not in PROVENANCE_FIELDS:
        issues.append(Issue(f"{path}.kind", f"must be one of {', '.join(PROVENANCE_FIELDS)}"))
        return
    optional = OPTIONAL_PROVENANCE_FIELDS.get(kind, ())
    required = [name for name in PROVENANCE_FIELDS[kind] if name not in optional]
    if not _check_fields(provenance, path, required, issues, optional):
        return
    if kind == "generated":
        if not (isinstance(provenance["prompt"], str) and provenance["prompt"].strip()):
            issues.append(Issue(f"{path}.prompt", "must be non-empty text"))
        for name in ("seed", "diffusion_steps", "sample"):
            if not (_is_int(provenance[name]) and provenance[name] >= 0):
                issues.append(Issue(f"{path}.{name}", "must be a non-negative integer"))
        durations = provenance["durations"]
        if not (isinstance(durations, list) and durations and all(_is_number(d) and d > 0 for d in durations)):
            issues.append(Issue(f"{path}.durations", "must be a non-empty array of positive seconds"))
        if not (isinstance(provenance["model"], str) and provenance["model"]):
            issues.append(Issue(f"{path}.model", "must be non-empty text"))
        if "constraints" in provenance and not isinstance(provenance["constraints"], list):
            issues.append(Issue(f"{path}.constraints", "must be a Kimodo constraint list"))
    elif kind == "imported":
        for name in ("file", "action"):
            if not (isinstance(provenance[name], str) and provenance[name]):
                issues.append(Issue(f"{path}.{name}", "must be non-empty text"))
    elif kind == "derived":
        if not (isinstance(provenance["take"], str) and ID_PATTERN.fullmatch(provenance["take"])):
            issues.append(Issue(f"{path}.take", "must be a take id"))
        _check_range(provenance["range"], f"{path}.range", issues)
        if not (isinstance(provenance["operation"], str) and provenance["operation"]):
            issues.append(Issue(f"{path}.operation", "must be non-empty text"))
    elif kind == "authored":
        _check_range(provenance["range"], f"{path}.range", issues)
        if "take" in provenance and not (
                isinstance(provenance["take"], str) and ID_PATTERN.fullmatch(provenance["take"])):
            issues.append(Issue(f"{path}.take", "must be a take id"))


# --- Usability -------------------------------------------------------------------------------------------------------


def usable_take(manifest: Manifest, variant: Variant, role: str, body: str) -> Take | None:
    """The approved take a variant uses for one role and body type (``female`` or ``male``), if any."""
    bodies = variant.roles.get(role, {})
    take_id = bodies.get(BOTH, bodies.get(body))
    take = manifest.take(take_id) if take_id else None
    if take is None or take.approval != "approved" or take.range is None:
        return None
    if (take.category, take.role) != (variant.category, role):
        return None
    if take.body not in (BOTH, body) or take.range[1] > take.frames["count"]:
        return None
    return take


def supported_bodies(manifest: Manifest, variant: Variant) -> tuple[str, ...]:
    """Body types for which every role of the variant's category has a usable take."""
    category = categories.require(variant.category)
    return tuple(body for body in BODIES
                 if all(usable_take(manifest, variant, role, body) for role in category.role_ids))


# --- Serialisation ---------------------------------------------------------------------------------------------------


def to_data(manifest: Manifest) -> dict[str, Any]:
    """Decoded JSON in canonical key order."""
    variants = []
    for variant in manifest.variants:
        category = categories.get(variant.category)
        record = {"category": variant.category, "id": variant.id, "tags": list(variant.tags),
                  "description": variant.description,
                  "roles": {role: _ordered_bodies(bodies) for role, bodies in _ordered_roles(variant, category)}}
        for name in category.metadata_fields if category else ():
            if name in variant.metadata:
                record[name] = variant.metadata[name]
        variants.append(record)
    takes = []
    for take in manifest.takes:
        kind = take.provenance.get("kind")
        order = PROVENANCE_FIELDS.get(kind, tuple(take.provenance))
        provenance = {name: take.provenance[name] for name in order if name in take.provenance}
        takes.append({"id": take.id, "category": take.category, "role": take.role, "body": take.body,
                      "provenance": provenance,
                      "frames": {"count": take.frames["count"], "rate": take.frames["rate"]},
                      "range": list(take.range) if take.range is not None else None,
                      "approval": take.approval, "measurements": take.measurements})
    return {"schema": SCHEMA, "variants": variants, "takes": takes}


def _ordered_roles(variant: Variant, category) -> list[tuple[str, dict[str, str]]]:
    order = category.role_ids if category else ()
    return sorted(variant.roles.items(), key=lambda item: (order.index(item[0]) if item[0] in order else len(order),
                                                           item[0]))


def _ordered_bodies(bodies: dict[str, str]) -> dict[str, str]:
    return {body: bodies[body] for body in BODY_KEYS if body in bodies}


def dumps(manifest: Manifest) -> str:
    """Canonical manifest text: validated, two-space indented, with a trailing newline."""
    issues = validate(manifest)
    if issues:
        raise ManifestError(issues)
    return json.dumps(to_data(manifest), indent=2, ensure_ascii=False) + "\n"
