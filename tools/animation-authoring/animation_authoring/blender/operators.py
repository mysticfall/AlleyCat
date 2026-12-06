"""Operators of the extension. Every manifest change goes through `core.editing` on a fresh model."""
from __future__ import annotations

from pathlib import Path

import bpy

from ..core import categories, editing, generation, projects
from ..core import pose_constraints
from ..core import manifest as manifest_module
from . import control_rig, gait_loop, idle, locomotion, posing, preferences, runs, state, workspace


# Static items, because Blender reads callback-built enum items without holding a reference. Ungendered motion is
# the common case, so Both comes first and is the default; a gender is opted into.
TAKE_BODIES = ((manifest_module.BOTH, "Both", "Every character plays this take"),
               *((body, body.capitalize(), f"Only {body} characters play this take")
                 for body in manifest_module.BODIES))

# Blender does not keep callback-built enum items alive, so each callback stores its latest list here.
_enum_items: dict[str, list[tuple[str, str, str]]] = {}


def _owner_items(self, context):
    try:
        owners = projects.discover(preferences.game_root(context))
    except Exception:  # noqa: BLE001 - enum callbacks must not raise
        items = [("", "No game directory", "Set the game directory in the preferences")]
    else:
        items = []
        for owner in owners:
            suffix = {"missing": " (new)", "incomplete": " (incomplete)"}.get(owner.state, "")
            items.append((state.owner_key(owner), owner.label.capitalize() + suffix, str(owner.directory)))
    _enum_items["owner"] = items
    return items


def _category_items(self, context):
    _enum_items["category"] = [(category.name, category.label, "") for category in categories.all_categories()]
    return _enum_items["category"]


def _parse_tags(text: str) -> list[str]:
    return [tag.strip() for tag in text.replace(",", " ").split() if tag.strip()]


def _sync_preview(st: state.AnimationAuthoringState) -> None:
    state.select_take(st, st.take)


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
        st = state.get(context)
        if st is not None and st.owner and st.dirty:
            return context.window_manager.invoke_props_dialog(
                self, title="Open a project and discard unsaved changes?", confirm_text="Discard and Open")
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        try:
            game_root = preferences.game_root(context)
            owner = state.owner_from_key(game_root, self.owner)
            if owner.state == "incomplete":
                raise RuntimeError(f"The project of {owner.label} is missing its .blend or its manifest")
            current = state.get(context)
            if control_rig.is_shown():
                # The rig and its keys belong to the previous owner's workspace.
                if current is not None and current.owner:
                    control_rig.hide(game_root, current.owner)
                else:
                    control_rig.remove_from_session()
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
        runs.sync(st, context)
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
        state.select_take(state.require(context), self.take)
        return {"FINISHED"}


class ANIMAUTH_OT_play_take(_ProjectOperator):
    """Play this take on the matching reference character, looping over its range"""

    bl_idname = "animation_authoring.play_take"
    bl_label = "Play Take"
    bl_options = {"INTERNAL"}

    take: bpy.props.StringProperty()
    body: bpy.props.StringProperty(description="Body to show; empty or 'both' keeps the current one")

    def execute(self, context):
        st = state.require(context)
        if self.body in manifest_module.BODIES:
            st.body = self.body
            workspace.show_body(self.body)
        state.select_take(st, self.take)
        # Playback loops over the take's range, which preview() sets as the timeline's preview range.
        screen = context.screen
        if screen is not None and not screen.is_animation_playing:
            bpy.ops.screen.animation_play()
        return {"FINISHED"}


class ANIMAUTH_OT_show_body(_ProjectOperator):
    """Preview on this reference body"""

    bl_idname = "animation_authoring.show_body"
    bl_label = "Show Body"
    bl_options = {"INTERNAL"}

    body: bpy.props.StringProperty()

    def execute(self, context):
        state.require(context).body = self.body
        # Switch explicitly: the property's update callback is not a reliable place to change the scene.
        workspace.show_body(self.body)
        return {"FINISHED"}


