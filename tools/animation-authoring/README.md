# Animation Authoring Tool

Authors every animation in AlleyCat: generating Kimodo takes, picking and approving them, and organising them into
animation projects. The contract is [TOOL-ANIM](../../specs/tooling/animation-authoring/index.md); the project file
format is [Animation Project Format](../../specs/tooling/animation-authoring/project-format.md).

## Layout

| Path | Purpose |
| --- | --- |
| `animation_authoring/` | The Blender extension package. Importing it never imports Blender. |
| `animation_authoring/core/` | UI-free core: manifest model, categories, editing, project discovery and paired saves. |
| `animation_authoring/blender/` | Blender layer: workspace scene, operators, panels and preferences. |
| `commands/` | Thin command-line wrappers over the core, for automation and checks. |
| `godot/commands/` | External GDScript commands run inside the game project, such as catalogue validation. |
| `native-rest/` | Per-body source rest derivation for the live retarget, with its frozen donor data. |
| `tests/` | Core tests that run without Blender, and headless Blender tests (skipped without Blender). |

## Animation Projects

Each owner has at most one project, found by location only:

| Owner | Project |
| --- | --- |
| The core game | `game/assets/animations/animations.blend` and `animations.json` |
| A content pack | `game/content/<pack>/animations/animations.blend` and `animations.json` |

The `.blend` holds one `Kimodo_Source` armature and one Action per take, named `take.<take id>`. The manifest
(`animation_project_v1`) holds the variants and takes. The two files are always written together: the core stages
both beside the project, validates them, then replaces the `.blend` first and the manifest last, so a failure keeps
the previous pair.

### Manifest Shape

```json
{
  "schema": "animation_project_v1",
  "variants": [
    {
      "category": "idle",
      "id": "default",
      "tags": ["calm"],
      "description": "stands calmly, breathing slowly",
      "roles": {"loop": {"female": "idle_default_female", "male": "idle_default_male"}}
    }
  ],
  "takes": [
    {
      "id": "idle_default_female",
      "category": "idle",
      "role": "loop",
      "body": "female",
      "provenance": {"kind": "generated", "prompt": "...", "seed": 1, "durations": [10.0],
                     "model": "Kimodo-SOMA-RP-v1", "diffusion_steps": 100, "sample": 3},
      "frames": {"count": 300, "rate": 30},
      "range": [0, 240],
      "approval": "approved",
      "measurements": {"idle_loop": {}}
    }
  ]
}
```

- A role's body map uses `female` and `male` keys, or a single `both` key.
- `range` is a half-open range of sample indices into the take's Action; it may be `null` until the take is approved.
- `provenance.kind` is `generated`, `imported` (`file`, `action`), `derived` (`take`, `range`, `operation`) or
  `authored` (`range`, optional `take`). `constraints` is optional for generated takes.
- `measurements` holds the record of the role's category: `idle_loop`, `gait_cycle` or `turn_reference`.

Unknown, missing or repeated fields are errors.

## Categories

| Category | Roles |
| --- | --- |
| `idle` | `loop` |
| `locomotion` | `forward`, `backward`, `left_noncross`, `right_noncross`, `left_cross`, `right_cross`, `left_turn`, `right_turn` |

## Blender Extension

The `animation_authoring/` package is a Blender extension (`blender_manifest.toml`). Install it by linking the
directory into a local extension repository, so Blender always runs the checkout's code:

1. In *Preferences → Get Extensions → Repositories*, add a **Local** repository and note its directory.
2. Link the package into it, from the repository root:
   `ln -s "$PWD/tools/animation-authoring/animation_authoring" <repository>/animation_authoring`.
3. Restart Blender (or refresh the repository) and enable **AlleyCat Animation Authoring**.

The extension's preferences hold per-machine settings: the game directory, the `kimodo_gen` executable, offline mode,
the Kimodo model and how many preview renders run in parallel. None of these are stored in the repository. A linked
install detects the game directory from the checkout. *Install from Disk* on a zip also works, but the copy cannot
find the checkout, so set **Game Directory** (or `ANIMATION_AUTHORING_GAME_ROOT`); the preferences warn while it is
missing. Generation also needs `ffmpeg` on `PATH` to tile sample grids.

The **Animation** tab of the 3D view sidebar has these panels:

