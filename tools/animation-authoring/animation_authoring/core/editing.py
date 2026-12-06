"""Manifest edits shared by every front end.

Each function changes a `Manifest` model in place and keeps references consistent (a removed take leaves no body-map
entry behind, a ``both`` entry replaces per-body entries). None of them validates: editors show `manifest.validate`
problems and save only a valid project.
"""
from __future__ import annotations

from typing import Any

from . import categories
from .manifest import BODIES, BOTH, BODY_KEYS, ID_PATTERN, Manifest, Take, Variant, reserved_take_id


def take_id_stem(category: str, variant_id: str, role: str, body: str) -> str:
    """The id a take gets from its context: the variant, the role when the category has several, and the body for a
    gendered take, such as ``default``, ``default_male`` or ``default_forward_male``."""
    parts = [variant_id]
    if len(categories.require(category).roles) > 1:
        parts.append(role)
    if body != BOTH:
        parts.append(body)
    return "_".join(parts)


def default_take_id(manifest: Manifest, category: str, variant_id: str, role: str, body: str) -> str:
    """:func:`take_id_stem`, numbered when a take already uses it."""
    return unique_take_id(manifest, take_id_stem(category, variant_id, role, body))


def rename_take(manifest: Manifest, take: Take, new_id: str) -> None:
    """Rename a take, keeping every body-map entry and derived take that refers to it."""
    if not ID_PATTERN.fullmatch(new_id):
        raise ValueError(f'"{new_id}" is not a valid take id (lowercase letters, digits and underscores)')
    if reserved_take_id(new_id):
        raise ValueError(f'"{new_id}" ends with a suffix Godot reserves for looping (_loop, _cycle, _loop_mode); '
                         "looping follows the take's role")
    if new_id == take.id:
        return
    if manifest.take(new_id) is not None:
        raise ValueError(f'A take named "{new_id}" already exists')
    old_id = take.id
    for variant in manifest.variants:
        for entries in variant.roles.values():
            for body, take_id in entries.items():
                if take_id == old_id:
                    entries[body] = new_id
    for other in manifest.takes:
        if other.provenance.get("take") == old_id:
            other.provenance["take"] = new_id
    take.id = new_id


def unique_take_id(manifest: Manifest, stem: str) -> str:
    """A take id based on ``stem`` that no take uses yet, such as ``walk_forward_3``."""
    taken = {take.id for take in manifest.takes}
    if stem not in taken:
        return stem
    number = 2
    while f"{stem}_{number}" in taken:
        number += 1
    return f"{stem}_{number}"


def add_variant(manifest: Manifest, category: str, variant_id: str, tags: list[str], description: str) -> Variant:
    if categories.get(category) is None:
        raise ValueError(f'Unknown animation category "{category}"')
    if manifest.variant(category, variant_id) is not None:
        raise ValueError(f'{category} variant "{variant_id}" already exists')
    variant = Variant(category=category, id=variant_id, tags=list(tags), description=description, roles={})
    manifest.variants.append(variant)
    return variant


def update_variant(manifest: Manifest, variant: Variant, variant_id: str, tags: list[str],
                   description: str) -> None:
    other = manifest.variant(variant.category, variant_id)
    if other is not None and other is not variant:
        raise ValueError(f'{variant.category} variant "{variant_id}" already exists')
    variant.id = variant_id
    variant.tags = list(tags)
    variant.description = description


def remove_variant(manifest: Manifest, variant: Variant) -> None:
    """Remove a variant; its takes stay in the project as unreferenced candidates."""
    manifest.variants.remove(variant)


def assign(variant: Variant, role: str, body: str, take_id: str) -> None:
    """Use a take for one role and body key; ``both`` replaces per-body entries and vice versa."""
    if body not in BODY_KEYS:
        raise ValueError(f'unknown body type "{body}"')
    bodies = variant.roles.setdefault(role, {})
    if body == BOTH:
        bodies.clear()
    else:
        bodies.pop(BOTH, None)
    bodies[body] = take_id