class ANIMAUTH_OT_import_take(_ProjectOperator):
    """Import a SOMA Action from another .blend as a candidate take"""

    bl_idname = "animation_authoring.import_take"
    bl_label = "Import Take"
    bl_options = {"REGISTER", "UNDO"}

    filepath: bpy.props.StringProperty(name="File", subtype="FILE_PATH")
    action: bpy.props.StringProperty(name="Action")
    role: bpy.props.StringProperty(name="Role")
    body: bpy.props.EnumProperty(name="Use For", items=TAKE_BODIES, default=manifest_module.BOTH,
                                 options={"SKIP_SAVE"})
    take_id: bpy.props.StringProperty(name="Take ID", description="Leave empty to derive one from the variant, "
                                      "role and body", options={"SKIP_SAVE"})

    @classmethod
    def poll(cls, context):
        st = state.get(context)
        return st is not None and st.owner and state.selected_variant(st) is not None

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self, width=420)

    def draw(self, context):
        layout = self.layout
        for name in ("filepath", "action", "role", "body"):
            layout.prop(self, name)
        st = state.require(context)
        model = state.parsed(st)[0]
        variant = state.selected_variant(st, model)
        default = (editing.default_take_id(model, variant.category, variant.id, self.role, self.body)
                   if variant and self.role else "")
        layout.prop(self, "take_id", placeholder=default)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        variant = state.selected_variant(st, model)
        category = categories.require(variant.category)
        if self.role not in category.role_ids:
            self.report({"ERROR"}, f'{category.label} has no role "{self.role}" ({", ".join(category.role_ids)})')
            return {"CANCELLED"}
        take_id = self.take_id or editing.default_take_id(model, variant.category, variant.id, self.role,
                                                          self.body)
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
    """Delete the selected take and its Action, and clear any role that uses it"""

    bl_idname = "animation_authoring.remove_take"
    bl_label = "Delete Take"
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
        st.take = ""
        state.store(st, model)
        return {"FINISHED"}


class ANIMAUTH_OT_rename_take(_ProjectOperator):
    """Rename the selected take; roles that use it and loops made from it follow"""

    bl_idname = "animation_authoring.rename_take"
    bl_label = "Rename Take"
    bl_options = {"REGISTER", "UNDO"}

    new_id: bpy.props.StringProperty(name="Take ID", options={"SKIP_SAVE"})

    def invoke(self, context, event):
        take = state.selected_take(state.require(context))
        if take is None:
            return {"CANCELLED"}
        self.new_id = take.id
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        take = state.selected_take(st, model)
        if take is None:
            return {"CANCELLED"}
        old_id = take.id
        try:
            editing.rename_take(model, take, self.new_id.strip())
            workspace.rename_action(old_id, take.id)
        except (ValueError, workspace.WorkspaceError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.take = take.id
        state.store(st, model)
        return {"FINISHED"}


class ANIMAUTH_OT_clear_takes(_ProjectOperator):
    """Delete this category's takes and their Actions; by default only takes no variant uses"""

    bl_idname = "animation_authoring.clear_takes"
    bl_label = "Clear Takes"
    bl_options = {"REGISTER", "UNDO"}

    include_assigned: bpy.props.BoolProperty(
        name="Include Assigned Takes", default=False, options={"SKIP_SAVE"},
        description="Also delete takes a variant uses, emptying those roles")

    @classmethod
    def poll(cls, context):
        st = state.get(context)
        return st is not None and bool(st.owner) and state.selected_variant(st) is not None

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self, title="Delete takes? Saving makes this permanent",
                                                          confirm_text="Delete")

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        variant = state.selected_variant(st, model)
        doomed = editing.clearable_takes(model, variant.category, self.include_assigned)
        for take in doomed:
            editing.remove_take(model, take)
            workspace.remove_action(take.id)
        if st.take in {take.id for take in doomed}:
            st.take = ""
        state.store(st, model)
        self.report({"INFO"}, f"Deleted {len(doomed)} takes")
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

    @classmethod
    def description(cls, context, properties):
        return {
            "candidate": "Under review: kept in the project but never exported to the game",
            "approved": "Ready for the game: needs a range and the role's measurement; only approved takes export",
            "rejected": "Kept for reference but never exported; delete it to remove it from the project",
        }[properties.approval]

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



