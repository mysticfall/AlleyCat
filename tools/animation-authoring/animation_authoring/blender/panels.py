"""Sidebar panels: the project, its variants, one workflow panel per category, and the generation runs.

Only the selected variant's category panel is visible, so a new category adds a panel without cluttering the others.
Each role of the category has a box listing that role's takes; the selected take opens its details and actions in
place, followed by the category's own steps, which categories add through `register_workflow`.
"""
from __future__ import annotations

from collections.abc import Callable

import bpy

from ..core import categories, editing, generation, locomotion
from ..core import manifest as manifest_module
from . import control_rig, posing, runs, state

TAB = "Animation"

WorkflowDrawer = Callable[[bpy.types.UILayout, bpy.types.Context, state.AnimationAuthoringState,
                           manifest_module.Manifest, manifest_module.Variant, manifest_module.Take], None]

_WORKFLOWS: dict[str, list[WorkflowDrawer]] = {}


def register_workflow(category: str, drawer: WorkflowDrawer) -> None:
    """Add category-specific steps, drawn with the selected take of that category inside its role's box."""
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
    """Base of the generated per-category workflow panels: one box per role holding that role's takes."""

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
        for role in category.roles:
            _draw_role(layout.box(), context, st, model, variant, role)
        row = layout.row(align=True)
        row.operator("animation_authoring.import_take", icon="IMPORT")
        row.operator("animation_authoring.clear_takes", icon="TRASH")


def _draw_role(box, context, st, model, variant, role) -> None:
    header = box.row()
    header.label(text=role.label, icon="ACTION")
    header.operator("animation_authoring.generate", text="Generate…", icon="REC").role = role.id
    listed = editing.role_takes(model, variant, role.id)
    entries = variant.roles.get(role.id, {})
    known = {take.id for take, _ in listed}
    if not listed and not entries:
        box.label(text="No takes yet: generate or import one", icon="BLANK1")
    for body, take_id in entries.items():
        if take_id not in known:
            row = box.row(align=True)
            row.alert = True
            row.label(text=f"{body}: missing take {take_id}", icon="ERROR")
            clear = row.operator("animation_authoring.unassign_take", text="", icon="X")
            clear.role, clear.body = role.id, body
    for take, used in listed:
        row = box.row(align=True)
        play = row.operator("animation_authoring.play_take", text=f"{take.id} · {take.body}",
                            icon=_approval_icon(take.approval), depress=st.take == take.id)
        play.take, play.body = take.id, take.body
        for body in used:
            usable = manifest_module.usable_take(model, variant, role.id,
                                                 manifest_module.BODIES[0] if body == manifest_module.BOTH else body)
            mark = row.row(align=True)
            mark.alert = usable is None
            mark.label(text=f"Used: {body}", icon="LINKED" if usable is not None else "ERROR")
            clear = mark.operator("animation_authoring.unassign_take", text="", icon="X")
            clear.role, clear.body = role.id, body
        if st.take == take.id:
            _draw_take(box.box(), context, st, model, variant, take, used)


def _draw_take(box, context, st, model, variant, take, used) -> None:
    """The selected take's details and actions, then its category's own steps."""
    row = box.row()
    row.label(text=take.id, icon="ACTION")
    row.operator("animation_authoring.rename_take", text="", icon="GREASEPENCIL")
    span = f"{take.range[0]}–{take.range[1]}" if take.range else "not set"
    box.label(text=f"{take.frames['count']} frames, range {span}")
    box.label(text=f"Provenance: {take.provenance.get('kind', '?')}")
    if take.measurements:
        box.label(text=f"Measured: {', '.join(take.measurements)}", icon="DRIVER_DISTANCE")
    box.operator("animation_authoring.set_range", icon="PREVIEW_RANGE")
    box.label(text="Status (only approved takes reach the game):")
    row = box.row(align=True)
    for approval in manifest_module.APPROVALS:
        row.operator("animation_authoring.set_approval", text=approval.capitalize(),
                     depress=take.approval == approval).approval = approval
    row = box.row(align=True)
    if take.body not in used:
        row.operator("animation_authoring.assign_take", text=f"Use for {take.body}", icon="LINKED").role = take.role
    row.operator("animation_authoring.remove_take", icon="TRASH")
    for drawer in _WORKFLOWS.get(take.category, ()):
        drawer(box, context, st, model, variant, take)


class ANIMAUTH_UL_runs(bpy.types.UIList):
    """The project's generation runs, newest first; selecting one shows its samples."""

    bl_idname = "ANIMAUTH_UL_runs"

    def draw_item(self, context, layout, data, item, icon, active_data, active_property, index=0, flt_flag=0):
        row = layout.row(align=True)
        row.label(text=f"{item.role} · {item.body}", icon=_RUN_ICONS.get(runs.state_of(item.name), "QUESTION"))
        row.label(text=item.prompt)

    def filter_items(self, context, data, property):
        items = getattr(data, property)
        if not self.filter_name:
            return [], []
        needle = self.filter_name.lower()
        return [self.bitflag_filter_item if needle in f"{item.role} {item.body} {item.prompt}".lower() else 0
                for item in items], []