def unassign(variant: Variant, role: str, body: str) -> None:
    bodies = variant.roles.get(role)
    if not bodies:
        return
    bodies.pop(body, None)
    if not bodies:
        del variant.roles[role]


def add_take(manifest: Manifest, take: Take) -> Take:
    if not ID_PATTERN.fullmatch(take.id):
        raise ValueError(f'"{take.id}" is not a valid take id')
    if manifest.take(take.id) is not None:
        raise ValueError(f'take "{take.id}" already exists')
    manifest.takes.append(take)
    return take


def remove_take(manifest: Manifest, take: Take) -> None:
    """Remove a take and every body-map entry that uses it."""
    manifest.takes.remove(take)
    for variant in manifest.variants:
        for role in list(variant.roles):
            for body in [key for key, value in variant.roles[role].items() if value == take.id]:
                unassign(variant, role, body)


def assigned_take_ids(manifest: Manifest) -> set[str]:
    """Ids of takes some variant's body map uses."""
    return {take_id for variant in manifest.variants for entries in variant.roles.values()
            for take_id in entries.values()}


def clearable_takes(manifest: Manifest, category: str, include_assigned: bool = False) -> list[Take]:
    """Takes of a category that a clear removes: by default only those no variant uses."""
    used = set() if include_assigned else assigned_take_ids(manifest)
    return [take for take in manifest.takes if take.category == category and take.id not in used]


def role_takes(manifest: Manifest, variant: Variant, role: str) -> list[tuple[Take, list[str]]]:
    """The takes of a variant's category and role, each with the body-map keys of the variant that use it."""
    entries = variant.roles.get(role, {})
    return [(take, [body for body, take_id in entries.items() if take_id == take.id])
            for take in manifest.takes if (take.category, take.role) == (variant.category, role)]


def role_slots(variant: Variant, role: str) -> list[tuple[str, str | None]]:
    """The body-map slots a variant's role shows, each with its take id or ``None``: ``both`` when the role has a
    shared take, otherwise one slot per body."""
    entries = variant.roles.get(role, {})
    keys = [BOTH, *(body for body in BODIES if body in entries)] if BOTH in entries else list(BODIES)
    return [(key, entries.get(key)) for key in keys]


def unused_role_takes(manifest: Manifest, variant: Variant, role: str) -> list[Take]:
    """The takes of a variant's category and role that no variant uses, so any variant may take them."""
    used = _used_take_ids(manifest, variant.category, role)
    return [take for take in manifest.takes
            if (take.category, take.role) == (variant.category, role) and take.id not in used]


def other_variants_role_takes(manifest: Manifest, variant: Variant, role: str) -> list[tuple[Take, list[str]]]:
    """The takes of a variant's category and role used by other variants but not this one, each with those variants'
    ids."""
    own = set(variant.roles.get(role, {}).values())
    result = []
    for take in manifest.takes:
        if (take.category, take.role) != (variant.category, role) or take.id in own:
            continue
        users = [other.id for other in manifest.variants if other is not variant and other.category == variant.category
                 and take.id in other.roles.get(role, {}).values()]
        if users:
            result.append((take, users))
    return result


def _used_take_ids(manifest: Manifest, category: str, role: str) -> set[str]:
    return {take_id for variant in manifest.variants if variant.category == category
            for take_id in variant.roles.get(role, {}).values()}


def set_range(take: Take, start: int, end: int) -> None:
    """Set a take's approved range (``start`` inclusive, ``end`` exclusive, sample indices).

    Changing the range invalidates measurements taken over the old range and returns the take to candidate.
    """
    count = take.frames["count"]
    start = max(0, min(start, count - 1))
    end = max(start + 1, min(end, count))
    if take.range != [start, end]:
        take.range = [start, end]
        take.measurements = {}
        if take.approval == "approved":
            take.approval = "candidate"


def set_measurement(take: Take, name: str, record: dict[str, Any]) -> None:
    take.measurements = {name: record}


def bodies_for(take: Take) -> tuple[str, ...]:
    """Body-map keys a take may fill."""
    return (BOTH,) if take.body == BOTH else (take.body,) if take.body in BODIES else ()