class ANIMAUTH_OT_generate(_ProjectOperator):
    """Generate a grid of Kimodo samples for this role in the background"""

    bl_idname = "animation_authoring.generate"
    bl_label = "Generate Samples"
    bl_options = {"REGISTER"}

    role: bpy.props.StringProperty(name="Role", options={"HIDDEN", "SKIP_SAVE"})
    prompt: bpy.props.StringProperty(name="Prompt", options={"SKIP_SAVE"})
    duration: bpy.props.FloatProperty(name="Duration", default=8.0, min=0.5, max=60.0, unit="TIME_ABSOLUTE")
    samples: bpy.props.IntProperty(name="Samples", default=generation.SAMPLES, min=1, max=16)
    seed: bpy.props.IntProperty(name="Seed", default=0, min=0, description="0 picks a random seed",
                               options={"SKIP_SAVE"})
    use_constraints: bpy.props.BoolProperty(name="Use Recipe Constraints", default=True)
    use_poses: bpy.props.BoolProperty(
        name="Use Pose Constraints", default=True,
        description="Constrain the run to the full-body poses captured with the control rig")

    def invoke(self, context, event):
        st = state.require(context)
        variant = state.selected_variant(st)
        if variant is None:
            return {"CANCELLED"}
        recipe = categories.require(variant.category).recipes.get(self.role)
        if recipe is not None:
            self.prompt = recipe.prompt
            self.duration = recipe.duration
        return context.window_manager.invoke_props_dialog(self, width=420)

    def draw(self, context):
        layout = self.layout
        for name in ("prompt", "duration", "samples", "seed", "use_constraints"):
            layout.prop(self, name)
        stored = posing.pose_set(context)
        row = layout.row()
        row.enabled = bool(stored.poses)
        row.prop(self, "use_poses")
        if stored.poses:
            frames = ", ".join(map(str, stored.frames()))
            loop = "; the frame 0 pose also ends the clip" if stored.same_start_end else ""
            layout.label(text=f"Poses at frames {frames}{loop}", icon="ARMATURE_DATA")

    def execute(self, context):
        st = state.require(context)
        variant = state.selected_variant(st)
        if variant is None:
            return {"CANCELLED"}
        category = categories.require(variant.category)
        recipe = category.recipes.get(self.role)
        recipe_constraints = pose_constraint = None
        if self.use_constraints and recipe is not None and recipe.constraints is not None:
            recipe_constraints = recipe.constraints(self.duration)
        if self.use_poses:
            try:
                stored = control_rig.editable_pose_set(preferences.game_root(context), st.owner)
                fullbody = pose_constraints.fullbody_constraint(stored, self.duration)
            except Exception as error:  # noqa: BLE001 - reported to the author
                self.report({"ERROR"}, str(error))
                return {"CANCELLED"}
            pose_constraint = [fullbody] if fullbody is not None else None
        constraints = pose_constraints.merge(recipe_constraints, pose_constraint)
        try:
            # The grid previews on whichever reference character the panel shows; it decides nothing about the take.
            run = generation.new_run(st.owner, category.name, self.role, st.body, self.prompt, [self.duration],
                                     seed=self.seed or None, samples=self.samples, constraints=constraints,
                                     model=_model(context))
            directory = runs.start(context, run)
        except Exception as error:  # noqa: BLE001 - reported to the author
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.run = str(directory)
        st.sample = -1
        runs.sync(st, context)
        self.report({"INFO"}, f"Started run {run.id} (seed {run.seed})")
        return {"FINISHED"}


