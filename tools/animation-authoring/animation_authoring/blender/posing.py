"""Operators for posing SOMA with the control rig and keeping the captured poses as full-body constraints."""
from __future__ import annotations

import bpy

from ..core import pose_constraints as poses
from . import control_rig, preferences, state, workspace


class _PoseOperator(bpy.types.Operator):
    @classmethod
    def poll(cls, context):
        return state.is_open(context)


class ANIMAUTH_OT_show_control_rig(_PoseOperator):
    """Pose SOMA with a Rigify control rig; the reference bodies follow it until the rig is hidden"""

    bl_idname = "animation_authoring.show_control_rig"
    bl_label = "Show Control Rig"
    bl_options = {"REGISTER"}

    @classmethod
    def poll(cls, context):
        return state.is_open(context) and not control_rig.is_shown()

    def execute(self, context):
        st = state.require(context)
        try:
            control_rig.show(preferences.game_root(context), st.owner)
        except Exception as error:  # noqa: BLE001 - reported to the author
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, "Timeline frame N is clip frame N: key the rig and add poses at their clip frames")
        return {"FINISHED"}


class ANIMAUTH_OT_hide_control_rig(_PoseOperator):
    """Keep the control rig and its keys in the workspace file and remove it from the scene"""

    bl_idname = "animation_authoring.hide_control_rig"
    bl_label = "Hide Control Rig"
    bl_options = {"REGISTER"}

    discard: bpy.props.BoolProperty(name="Discard Rig and Keys", default=False, options={"SKIP_SAVE", "HIDDEN"},
                                    description="Delete the rig's workspace file instead; captured poses stay")

    @classmethod
    def poll(cls, context):
        return state.is_open(context) and control_rig.is_shown()

    def invoke(self, context, event):
        if self.discard:
            return context.window_manager.invoke_confirm(
                self, event, title="Discard the control rig and its keys?", confirm_text="Discard")
        return self.execute(context)

    def execute(self, context):
        st = state.require(context)
        try:
            control_rig.hide(preferences.game_root(context), st.owner, discard=self.discard)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        state.preview_selected(st)
        return {"FINISHED"}


class ANIMAUTH_OT_save_control_rig(_PoseOperator):
    """Write the control rig and its keys to the workspace file now"""

    bl_idname = "animation_authoring.save_control_rig"
    bl_label = "Save Control Rig"

    @classmethod
    def poll(cls, context):
        return state.is_open(context) and control_rig.is_shown()

    def execute(self, context):
        try:
            path = control_rig.save(preferences.game_root(context), state.require(context).owner)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Saved {path}")
        return {"FINISHED"}


class ANIMAUTH_OT_add_pose(_PoseOperator):
    """Capture SOMA's posed rig at the current frame as a full-body pose constraint, replacing one at that frame"""

    bl_idname = "animation_authoring.add_pose"
    bl_label = "Add Pose at Current Frame"
    bl_options = {"REGISTER"}

    @classmethod
    def poll(cls, context):
        return state.is_open(context) and control_rig.is_shown()

    def execute(self, context):
        st = state.require(context)
        game_root = preferences.game_root(context)
        try:
            pose = control_rig.capture(game_root)
            stored = control_rig.editable_pose_set(game_root, st.owner)
            replaced = stored.add(pose)
            control_rig.store_pose_set(game_root, st.owner, stored)
            control_rig.save(game_root, st.owner)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        self.report({"INFO"}, f"{'Replaced' if replaced else 'Added'} the pose at frame {pose.frame}")
        return {"FINISHED"}


class ANIMAUTH_OT_remove_pose(_PoseOperator):
    """Remove the pose at this frame"""

    bl_idname = "animation_authoring.remove_pose"
    bl_label = "Remove Pose"
    bl_options = {"REGISTER", "INTERNAL"}

    frame: bpy.props.IntProperty(min=0)

    def execute(self, context):
        st = state.require(context)
        game_root = preferences.game_root(context)
        try:
            stored = control_rig.editable_pose_set(game_root, st.owner)
            if not stored.remove(self.frame):
                return {"CANCELLED"}
            control_rig.store_pose_set(game_root, st.owner, stored)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class ANIMAUTH_OT_clear_poses(_PoseOperator):
    """Remove every captured pose; the control rig and its keys stay"""

    bl_idname = "animation_authoring.clear_poses"
    bl_label = "Clear Poses"
    bl_options = {"REGISTER"}

    def invoke(self, context, event):
        return context.window_manager.invoke_confirm(self, event)

    def execute(self, context):
        st = state.require(context)
        game_root = preferences.game_root(context)
        try:
            stored = control_rig.editable_pose_set(game_root, st.owner)
            stored.poses.clear()
            control_rig.store_pose_set(game_root, st.owner, stored)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


class ANIMAUTH_OT_jump_to_pose(_PoseOperator):
    """Go to this pose's clip frame"""

    bl_idname = "animation_authoring.jump_to_pose"
    bl_label = "Go to Pose"
    bl_options = {"INTERNAL"}

    frame: bpy.props.IntProperty(min=0)

    def execute(self, context):
        workspace.workspace_scene().frame_set(self.frame)
        return {"FINISHED"}


class ANIMAUTH_OT_set_same_start_end(_PoseOperator):
    """End the clip on the pose at frame 0, for loops such as idles"""

    bl_idname = "animation_authoring.set_same_start_end"
    bl_label = "Same Pose at Start and End"
    bl_options = {"REGISTER", "INTERNAL"}

    use: bpy.props.BoolProperty(name="Use")

    def execute(self, context):
        st = state.require(context)
        game_root = preferences.game_root(context)
        try:
            stored = control_rig.editable_pose_set(game_root, st.owner)
            stored.same_start_end = self.use
            control_rig.store_pose_set(game_root, st.owner, stored)
        except Exception as error:  # noqa: BLE001
            self.report({"ERROR"}, str(error))
            return {"CANCELLED"}
        return {"FINISHED"}


def pose_set(context) -> poses.PoseSet:
    """The open project owner's captured poses; empty when they cannot be read."""
    st = state.get(context)
    if st is None or not st.owner:
        return poses.PoseSet()
    try:
        return control_rig.pose_set(preferences.game_root(context), st.owner)
    except (RuntimeError, OSError, poses.PoseError):
        return poses.PoseSet()


CLASSES = (
    ANIMAUTH_OT_show_control_rig,
    ANIMAUTH_OT_hide_control_rig,
    ANIMAUTH_OT_save_control_rig,
    ANIMAUTH_OT_add_pose,
    ANIMAUTH_OT_remove_pose,
    ANIMAUTH_OT_clear_poses,
    ANIMAUTH_OT_jump_to_pose,
    ANIMAUTH_OT_set_same_start_end,
)
