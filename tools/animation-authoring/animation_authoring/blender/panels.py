"""Sidebar panels: the project, its variants, one workflow panel per category and the takes of that category.

Only the selected variant's category panel is visible, so a new category adds a panel without cluttering the others.
Categories add their own steps to their panel through `register_workflow`.
"""
from __future__ import annotations

from collections.abc import Callable

import bpy

from ..core import categories, locomotion
from ..core import manifest as manifest_module
from . import runs, state

TAB = "Animation"

WorkflowDrawer = Callable[[bpy.types.UILayout, bpy.types.Context, state.AnimationAuthoringState,
                           manifest_module.Manifest, manifest_module.Variant], None]

_WORKFLOWS: dict[str, list[WorkflowDrawer]] = {}


def register_workflow(category: str, drawer: WorkflowDrawer) -> None:
    """Add category-specific steps, drawn below the role table of that category's panel."""
    _WORKFLOWS.setdefault(category, []).append(drawer)


def _approval_icon(approval: str) -> str:
    return {"approved": "CHECKMARK", "rejected": "X"}.get(approval, "DOT")


class _Panel(bpy.types.Panel):
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = TAB


class ANIMAUTH_PT_project(_Panel):
    bl_idname = "ANIMAUTH_PT_project"
    bl_label = "Animation Project"

    def draw(self, context):
        layout = self.layout
        st = state.get(context)
        if st is None or not st.owner:
            layout.operator("animation_authoring.open_project", icon="FILE_FOLDER")
            return
        model, issues = state.parsed(st)
        row = layout.row(align=True)
        row.label(text=st.owner + (" *" if st.dirty else ""), icon="ASSET_MANAGER")
        row.operator("animation_authoring.open_project", text="", icon="FILE_FOLDER")
        row.operator("animation_authoring.save_project", text="Save Project", icon="FILE_TICK")
        row = layout.row(align=True)
        for body in manifest_module.BODIES:
            row.operator("animation_authoring.show_body", text=body.capitalize(),
                         depress=st.body == body).body = body
        if issues:
            box = layout.box()
            box.label(text=f"{len(issues)} problem(s) block saving", icon="ERROR")
            for issue in issues[:6]:
                box.label(text=str(issue))
        else:
            layout.label(text=f"{len(model.variants)} variant(s), {len(model.takes)} take(s)", icon="CHECKMARK")


class ANIMAUTH_PT_variants(_Panel):
    bl_idname = "ANIMAUTH_PT_variants"
    bl_label = "Variants"

    @classmethod
    def poll(cls, context):
        return state.is_open(context)

    def draw(self, context):
        layout = self.layout
        st = state.get(context)
        model = state.parsed(st)[0]
        column = layout.column(align=True)
        for index, variant in enumerate(model.variants):
            bodies = manifest_module.supported_bodies(model, variant)
            label = f"{variant.category}: {variant.id}"
            if bodies:
                label += f"  ({', '.join(bodies)})"
            column.operator("animation_authoring.select_variant", text=label, depress=index == st.variant_index,
                            emboss=True).index = index
        row = layout.row(align=True)
        row.operator("animation_authoring.add_variant", text="Add", icon="ADD")
        row.operator("animation_authoring.edit_variant", text="Edit", icon="GREASEPENCIL")
        row.operator("animation_authoring.remove_variant", text="", icon="REMOVE")
        variant = state.selected_variant(st, model)
        if variant is not None:
            layout.label(text=", ".join(variant.tags) or "No tags", icon="BOOKMARKS")
            layout.label(text=variant.description or "No description")