- **Animation Project:** open or create the project of the core game or a content pack, **Save Project** (which
  writes `animations.blend` and `animations.json` together; Blender's own *File → Save* is not needed), switch the
  preview body, and see validation issues.
- **Variants:** list, add, edit and remove variants.
- **One workflow panel for the selected variant's category:** one box per role. **Used by <variant>** lists the take the
  selected variant uses for each body (*Female: <take>*, *Male: <take>*, or *Both: <take>*), or *none* with a hint to
  pick, generate or import one; **Not usable yet** marks an entry whose take cannot reach the game yet (for example
  because it is not approved), and its **X** clears the entry. **Unused takes** lists the role's takes no variant uses,
  ready to be used. Takes of other variants stay under a collapsed **Used by other variants** line, each labelled with
  its variant. Every take shows its status icon (candidate, approved or rejected). Clicking a take selects it, switches
  to the matching character, and loops the take over its range. The selected take opens its details in place: rename,
  frames and range, provenance, measurements, **Use Preview Range**, the status buttons, **Use for <body>** (assigns it
  to the role) and **Delete Take**, followed by the category's own steps for it (see below). *Candidate* takes are under
  review, *approved* takes (which need a range and the role's measurement) are the only ones exported to the game, and
  *rejected* takes stay in the project for reference until deleted. **Import Take** and **Clear Takes** (by default only
  takes no variant uses) sit at the bottom of the panel. **Generate…** beside each role opens the run dialog, where the
  prompt (prefilled from the role's recipe), duration, sample count and seed are set. The sample grid previews on the
  character the Female/Male toggle shows; that choice decides nothing about the take. When picking a sample, **Use For**
  decides which characters play the take: *Both* (the default) for ungendered motion, or *Female* or *Male* for one
  gender's take of a role.
- **Generation Runs:** a list of the owner's runs, newest first, with each run's role, body, prompt and state
  (running, ready, failed or cancelled). The selected run shows its progress, cancelling, the sample grid, loading
  samples into the workspace, previewing one, and picking it as a take. **Remove Run** deletes the selected run
  (stopping it first when it is running) and **Clear Runs** deletes every finished run, by default keeping runs that
  a take was picked from. Both delete the run's workspace directory and its loaded samples; picked takes are copies in
  the project and are unaffected.

Opening a project builds the *Animation Workspace* scene. The project's `Kimodo_Source` rig lives in its own
*Animation Project* scene; the female and male calibrated setups are linked read-only as library overrides for preview
and are never modified. Saving writes only the project scene and the take Actions, so the `.blend` carries no
characters. A new project's rig is built from the calibrated setup's SOMA source with the calibration helpers removed.
Takes may not animate the `_RET` or `_LOOK` helpers.

### Generation Runs

A run generates one role: `kimodo_gen` runs as a background subprocess (offline unless the preferences allow
downloads) with the category's recipe prompt, duration and constraints, which the dialog lets you change. Each sample
is rendered on the chosen calibrated body in a background Blender, and the previews are tiled into a grid (3×3 for the
default nine samples) filled column first: samples 00, 01 and 02 run down the first column, and the panel's sample
buttons follow the same order. Everything a run produces stays in the per-machine workspace,
`game/temp/animation-authoring/<owner>/runs/<run>/`: `run.json` (prompt, durations, seed, model, steps, constraints),
the Kimodo output, logs, previews and `grid.mp4`. Loaded samples are workspace Actions named `sample.<run>.<NN>` that
are never saved. Picking one copies it into the project as a candidate take whose `generated` provenance records the
run and sample index.

### Posing With the Control Rig

When the prompt alone does not produce the motion you want, pose SOMA by hand and let Kimodo generate around the pose.
The **Pose Constraints** panel (any category) works like this:

1. **Show Control Rig** generates a Rigify rig fitted to SOMA (enabling the bundled Rigify add-on when needed), or
   reloads yours with its keys. The rig drives a workspace copy of `Kimodo_Source`, and both reference bodies follow
   that copy over any take they were previewing, so the character shows the pose. The timeline starts at frame 0:
   timeline frame N is frame N of the generated clip (30 fps).
2. Pose with the usual Rigify controls (IK hands and feet with their poles, torso, hips, chest, neck, head and finger
   masters; the arm and leg IK/FK switches appear in the rig's Rigify panel), keying them if you want several poses.
3. Go to the clip frame and press **Add Pose at Current Frame**. It captures the evaluated SOMA pose: every joint's
   local rotation and the Hips position, in Kimodo's axes. Adding at a frame that already has a pose replaces it.
   Captured poses are listed with buttons to go to their frame or remove them.
4. **Same Pose at Start and End** repeats the frame 0 pose at the clip's last frame, which suits idle loops; it needs
   a pose at frame 0.
5. **Generate…** includes the poses as one Kimodo `fullbody` constraint, after the recipe's own constraints, unless
   **Use Pose Constraints** is cleared in its dialog. A pose beyond the run's last frame refuses the run with a
   message naming the frame, rather than dropping it. The constraints go into the run's `constraints.json` and into
   the provenance of every take picked from the run.

**Hide Control Rig** writes the rig and its keys to the workspace file and removes the rig, the SOMA copy and the
bodies' constraints from the scene; the trash button next to it discards the rig and its keys instead, so the next
**Show Control Rig** builds a fresh rig. Captured poses stay either way, so you can generate with them while the rig is
hidden. Everything lives in the per-machine workspace, `game/temp/animation-authoring/<owner>/pose/`:
`control_rig.blend` (the rig and its keys) and `poses.json` (the captured poses). Saving the project never writes the
rig, its keys or the SOMA copy, and the project's `Kimodo_Source` never carries a constraint or driver from posing.
Calibration helpers (`_RET`, `_LOOK`) are never driven.

Rigify cannot solve a perfectly straight arm, and SOMA's T-pose arms are straight, so the rig's elbows sit 2 mm
behind SOMA's. SOMA copies the rig's rotations, so a bent arm's wrist can land a few millimetres from the IK target.

### Idle Loops

An idle variant has one `loop` role. Select a picked idle take, set the timeline preview range to the stretch to keep,
and press **Prepare Loop** in the take's details in the role box. The loop crossfades the end of the range into the take's own
continuation (the frames after the range, or before it when there are none), so the interior stays untouched and the
seam follows motion the model actually produced. Leave 30–60 frames of take after the range when you can; a range
without any context closes by spreading the gap over the whole loop. Preparation refuses takes with root travel, seams
needing large per-channel corrections, or foot drift. The result is a new `derived` candidate take covering the whole
loop with its `idle_loop` measurement, ready to approve and assign to a body.

### Locomotion

A locomotion variant has eight roles, each generated by its own run. The recipes constrain only the root: a straight
root path with a fixed heading for gait roles (forward and backward along +Z, sidesteps and crossovers along ±X), and
for turns a ±90° heading at the first and last frame with the root held in place between. Sidestep recipes also pin the
feet alternately, using stored poses that keep the pinned feet above the floor, so the character steps rather than
strafes. Full-body pose constraints are avoided because they drag the whole take towards one posture.

Select a picked take and press **Propose and Measure** in its details in the role box. Gait roles get the best
repeating cycle from the middle of the take (period, travel, facing, speed and direction); turn roles get the turn
episode nearest the middle and its turn reference (signed span, angular rate and each foot's lift, toe and recovery
landmarks). To override the proposal, set the timeline preview range and press **Measure Timeline Range**. Measuring
sets the take's range and measurement; approving the take then makes it usable.

A single measured stride repeats visibly. To loop several strides instead, select a generated or imported gait take
and press **Make Seamless Walk Loop** in the **Walk Loop** box. The tool finds the stride with the gait cycle search,
then proposes the longest whole number of strides in the take's middle (the first and last 1.5 s excluded) whose seam
matches best, letting each end move by up to three frames. **Loop Timeline Range** loops the timeline preview range
instead. Near the seam, every bone blends into the take one loop period earlier or later, over **Crossfade Frames** on
each side (15 by default), as idle loops do. The bone that carries the root travel (`Root` when its location moves,
otherwise `Hips`) blends in world space against the take moved by the loop's travel: a planar translation and a yaw,
averaged over the crossfade frames. The loop's last frame is its first moved by that travel, so each repeat continues
where the previous one ended.

The result is a derived take of the same role and body with operation `gait_loop`. Its range is the whole loop, and
its `gait_cycle` measurement covers that range, so the game repeats the loop as one unit and moves the character by
its travel. The take is named after its context, like an idle loop, and a source holding that name becomes
`<name>_raw`. The tool refuses turn roles, ranges that travel less than 10 cm or turn by more than 20°, and seams that
need more correction than the idle limits allow (the travelling bone may move by up to 5 cm). The report gives the
strides, frames and travel. Approve the loop and assign it to the role in place of the source take.

## Commands

Validate every discovered project, or one manifest:

```bash
python3 tools/animation-authoring/commands/validate_project.py --game-root game
python3 tools/animation-authoring/commands/validate_project.py --manifest path/to/animations.json
```

Validate imported projects and composed character templates with the game's catalogue validation (ANIM-003),
the same checks catalogue loading applies. Build the game (`dotnet build AlleyCat.sln`) and import the projects
(`godot-mono --headless --path game --xr-mode off --import`) first. Invalid defaults and body-type
incompatibility fail the command only with `--require-compatible`:

```bash
godot-mono --headless --xr-mode off --path game \
  --script "$PWD/tools/animation-authoring/godot/commands/validate_catalogue.gd" -- \
  --project=res://assets/animations/animations.blend \
  --template=res://assets/characters/templates/reference_female/reference_female_npc.tscn \
  --template=res://assets/characters/templates/reference_male/reference_male_npc.tscn \
  --require-compatible
```

### Rig Data

The runtime reads the canonical SOMA rig from `game/assets/animations/motionbricks/`. Both files are exported
read-only from their sources and published atomically after validation; rerunning either command on unchanged inputs
reproduces the committed bytes. `poses.json` comes from the calibrated female setup and records the hashes of the
setup and the MakeHuman bone map; `model-frames.json` comes from Kimodo's SOMA77 skeleton definition:

```bash
blender --background --factory-startup --python-exit-code 1 \
  --python tools/animation-authoring/commands/export_rig_data.py -- poses
~/workspace/kimodo-venv/bin/python tools/animation-authoring/commands/export_rig_data.py model-frames
```

The per-body source rests (`game/assets/animations/motionbricks/source-rest/{female,male}.tscn`) used by the live
retarget are derived from `poses.json`, the semantic map and the frozen donor bind data in `native-rest/`. The script
calibrates the shoulder line and the thumb so both bodies match the calibrated Blender setups:

```bash
godot-mono --headless --xr-mode off --path game -s "$(realpath tools/animation-authoring/native-rest/derive.gd)"
```

## Tests

```bash
cd tools/animation-authoring/tests && python3 -m unittest discover -s .
```