def _model(context) -> str:
    prefs = preferences.get(context)
    return prefs.model if prefs and prefs.model else generation.MODEL


class _RunOperator(_ProjectOperator):
    @classmethod
    def poll(cls, context):
        st = state.get(context)
        return st is not None and bool(st.owner) and bool(st.run)


class ANIMAUTH_OT_remove_run(_RunOperator):
    """Delete the selected run and its loaded samples, stopping it first. Takes picked from it stay in the project"""

    bl_idname = "animation_authoring.remove_run"
    bl_label = "Remove Run"
    bl_options = {"REGISTER"}

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        st = state.require(context)
        try:
            runs.remove(context, st.owner, st.run)
        except Exception as error:  # noqa: BLE001 - reported to the author
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.run, st.sample = "", -1
        runs.sync(st, context)
        return {"FINISHED"}


class ANIMAUTH_OT_clear_runs(_ProjectOperator):
    """Delete this project's finished runs and their loaded samples. Takes picked from them stay in the project"""

    bl_idname = "animation_authoring.clear_runs"
    bl_label = "Clear Runs"
    bl_options = {"REGISTER"}

    keep_picked: bpy.props.BoolProperty(
        name="Keep Runs With Picked Takes", default=True, options={"SKIP_SAVE"},
        description="Keep runs that a take of the project was picked from, to compare other samples later")

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(
            self, title="Delete finished runs? Their samples cannot be recovered", confirm_text="Delete")

    def execute(self, context):
        st = state.require(context)
        model = state.parsed(st)[0]
        removed = 0
        try:
            for directory in runs.clearable(context, st.owner, model, self.keep_picked):
                runs.remove(context, st.owner, directory)
                removed += 1
        except Exception as error:  # noqa: BLE001 - reported to the author
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        finally:
            runs.sync(st, context)
        self.report({"INFO"}, f"Deleted {removed} runs")
        return {"FINISHED"}


class ANIMAUTH_OT_cancel_run(_RunOperator):
    """Stop the selected run"""

    bl_idname = "animation_authoring.cancel_run"
    bl_label = "Cancel Run"

    def execute(self, context):
        runs.cancel(state.require(context).run)
        return {"FINISHED"}


class ANIMAUTH_OT_open_grid(_RunOperator):
    """Watch the selected run's sample grid in the system video player"""

    bl_idname = "animation_authoring.open_grid"
    bl_label = "Watch Sample Grid"

    def execute(self, context):
        grid = generation.RunLayout(Path(state.require(context).run)).grid
        if not grid.is_file():
            self.report({"ERROR"}, "The run has no sample grid yet")
            return {"CANCELLED"}
        bpy.ops.wm.path_open(filepath=str(grid))
        return {"FINISHED"}


class ANIMAUTH_OT_load_samples(_RunOperator):
    """Load the selected run's samples into the workspace"""

    bl_idname = "animation_authoring.load_samples"
    bl_label = "Load Samples"

    def execute(self, context):
        try:
            loaded = runs.load_samples(state.require(context).run)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Loaded {len(loaded)} samples")
        return {"FINISHED"}


class ANIMAUTH_OT_preview_sample(_RunOperator):
    """Preview a loaded sample on the workspace rigs"""

    bl_idname = "animation_authoring.preview_sample"
    bl_label = "Preview Sample"
    bl_options = {"REGISTER", "INTERNAL"}

    sample: bpy.props.IntProperty(min=0)

    def execute(self, context):
        st = state.require(context)
        try:
            runs.preview_sample(st.run, self.sample)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.sample = self.sample
        return {"FINISHED"}


