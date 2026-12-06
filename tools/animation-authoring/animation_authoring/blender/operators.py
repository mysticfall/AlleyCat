"""Operators of the extension. Every manifest change goes through `core.editing` on a fresh model."""
from __future__ import annotations

from pathlib import Path

import bpy

from ..core import categories, editing, projects
from ..core import manifest as manifest_module
from . import preferences, state, workspace


def _owner_items(self, context):
    try:
        owners = projects.discover(preferences.game_root(context))
    except Exception:  # noqa: BLE001 - enum callbacks must not raise
        return [("", "No game directory", "Set the game directory in the preferences")]
    items = []
    for owner in owners:
        suffix = {"missing": " (new)", "incomplete": " (incomplete)"}.get(owner.state, "")
        items.append((state.owner_key(owner), owner.label.capitalize() + suffix, str(owner.directory)))
    return items


def _category_items(self, context):
    return [(category.name, category.label, "") for category in categories.all_categories()]


def _parse_tags(text: str) -> list[str]:
    return [tag.strip() for tag in text.replace(",", " ").split() if tag.strip()]


def _sync_preview(st: state.AnimationAuthoringState) -> None:
    model = state.parsed(st)[0]
    take = state.selected_take(st, model)
    if take is None:
        return
    action = workspace.take_actions().get(take.action)
    if action is not None:
        workspace.preview(action, take.range)


class _ProjectOperator(bpy.types.Operator):
    @classmethod
    def poll(cls, context):
        return state.is_open(context)


class ANIMAUTH_OT_open_project(bpy.types.Operator):
    """Open an owner's animation project, creating an empty one when it has none"""

    bl_idname = "animation_authoring.open_project"
    bl_label = "Open Animation Project"
    bl_options = {"REGISTER"}

    owner: bpy.props.EnumProperty(name="Owner", items=_owner_items)

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        game_root = preferences.game_root(context)
        owner = state.owner_from_key(game_root, self.owner)
        try:
            if owner.state == "incomplete":
                raise RuntimeError(f"The project of {owner.label} is missing its .blend or its manifest")
            scene = workspace.workspace_scene()
            workspace.activate(scene)
            if owner.state == "complete":
                model = projects.load(owner)
                workspace.open_project(owner.blend, self.owner)
            else:
                model = manifest_module.Manifest()
                workspace.new_project(game_root, self.owner)
            for body in manifest_module.BODIES:
                workspace.link_setup(game_root, body)
        except Exception as error:  # noqa: BLE001 - reported to the user
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st = scene.animation_authoring
        st.owner = self.owner
        state.store(st, model, dirty=owner.state != "complete")
        st.variant_index = 0 if model.variants else -1
        st.take = ""
        workspace.show_body(st.body)
        actions = {name: workspace.frame_count(action) for name, action in workspace.take_actions().items()}
        for issue in projects.check_actions(model, actions):
            self.report({"WARNING"}, str(issue))
        return {"FINISHED"}


class ANIMAUTH_OT_save_project(_ProjectOperator):
    """Save the project's .blend and manifest together"""

    bl_idname = "animation_authoring.save_project"
    bl_label = "Save Animation Project"

    def execute(self, context):
        st = state.require(context)
        owner = state.owner_from_key(preferences.game_root(context), st.owner)
        model = state.editable(st)
        try:
            projects.save(owner, model, workspace.write_blend, workspace.read_actions)
        except manifest_module.ManifestError as error:
            for issue in error.issues[:8]:
                self.report({"ERROR"}, str(issue))
            return {"CANCELLED"}
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.dirty = False
        self.report({"INFO"}, f"Saved {owner.blend}")
        return {"FINISHED"}


class ANIMAUTH_OT_add_variant(_ProjectOperator):
    """Add a variant to the project"""

    bl_idname = "animation_authoring.add_variant"
    bl_label = "Add Variant"
    bl_options = {"REGISTER", "UNDO"}

    category: bpy.props.EnumProperty(name="Category", items=_category_items)
    variant_id: bpy.props.StringProperty(name="ID", default="default")
    tags: bpy.props.StringProperty(name="Tags", description="Space- or comma-separated tags")
    description: bpy.props.StringProperty(name="Description")

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        try:
            editing.add_variant(model, self.category, self.variant_id, _parse_tags(self.tags), self.description)
        except ValueError as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        state.store(st, model)
        st.variant_index = len(model.variants) - 1
        return {"FINISHED"}