_RUN_ICONS = {"running": "SORTTIME", "done": "CHECKMARK", "ready": "CHECKMARK", "failed": "ERROR",
              "cancelled": "CANCEL", "incomplete": "QUESTION"}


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
        layout.template_list("ANIMAUTH_UL_runs", "", st, "runs", st, "run_index", rows=4)
        row = layout.row(align=True)
        row.operator("animation_authoring.remove_run", icon="REMOVE")
        row.operator("animation_authoring.clear_runs", icon="TRASH")
        if not st.runs:
            layout.label(text="No runs yet: use a role's Generate button")
        selected = st.runs[st.run_index] if 0 <= st.run_index < len(st.runs) else None
        if selected is None or selected.name != st.run:
            return
        box = layout.box()
        box.label(text=selected.prompt, icon="TEXT")
        box.label(text=f"{selected.run_id}: seed {selected.seed}, {selected.samples} samples")
        box.label(text=runs.status(st.run))
        if runs.running(st.run):
            box.operator("animation_authoring.cancel_run", icon="CANCEL")
            return
        row = box.row(align=True)
        row.operator("animation_authoring.open_grid", icon="FILE_MOVIE")
        row.operator("animation_authoring.load_samples", icon="IMPORT")
        # Buttons sit where the samples sit in the grid video: filled column first.
        columns, rows = generation.grid_layout(selected.samples)
        cells = {generation.grid_position(sample, selected.samples): sample for sample in range(selected.samples)}
        grid = box.column(align=True)
        for line in range(rows):
            row = grid.row(align=True)
            for column in range(columns):
                sample = cells.get((column, line))
                if sample is None:
                    row.label(text="")
                    continue
                row.operator("animation_authoring.preview_sample", text=f"{sample:02d}",
                             depress=st.sample == sample).sample = sample
        if st.sample >= 0:
            box.operator("animation_authoring.pick_sample", icon="CHECKMARK")


class ANIMAUTH_PT_pose(_Panel):
    """Posing SOMA with the control rig, and the captured full-body poses that constrain generation runs."""

    bl_idname = "ANIMAUTH_PT_pose"
    bl_label = "Pose Constraints"
    bl_options = {"DEFAULT_CLOSED"}

    @classmethod
    def poll(cls, context):
        return state.is_open(context)

    def draw(self, context):
        layout = self.layout
        shown = control_rig.is_shown()
        row = layout.row(align=True)
        if shown:
            row.operator("animation_authoring.hide_control_rig", icon="HIDE_ON")
            row.operator("animation_authoring.save_control_rig", text="", icon="FILE_TICK")
            row.operator("animation_authoring.hide_control_rig", text="", icon="TRASH").discard = True
            layout.label(text="Timeline frame N is clip frame N", icon="TIME")
            layout.operator("animation_authoring.add_pose", icon="ADD")
        else:
            row.operator("animation_authoring.show_control_rig", icon="ARMATURE_DATA")
        stored = posing.pose_set(context)
        if not stored.poses:
            layout.label(text="No poses yet: pose the rig and add one")
        column = layout.column(align=True)
        for pose in stored.poses:
            row = column.row(align=True)
            row.operator("animation_authoring.jump_to_pose", text=f"Frame {pose.frame}",
                         icon="POSE_HLT").frame = pose.frame
            row.operator("animation_authoring.remove_pose", text="", icon="X").frame = pose.frame
        same = layout.operator("animation_authoring.set_same_start_end", text="Same Pose at Start and End",
                               icon="CHECKBOX_HLT" if stored.same_start_end else "CHECKBOX_DEHLT",
                               depress=stored.same_start_end)
        same.use = not stored.same_start_end
        if stored.poses:
            layout.operator("animation_authoring.clear_poses", icon="TRASH")
        layout.label(text="Generate uses these poses unless its dialog says otherwise")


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
    return [ANIMAUTH_UL_runs, ANIMAUTH_PT_project, ANIMAUTH_PT_variants, *_category_panels(), ANIMAUTH_PT_pose,
            ANIMAUTH_PT_runs]


def _draw_idle(layout, context, st, model, variant, take) -> None:
    box = layout.box()
    box.label(text="Loop", icon="FILE_REFRESH")
    if take.provenance.get("kind") == "derived":
        box.label(text="Loops are made from generated or imported takes")
        return
    box.label(text="Set the timeline preview range to the stretch to keep")
    box.operator("animation_authoring.prepare_loop", text="Prepare Loop")


register_workflow("idle", _draw_idle)


def _draw_locomotion(layout, context, st, model, variant, take) -> None:
    box = layout.box()
    box.label(text="Measurement", icon="DRIVER_DISTANCE")
    row = box.row(align=True)
    row.operator("animation_authoring.measure_take", text="Propose and Measure").use_timeline = False
    row.operator("animation_authoring.measure_take", text="Measure Timeline Range").use_timeline = True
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
        loop.label(text="Walk loops are made from generated or imported takes")
        return
    row = loop.row(align=True)
    row.operator("animation_authoring.gait_loop", text="Make Seamless Walk Loop").use_timeline = False
    row.operator("animation_authoring.gait_loop", text="Loop Timeline Range").use_timeline = True


register_workflow("locomotion", _draw_locomotion)