class ANIMAUTH_OT_pick_sample(_RunOperator):
    """Copy the selected sample into the project as a candidate take"""

    bl_idname = "animation_authoring.pick_sample"
    bl_label = "Pick Sample"
    bl_options = {"REGISTER", "UNDO"}

    body: bpy.props.EnumProperty(name="Use For", items=TAKE_BODIES, default=manifest_module.BOTH,
                                 options={"SKIP_SAVE"},
                                 description="Which characters play the take: both, or only female or male ones")
    take_id: bpy.props.StringProperty(name="Take ID", description="Leave empty to use the id shown, derived from "
                                      "the variant, role and body", options={"SKIP_SAVE"})

    def _default_id(self, context, model) -> str:
        st = state.require(context)
        variant = state.selected_variant(st, model)
        run = generation.load_run(Path(st.run))
        return editing.default_take_id(model, run.category, variant.id if variant else run.category, run.role,
                                       self.body)

    def invoke(self, context, event):
        st = state.require(context)
        if st.sample < 0:
            self.report({"ERROR"}, "Preview a sample first")
            return {"CANCELLED"}
        return context.window_manager.invoke_props_dialog(self)

    def draw(self, context):
        layout = self.layout
        layout.prop(self, "body")
        layout.prop(self, "take_id", placeholder=self._default_id(context, state.parsed(state.require(context))[0]))

    def execute(self, context):
        st = state.require(context)
        if st.sample < 0:
            return {"CANCELLED"}
        model = state.editable(st)
        try:
            take_id = self.take_id or self._default_id(context, model)
            take = runs.pick(model, st.owner, st.run, st.sample, self.body, take_id)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.take = take.id
        state.store(st, model)
        _sync_preview(st)
        return {"FINISHED"}