class ANIMAUTH_OT_edit_variant(_ProjectOperator):
    """Edit the selected variant's id and metadata"""

    bl_idname = "animation_authoring.edit_variant"
    bl_label = "Edit Variant"
    bl_options = {"REGISTER", "UNDO"}

    variant_id: bpy.props.StringProperty(name="ID")
    tags: bpy.props.StringProperty(name="Tags")
    description: bpy.props.StringProperty(name="Description")

    @classmethod
    def poll(cls, context):
        st = state.get(context)
        return st is not None and st.owner and state.selected_variant(st) is not None

    def invoke(self, context, event):
        variant = state.selected_variant(state.require(context))
        self.variant_id = variant.id
        self.tags = " ".join(variant.tags)
        self.description = variant.description
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        variant = state.selected_variant(st, model)
        try:
            editing.update_variant(model, variant, self.variant_id, _parse_tags(self.tags), self.description)
        except ValueError as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        state.store(st, model)
        return {"FINISHED"}


class ANIMAUTH_OT_remove_variant(_ProjectOperator):
    """Remove the selected variant; its takes stay in the project"""

    bl_idname = "animation_authoring.remove_variant"
    bl_label = "Remove Variant"
    bl_options = {"REGISTER", "UNDO"}

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        variant = state.selected_variant(st, model)
        if variant is None:
            return {"CANCELLED"}
        editing.remove_variant(model, variant)
        state.store(st, model)
        st.variant_index = min(st.variant_index, len(model.variants) - 1)
        return {"FINISHED"}


class ANIMAUTH_OT_select_variant(_ProjectOperator):
    """Select a variant"""

    bl_idname = "animation_authoring.select_variant"
    bl_label = "Select Variant"
    bl_options = {"INTERNAL"}

    index: bpy.props.IntProperty()

    def execute(self, context):
        state.require(context).variant_index = self.index
        return {"FINISHED"}


class ANIMAUTH_OT_select_take(_ProjectOperator):
    """Select a take and preview it on the reference bodies"""

    bl_idname = "animation_authoring.select_take"
    bl_label = "Select Take"
    bl_options = {"INTERNAL"}

    take: bpy.props.StringProperty()

    def execute(self, context):
        st = state.require(context)
        st.take = self.take
        _sync_preview(st)
        return {"FINISHED"}


class ANIMAUTH_OT_show_body(_ProjectOperator):
    """Preview on this reference body"""

    bl_idname = "animation_authoring.show_body"
    bl_label = "Show Body"
    bl_options = {"INTERNAL"}

    body: bpy.props.StringProperty()

    def execute(self, context):
        state.require(context).body = self.body
        return {"FINISHED"}


class ANIMAUTH_OT_import_take(_ProjectOperator):
    """Import a SOMA Action from another .blend as a candidate take"""

    bl_idname = "animation_authoring.import_take"
    bl_label = "Import Take"
    bl_options = {"REGISTER", "UNDO"}

    filepath: bpy.props.StringProperty(name="File", subtype="FILE_PATH")
    action: bpy.props.StringProperty(name="Action")
    role: bpy.props.StringProperty(name="Role")
    body: bpy.props.EnumProperty(name="Body", items=[(key, key.capitalize(), "") for key in
                                                     manifest_module.BODY_KEYS])
    take_id: bpy.props.StringProperty(name="Take ID", description="Leave empty to derive one")

    @classmethod
    def poll(cls, context):
        st = state.get(context)
        return st is not None and st.owner and state.selected_variant(st) is not None

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self, width=420)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        variant = state.selected_variant(st, model)
        category = categories.require(variant.category)
        if self.role not in category.role_ids:
            self.report({"ERROR"}, f'{category.label} has no role "{self.role}" ({", ".join(category.role_ids)})')
            return {"CANCELLED"}
        take_id = self.take_id or editing.unique_take_id(model, f"{variant.id}_{self.role}")
        try:
            path = Path(bpy.path.abspath(self.filepath))
            action = workspace.import_action(path, self.action, take_id, st.owner)
            take = manifest_module.Take(
                id=take_id, category=variant.category, role=self.role, body=self.body,
                provenance={"kind": "imported", "file": path.name, "action": self.action},
                frames={"count": workspace.frame_count(action), "rate": workspace.FPS})
            editing.add_take(model, take)
        except Exception as error:  # noqa: BLE001
            if take_id not in {existing.id for existing in model.takes}:
                workspace.remove_action(take_id)
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        state.store(st, model)
        st.take = take_id
        _sync_preview(st)
        return {"FINISHED"}