class _CategoryPanel(_Panel):
    """Base of the generated per-category workflow panels."""

    category = ""

    @classmethod
    def poll(cls, context):
        st = state.get(context)
        if st is None or not st.owner:
            return False
        variant = state.selected_variant(st)
        return variant is not None and variant.category == cls.category

    def draw(self, context):
        layout = self.layout
        st = state.get(context)
        model = state.parsed(st)[0]
        variant = state.selected_variant(st, model)
        category = categories.require(self.category)
        selected = state.selected_take(st, model)
        for role in category.roles:
            box = layout.box()
            header = box.row()
            header.label(text=role.label, icon="ACTION")
            header.operator("animation_authoring.generate", text="Generate…", icon="REC").role = role.id
            if selected is not None and selected.category == category.name and selected.role == role.id:
                header.operator("animation_authoring.assign_take", text=f"Use {selected.id}").role = role.id
            entries = variant.roles.get(role.id, {})
            if not entries:
                box.label(text="No take", icon="BLANK1")
            for body, take_id in entries.items():
                usable = manifest_module.usable_take(model, variant, role.id,
                                                     manifest_module.BODIES[0] if body == manifest_module.BOTH
                                                     else body)
                row = box.row(align=True)
                row.operator("animation_authoring.select_take", text=f"{body}: {take_id}",
                             icon="CHECKMARK" if usable else "ERROR",
                             depress=st.take == take_id).take = take_id
                play = row.operator("animation_authoring.play_take", text="", icon="PLAY")
                play.take = take_id
                play.body = body
                clear = row.operator("animation_authoring.unassign_take", text="", icon="X")
                clear.role = role.id
                clear.body = body
        for drawer in _WORKFLOWS.get(category.name, ()):
            drawer(layout, context, st, model, variant)


class ANIMAUTH_UL_takes(bpy.types.UIList):
    """The project's takes in the selected variant's category; selecting one plays it."""

    bl_idname = "ANIMAUTH_UL_takes"

    def draw_item(self, context, layout, data, item, icon, active_data, active_property, index=0, flt_flag=0):
        row = layout.row(align=True)
        row.label(text=item.name, icon=_approval_icon(item.approval))
        row.label(text=f"{item.role} · {item.body}")

    def filter_items(self, context, data, property):
        st = state.get(context)
        variant = state.selected_variant(st) if st is not None else None
        category = variant.category if variant is not None else None
        items = getattr(data, property)
        flags = [self.bitflag_filter_item if item.category == category else 0 for item in items]
        if self.filter_name:
            flags = [flag if self.filter_name.lower() in item.name.lower() else 0 for flag, item in zip(flags, items)]
        return flags, []


class ANIMAUTH_PT_takes(_Panel):
    bl_idname = "ANIMAUTH_PT_takes"
    bl_label = "Takes"

    @classmethod
    def poll(cls, context):
        st = state.get(context)
        return st is not None and bool(st.owner) and state.selected_variant(st) is not None

    def draw(self, context):
        layout = self.layout
        st = state.get(context)
        model = state.parsed(st)[0]
        variant = state.selected_variant(st, model)
        layout.template_list("ANIMAUTH_UL_takes", "", st, "takes", st, "take_index", rows=5)
        row = layout.row(align=True)
        row.operator("animation_authoring.import_take", icon="IMPORT")
        row.operator("animation_authoring.clear_takes", icon="TRASH")
        take = state.selected_take(st, model)
        if take is None:
            return
        box = layout.box()
        row = box.row()
        row.label(text=take.id, icon="ACTION")
        row.operator("animation_authoring.rename_take", text="", icon="GREASEPENCIL")
        span = f"{take.range[0]}–{take.range[1]}" if take.range else "not set"
        box.label(text=f"{take.frames['count']} frames, range {span}")
        box.label(text=f"Provenance: {take.provenance.get('kind', '?')}")
        for name in take.measurements:
            box.label(text=f"Measured: {name}", icon="DRIVER_DISTANCE")
        box.operator("animation_authoring.set_range", icon="PREVIEW_RANGE")
        box.label(text="Status (only approved takes reach the game):")
        row = box.row(align=True)
        for approval in manifest_module.APPROVALS:
            row.operator("animation_authoring.set_approval", text=approval.capitalize(),
                         depress=take.approval == approval).approval = approval
        box.operator("animation_authoring.remove_take", icon="TRASH")