class ANIMAUTH_OT_prepare_loop(_ProjectOperator):
    """Make a seamless loop take from the timeline preview range (or the range) of the selected idle take"""

    bl_idname = "animation_authoring.prepare_loop"
    bl_label = "Prepare Loop"
    bl_options = {"REGISTER", "UNDO"}

    width: bpy.props.IntProperty(name="Crossfade Frames", default=30, min=3, max=240)
    search: bpy.props.IntProperty(name="Search Frames", default=0, min=0, max=120,
                                  description="Move the loop ends by up to this many frames to find a better seam")

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        take = state.selected_take(st, model)
        if take is None:
            self.report({"ERROR"}, "Select an idle loop take first")
            return {"CANCELLED"}
        action = workspace.take_actions().get(take.action)
        selected = workspace.preview_range(action) if action is not None else None
        try:
            variant = state.selected_variant(st, model)
            derived, summary = idle.prepare_loop(model, st.owner, take, selected, self.width, self.search,
                                                 variant_id=variant.id if variant else "")
        except (idle.IdleError, ValueError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.take = derived.id
        state.store(st, model)
        _sync_preview(st)
        self.report({"INFO"}, f"Loop {derived.id}: frames {summary['start']}-{summary['end']}, "
                              f"largest step {summary['largest_step_m'] * 1000:.1f} mm")
        return {"FINISHED"}


class ANIMAUTH_OT_measure_take(_ProjectOperator):
    """Measure the selected locomotion take over a proposed range or the timeline preview range"""

    bl_idname = "animation_authoring.measure_take"
    bl_label = "Measure Take"
    bl_options = {"REGISTER", "UNDO"}

    use_timeline: bpy.props.BoolProperty(
        name="Use Timeline Range", default=False,
        description="Measure the timeline preview range instead of proposing a cycle or turn episode")

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        take = state.selected_take(st, model)
        if take is None or take.category != "locomotion":
            self.report({"ERROR"}, "Select a locomotion take first")
            return {"CANCELLED"}
        selected = None
        if self.use_timeline:
            action = workspace.take_actions().get(take.action)
            selected = workspace.preview_range(action) if action is not None else None
            if selected is None:
                self.report({"ERROR"}, "Set a timeline preview range first")
                return {"CANCELLED"}
        try:
            record = locomotion.measure(take, selected)
        except (locomotion.LocomotionError, ValueError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        state.store(st, model)
        _sync_preview(st)
        if "period" in record:
            self.report({"INFO"}, f"Cycle {take.range[0]}-{take.range[1]}: {record['period']} frames, "
                                  f"{record['speed']:.2f} m/s")
        else:
            self.report({"INFO"}, f"Turn {take.range[0]}-{take.range[1]}: "
                                  f"{record['signed_span_radians'] * 57.2958:.0f} degrees")
        return {"FINISHED"}


class ANIMAUTH_OT_gait_loop(_ProjectOperator):
    """Make a seamless walk loop take of several strides from the selected gait take, blending the seam"""

    bl_idname = "animation_authoring.gait_loop"
    bl_label = "Make Seamless Walk Loop"
    bl_options = {"REGISTER", "UNDO"}

    width: bpy.props.IntProperty(name="Crossfade Frames", default=15, min=3, max=120,
                                 description="Frames blended on each side of the seam")
    use_timeline: bpy.props.BoolProperty(
        name="Use Timeline Range", default=False,
        description="Loop the timeline preview range instead of proposing the longest run of whole strides")

    def execute(self, context):
        st = state.require(context)
        model = state.editable(st)
        take = state.selected_take(st, model)
        if take is None or take.category != "locomotion":
            self.report({"ERROR"}, "Select a locomotion gait take first")
            return {"CANCELLED"}
        selected = None
        if self.use_timeline:
            action = workspace.take_actions().get(take.action)
            selected = workspace.preview_range(action) if action is not None else None
            if selected is None:
                self.report({"ERROR"}, "Set a timeline preview range first")
                return {"CANCELLED"}
        try:
            variant = state.selected_variant(st, model)
            derived, summary = gait_loop.prepare_loop(model, st.owner, take, selected, self.width,
                                                      variant_id=variant.id if variant else "")
        except (gait_loop.GaitLoopError, ValueError) as error:
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        st.take = derived.id
        state.store(st, model)
        _sync_preview(st)
        strides = f"{summary['strides']} strides" if summary["strides"] else "strides unknown"
        self.report({"INFO"}, f"Walk loop {derived.id}: {strides}, {summary['period']} frames "
                              f"(source {summary['start']}-{summary['end']}), travel {summary['travel_m']:.2f} m, "
                              f"{summary['speed']:.2f} m/s")
        return {"FINISHED"}


CLASSES = (
    ANIMAUTH_OT_open_project,
    ANIMAUTH_OT_save_project,
    ANIMAUTH_OT_add_variant,
    ANIMAUTH_OT_edit_variant,
    ANIMAUTH_OT_remove_variant,
    ANIMAUTH_OT_select_variant,
    ANIMAUTH_OT_select_take,
    ANIMAUTH_OT_play_take,
    ANIMAUTH_OT_show_body,
    ANIMAUTH_OT_import_take,
    ANIMAUTH_OT_remove_take,
    ANIMAUTH_OT_clear_takes,
    ANIMAUTH_OT_rename_take,
    ANIMAUTH_OT_set_range,
    ANIMAUTH_OT_set_approval,
    ANIMAUTH_OT_assign_take,
    ANIMAUTH_OT_unassign_take,
    ANIMAUTH_OT_generate,
    ANIMAUTH_OT_remove_run,
    ANIMAUTH_OT_clear_runs,
    ANIMAUTH_OT_cancel_run,
    ANIMAUTH_OT_open_grid,
    ANIMAUTH_OT_load_samples,
    ANIMAUTH_OT_preview_sample,
    ANIMAUTH_OT_pick_sample,
    ANIMAUTH_OT_prepare_loop,
    ANIMAUTH_OT_measure_take,
    ANIMAUTH_OT_gait_loop,
)