class ANIMAUTH_OT_remove_take(_ProjectOperator):
    """Remove the selected take and its Action"""

    bl_idname = "animation_authoring.remove_take"
    bl_label = "Remove Take"
    bl_options = {"REGISTER", "UNDO"}

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        take = state.selected_take(st, model)
        if take is None:
            return {"CANCELLED"}
        editing.remove_take(model, take)
        workspace.remove_action(take.id)
        state.store(st, model)
        st.take = ""
        return {"FINISHED"}


class ANIMAUTH_OT_set_range(_ProjectOperator):
    """Use the timeline's preview range as the selected take's range"""

    bl_idname = "animation_authoring.set_range"
    bl_label = "Use Preview Range"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        take = state.selected_take(st, model)
        action = workspace.take_actions().get(take.action) if take else None
        if action is None:
            return {"CANCELLED"}
        selected = workspace.preview_range(action)
        if selected is None:
            self.report({"ERROR"}, "Set a preview range on the timeline first")
            return {"CANCELLED"}
        editing.set_range(take, *selected)
        state.store(st, model)
        _sync_preview(st)
        return {"FINISHED"}


class ANIMAUTH_OT_set_approval(_ProjectOperator):
    """Change the selected take's approval"""

    bl_idname = "animation_authoring.set_approval"
    bl_label = "Set Approval"
    bl_options = {"REGISTER", "UNDO"}

    approval: bpy.props.EnumProperty(items=[(a, a.capitalize(), "") for a in manifest_module.APPROVALS])

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        take = state.selected_take(st, model)
        if take is None:
            return {"CANCELLED"}
        take.approval = self.approval
        index = model.takes.index(take)
        problems = [issue for issue in manifest_module.validate(model)
                    if issue.path.startswith(f"takes[{index}]")]
        if self.approval == "approved" and problems:
            for issue in problems[:4]:
                self.report({"ERROR"}, str(issue))
            return {"CANCELLED"}
        state.store(st, model)
        return {"FINISHED"}


class ANIMAUTH_OT_assign_take(_ProjectOperator):
    """Use the selected take for this role and body in the selected variant"""

    bl_idname = "animation_authoring.assign_take"
    bl_label = "Assign Take"
    bl_options = {"REGISTER", "UNDO"}

    role: bpy.props.StringProperty()

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        variant = state.selected_variant(st, model)
        take = state.selected_take(st, model)
        if variant is None or take is None:
            return {"CANCELLED"}
        if take.category != variant.category or take.role != self.role:
            self.report({"ERROR"}, f'Take "{take.id}" is a {take.category} {take.role} take')
            return {"CANCELLED"}
        editing.assign(variant, self.role, take.body, take.id)
        state.store(st, model)
        return {"FINISHED"}


class ANIMAUTH_OT_unassign_take(_ProjectOperator):
    """Clear this role and body in the selected variant"""

    bl_idname = "animation_authoring.unassign_take"
    bl_label = "Clear"
    bl_options = {"REGISTER", "UNDO", "INTERNAL"}

    role: bpy.props.StringProperty()
    body: bpy.props.StringProperty()

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        variant = state.selected_variant(st, model)
        if variant is None:
            return {"CANCELLED"}
        editing.unassign(variant, self.role, self.body)
        state.store(st, model)
        return {"FINISHED"}


CLASSES = (
    ANIMAUTH_OT_open_project,
    ANIMAUTH_OT_save_project,
    ANIMAUTH_OT_add_variant,
    ANIMAUTH_OT_edit_variant,
    ANIMAUTH_OT_remove_variant,
    ANIMAUTH_OT_select_variant,
    ANIMAUTH_OT_select_take,
    ANIMAUTH_OT_show_body,
    ANIMAUTH_OT_import_take,
    ANIMAUTH_OT_remove_take,
    ANIMAUTH_OT_set_range,
    ANIMAUTH_OT_set_approval,
    ANIMAUTH_OT_assign_take,
    ANIMAUTH_OT_unassign_take,
)