class ANIMAUTH_PT_runs(_Panel):
    bl_idname = "ANIMAUTH_PT_runs"
    bl_label = "Generation Runs"

    @classmethod
    def poll(cls, context):
        st = state.get(context)
        return st is not None and bool(st.owner)

    def draw(self, context):
        layout = self.layout
        st = state.get(context)
        known = runs.runs(context, st.owner)
        if not known:
            layout.label(text="No runs yet: use a role's generate button")
        column = layout.column(align=True)
        for directory, run in known[:8]:
            column.operator("animation_authoring.select_run", text=f"{run.role} / {run.body}: {run.id}",
                            depress=st.run == str(directory)).run = str(directory)
        if not st.run:
            return
        selected = next((run for directory, run in known if str(directory) == st.run), None)
        if selected is None:
            return
        box = layout.box()
        box.label(text=selected.prompt, icon="TEXT")
        box.label(text=f"Seed {selected.seed}, {selected.samples} samples")
        box.label(text=runs.status(st.run))
        row = box.row(align=True)
        if runs.job(st.run) is not None and not runs.job(st.run).finished:
            row.operator("animation_authoring.cancel_run", icon="CANCEL")
            return
        row.operator("animation_authoring.open_grid", icon="FILE_MOVIE")
        row.operator("animation_authoring.load_samples", icon="IMPORT")
        grid = box.grid_flow(columns=3, even_columns=True, align=True)
        for sample in range(selected.samples):
            grid.operator("animation_authoring.preview_sample", text=f"{sample:02d}",
                          depress=st.sample == sample).sample = sample
        if st.sample >= 0:
            box.operator("animation_authoring.pick_sample", icon="CHECKMARK")


def _category_panels() -> list[type]:
    panels = []
    for category in categories.all_categories():
        panels.append(type(f"ANIMAUTH_PT_category_{category.name}", (_CategoryPanel,), {
            "bl_idname": f"ANIMAUTH_PT_category_{category.name}",
            "bl_label": category.label,
            "category": category.name,
        }))
    return panels


def classes() -> list[type]:
    return [ANIMAUTH_UL_takes, ANIMAUTH_PT_project, ANIMAUTH_PT_variants, *_category_panels(), ANIMAUTH_PT_runs,
            ANIMAUTH_PT_takes]


def _draw_idle(layout, context, st, model, variant) -> None:
    take = state.selected_take(st, model)
    box = layout.box()
    box.label(text="Loop", icon="FILE_REFRESH")
    if take is None or take.category != "idle" or take.provenance.get("kind") == "derived":
        box.label(text="Select a generated or imported take, then set the timeline preview range")
        return
    box.operator("animation_authoring.prepare_loop", text=f"Prepare Loop from {take.id}")


register_workflow("idle", _draw_idle)


def _draw_locomotion(layout, context, st, model, variant) -> None:
    take = state.selected_take(st, model)
    box = layout.box()
    box.label(text="Measurement", icon="DRIVER_DISTANCE")
    if take is None or take.category != "locomotion":
        box.label(text="Select a locomotion take to measure its cycle or turn")
        return
    row = box.row(align=True)
    row.operator("animation_authoring.measure_take", text="Propose and Measure").use_timeline = False
    row.operator("animation_authoring.measure_take", text="Measure Timeline Range").use_timeline = True
    if take.measurements:
        for name, record in take.measurements.items():
            if "period" in record:
                box.label(text=f"{name}: {record['period']} frames, {record['speed']:.2f} m/s")
            elif "signed_span_radians" in record:
                box.label(text=f"{name}: {record['signed_span_radians'] * 57.2958:.0f} degrees "
                               f"in {record['duration_seconds']:.2f} s")
    if take.role not in locomotion.GAIT_ROLES:
        return
    loop = layout.box()
    loop.label(text="Walk Loop", icon="FILE_REFRESH")
    if take.provenance.get("kind") == "derived":
        loop.label(text="Select a generated or imported take to make a walk loop from it")
        return
    row = loop.row(align=True)
    row.operator("animation_authoring.gait_loop", text="Make Seamless Walk Loop").use_timeline = False
    row.operator("animation_authoring.gait_loop", text="Loop Timeline Range").use_timeline = True


register_workflow("locomotion", _draw_locomotion)
