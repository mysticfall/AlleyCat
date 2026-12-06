"""Export the canonical SOMA rig data the runtime reads (TOOL-ANIM TR14).

Poses, from the calibrated female setup's ``Kimodo_Source`` rig, run in Blender from the repository root:

    blender --background --factory-startup --python-exit-code 1 \\
        --python tools/animation-authoring/commands/export_rig_data.py -- poses

Model frames, from the installed Kimodo package, run with Kimodo's Python:

    <kimodo python> tools/animation-authoring/commands/export_rig_data.py model-frames

Neither export saves or modifies any input; the poses export checks the input hashes again before publishing.
"""

from __future__ import annotations

import hashlib
import sys
from pathlib import Path

TOOL_ROOT = Path(__file__).resolve().parents[1]
REPOSITORY = TOOL_ROOT.parents[1]
GAME = REPOSITORY / "game"
sys.path.insert(0, str(TOOL_ROOT))

from animation_authoring.core import rig_data  # noqa: E402

SETUP = "game/assets/animations/authoring/reference/female/kimodo_retarget_setup.blend"
BONE_MAP = "game/assets/characters/reference/skeleton_profiles/bone_map_makehuman.tres"
HELPER_SUFFIXES = ("_RET", "_LOOK")


def _hashes() -> dict[str, str]:
    return {path: hashlib.sha256((REPOSITORY / path).read_bytes()).hexdigest() for path in (SETUP, BONE_MAP)}


def poses() -> None:
    import bpy
    from mathutils import Matrix

    hashes = _hashes()
    bpy.ops.wm.open_mainfile(filepath=str(REPOSITORY / SETUP))
    bones = bpy.data.objects["Kimodo_Source"].data.bones
    names = [b.name for b in bones if not b.name.endswith(HELPER_SUFFIXES) and b.name != "Root"]
    parents = [names.index(bones[n].parent.name) if bones[n].parent and bones[n].parent.name in names else -1
               for n in names]
    # Blender is Z-up with forward -Y; the canonical frame is +Y up with forward +Z.
    axes = Matrix(((1, 0, 0), (0, 0, 1), (0, -1, 0)))
    rests = {n: bones[n].matrix_local.copy() for n in names}
    rest = []
    for index, name in enumerate(names):
        offset = rests[name].translation.copy()
        if parents[index] >= 0:
            offset -= rests[names[parents[index]]].translation
        rest.append([*(axes @ offset), 0.0, 0.0, 0.0, 1.0])
    data = {
        "names": names,
        "parents": parents,
        "rest": rest,
        "blenderRest": [[list(row) for row in rests[n]] for n in names],
        "sources": hashes,
    }
    if _hashes() != hashes:
        raise SystemExit("An input changed while it was read")
    rig_data.publish(rig_data.destination(GAME, rig_data.POSES), data, rig_data.POSES)
    print("Exported", len(names), "canonical joints")


def model_frames() -> None:
    from kimodo.skeleton.definitions import SOMASkeleton77

    skeleton = SOMASkeleton77()
    data = {"names": list(skeleton.bone_order_names), "offsets": skeleton.global_rot_offsets.tolist()}
    rig_data.publish(rig_data.destination(GAME, rig_data.MODEL_FRAMES), data, rig_data.MODEL_FRAMES)
    print("Exported", len(data["names"]), "model frames")


if __name__ == "__main__":
    kind = sys.argv[-1]
    {"poses": poses, "model-frames": model_frames}.get(kind, lambda: sys.exit(f"Unknown export {kind!r}"))()
