# Developer Tools: Animation Authoring

This page belongs to [Developer Tools](index.md). It covers how the animation authoring tool produces every idle and
locomotion variant the [animation catalogue](../character-movement.md#animation-catalogue) uses: projects and their
owners, the project format and its export to Godot, generation, the idle and locomotion workflows, posing with a
control rig, and the MotionBricks rig data. The
[Animation Authoring README](../../../tools/animation-authoring/README.md) is the manual; the
[animation asset guide](../../../game/assets/animations/README.md) is the author's guide to selecting variants in
templates.

Artists and content-pack authors must get from a text prompt to an approved take in one place, without hand-written
records, per-character exports or code changes. Runtime use belongs elsewhere: [Character
Movement](../character-movement.md) owns roles, phase, the catalogue and transitions, and the
[shared motion runtime](../player-movement.md#shared-motion-runtime) owns presentation. The tool's job is to deliver
approved SOMA motion with truthful provenance and measurements, never proof that it looks right at runtime.

## Structure

- **One tool root.** `tools/animation-authoring/` holds a Blender extension, a UI-free core library, thin command
  wrappers, an external GDScript validation command, the native-rest derivation, tests and the README, under the
  [Tool Layout](index.md#tool-layout).
- **Core without Blender.** All authoring logic lives in the core, which imports no Blender UI. Parts that do not
  touch Blender data, such as the manifest, owner discovery, paired saves, generation runs and measurements on
  sampled motion, run without Blender. The extension adds panels, operators and preferences that call the core.
- **Per-machine settings.** The game directory, the `kimodo_gen` executable, offline mode, the model and render
  parallelism live in the extension preferences; command wrappers take them as arguments. None are read from the
  repository.
- **Boundary.** The tool writes only owners' project files, its workspace and the rig data under
  `game/assets/animations/motionbricks/`. It never edits scenes, templates or import settings; selecting variants in
  templates is the author's job. Blender-side code never writes Godot resources: the game-side import step does that.

## Projects and Owners

- **Owners.** The core game and each content pack. Each owner has at most one animation project, found by location
  alone: `game/assets/animations/animations.{blend,json}` for the core game and
  `game/content/<pack>/animations/animations.{blend,json}` for a pack. A project's owner follows from where it is,
  never from a manifest field, and no tool code, test or fixture names a specific pack. The tool can create a
  missing project.
- **The pair.** A project is an action-only `.blend` and its JSON manifest, always written together. A save stages
  and validates both, then replaces the `.blend` first and the manifest last, so a failure keeps the previous pair.
  On opening, the tool reports Actions the manifest does not reference and takes whose Action is missing, which an
  interrupted save leaves behind; it never treats an unreferenced Action as a take.
- **Terms.** A *category* (`idle`, `locomotion`) has its own workflow and *roles*. A *variant* is one selectable
  animation in a category. A *take* is one generated, imported, derived or authored motion for a role and body type
  (`female`, `male`, or `both`). The candidates of one generation run are its *samples*. A project is never called
  an animation library: that name is Godot's.

## Project Format

- **Blend file.** One canonical SOMA armature, `Kimodo_Source`, and one Action per take, named `take.<take id>`. No
  character meshes, materials, textures, linked data or control rigs. Each Action keeps its full chronology; an
  approved range selects from it and never crops it. A new project's rig is built from the calibrated setup's SOMA
  source with the calibration helpers removed, so no checked-in clean rig is an input.
- **Manifest.** UTF-8 JSON, schema `animation_project_v1`, with stable key order so it diffs cleanly. Unknown,
  missing or repeated fields are errors. It holds variants, in catalogue order, and takes.
- **Variants.** Category, id, tags, description and a body map per role. Ids follow `<name>[_<qualifiers>]` and
  never name a body type; (category, id) is unique. Tags are short words for agents; the description is a visible
  account in observer wording. A body map names a `female` and a `male` take, or one `both` take.
- **Takes.** Id, category, role, body, provenance, frame count and rate, a half-open approved range, approval
  (`candidate`, `approved`, `rejected`) and the role's measurement record. Provenance is one of `generated` (prompt,
  seed, durations, constraints, model, steps and sample), `imported` (file and Action), `derived` (source take,
  range and operation) or `authored`.
- **Measurements.** Each declares its range repeatable. A *gait cycle* records period, travel and facing change and
  physical reference speed with direction, and no expected foot phases. A *turn reference* records the measured
  signed span, duration, representative angular rate, each foot's lift, toe and recovery landmarks with phase and
  angular progression, and its conventions. An *idle loop* records nothing further.
- **Validity.** A body-map entry is usable when its take exists, matches category, role and body, is approved and
  has a range inside its Action. A variant supports a body when every role has a usable take for it. Validation
  never writes files; the manifest checks run without Blender.

## Godot Import

The game-side import step under `game/assets/animations/import/` is the only path from a project to the runtime.

- **Recognition.** A generic post-import plugin runs on every `animations.blend` that has a sibling manifest, so a
  content pack's project imports correctly with no per-file import settings.
- **Output.** Godot's own `.blend` import yields each take Action as an `Animation` on a SOMA skeleton. The step
  keeps each variant's usable takes for the bodies it supports, trimmed to their approved ranges, and drops
  candidate, rejected and unreferenced takes and variants supporting no body, reporting each. It attaches the
  metadata the runtime needs: category, id, tags, description, each Animation's role and body, and its measurements.
- **Loop mode is presentation.** Idle loops and gait cycles loop and turn episodes do not, but repetition comes
  from the measurement record, never the loop mode.
- **Fail whole.** A malformed manifest fails the import with a diagnostic naming the owner and field, and leaves no
  partial catalogue. The runtime never reads the manifest; exported builds carry only the imported resources.

## Motion Source and Preview

- **SOMA only.** All motion is on the canonical Kimodo SOMA skeleton and independent of any character, so one take
  serves every character of its body type.
- **Preview bodies.** The calibrated female and male setups under `game/assets/animations/authoring/reference/` are
  linked read-only into a tool-managed workspace scene as library overrides. The tool never saves or modifies them,
  and their data never enters a project or the import output.
- **Calibration.** Each setup records its body's calibration in `_RET` helper bones, matched to SOMA at the
  shoulders, thumbs and legs, so one SOMA motion reads the same on both bodies in Blender and in Godot's live
  retarget. Calibration changes are deliberate edits outside the tool. A take may not animate the `_RET` or `_LOOK`
  helpers.
- **Visual authority.** Blender previews are checks; Godot native playback is the reference (see
  [Native Presentation](../player-movement.md#native-presentation)).

## Categories

Each category is a plug-in to the core. It declares its roles and which bodies each needs, recipe templates per role
(prompt, durations and constraints), per-role checks and measurements, any extra variant metadata, and what the
import needs from its takes. The extension shows one workflow panel, for the selected variant's category. A new
category adds a plug-in and its panel without changing other categories or the shared take, approval and project
machinery. Idle has one role, `loop`; locomotion has the eight roles of
[Locomotion Sources](../character-movement.md#locomotion-sources).

## Generation Runs

- **One role per run.** The tool runs `kimodo_gen` as a background subprocess, offline by default, producing several
  samples from an editable recipe; Blender stays responsive and the run can be cancelled. Multi-role runs are not a
  supported workflow.
- **Sample grid.** Each sample is rendered on the chosen body in a background Blender and the previews are tiled
  into a grid, 3×3 by default. The chosen body is for preview only and decides nothing about the take.
- **Workspace.** Runs, samples, logs and grids live in an ignored per-machine workspace under `game/temp/`. Picking
  a sample copies it into the project as a candidate take with `generated` provenance; nothing in the project
  refers to the workspace. An existing SOMA motion can be imported as a take instead.
- **Approval.** Approval is a human decision in the tool, recorded with the range in the manifest; checks support it
  and never grant it. Rejected and candidate takes stay in the project until deleted and never reach the runtime.

## Idle Workflow

- **Loop preparation** makes a new `derived` take from a chosen range of a source take, which stays untouched. It
  closes the seam by crossfading the range's end into the take's own continuation, so motion across the wrap comes
  from generated frames. It refuses root travel, seams needing large per-channel corrections and foot drift.
- **Settled start.** An idle starts on a settled pose, because its first frames are its transition target, and has
  no entry or exit markers.

## Locomotion Workflow

- **Recipes.** Each role is generated in its own run, constrained only at the root: a straight path with a fixed
  heading for gait roles, and a held root with a turning heading for turns. Sidestep recipes also pin alternating
  feet, kept above the floor so feet do not sink. Full-body poses are avoided because they drag a whole take towards
  one posture.
- **Proposals.** For gait roles the tool proposes one complete cycle from the middle of the take, where the start-up
  transition has worn off, and measures it. For turn roles it proposes the turn episode nearest the middle and
  measures that take's own turn reference, so female and male takes are measured separately. Turn measurements are
  never authored by hand.
- **Author decides.** Proposals are suggestions; the author confirms or measures another range. Measuring changes no
  pose, and checks never repair gait, plant feet or invent steps.
- **Seamless walk loops.** Because one repeated stride reads as mechanical, a gait take can be turned into a
  `derived` loop of several whole strides from its middle. The seam crossfades every bone into the take one loop
  period away, with the travelling bone blended in world space against the loop's planar travel and yaw. The loop
  carries its own gait cycle measurement over the whole range, so the game repeats it as one unit.

## Control Rig and Pose Constraints

When a prompt alone does not give the wanted motion, the author poses SOMA by hand and Kimodo generates around it.

- **Workspace only.** The tool fits a Rigify rig to SOMA as a workspace object. It drives a workspace copy of
  `Kimodo_Source`, never the project rig, and never drives calibration helpers. Both preview bodies follow the copy.
  The rig, its keys and captured poses are kept in the workspace under `game/temp/` and never saved into the project
  or exported.
- **Captured poses.** Adding a pose reads the evaluated SOMA pose at a clip frame: every joint's local rotation and
  the hips position, in Kimodo's axes. Captured poses go into a run as one full-body constraint after the recipe's
  own, and are recorded in each picked take's provenance like any other generation input. A pose beyond the run's
  last frame refuses the run rather than being dropped.
- **Intended scope.** The rig is also meant to author root paths and end-effector pins, and to bake hand-keyed motion
  into `authored` takes (see [Current Gaps](#current-gaps)).

## Rig Data

The tool owns the read-only export of the shared rig data the runtime reads from
`game/assets/animations/motionbricks/`. Each export validates, publishes atomically and, on unchanged inputs,
reproduces the committed bytes; none modifies its inputs.

- **`poses.json`.** The canonical SOMA skeleton's names, parents and rests from the calibrated female setup, with the
  hashes of the setup and the MakeHuman bone map. It holds no animation samples.
- **`model-frames.json`.** Kimodo's named SOMA 77-joint frame offsets, not a substitute rest.
- **Native source rests.** An external GDScript derives each body's source rest for the live retarget from
  `poses.json`, the semantic body map and frozen donor bind data, calibrating the shoulder line and thumb so both
  bodies match their calibrated Blender setups (see [Native Presentation](../player-movement.md#native-presentation)).

## Validation

- **Project validation.** A command validates every discovered project, or one manifest, without Blender.
- **Catalogue validation.** An external GDScript command runs the game's own catalogue validation on imported
  projects and composed character templates, without starting a character scene or writing files (see
  [Animation Catalogue](../character-movement.md#animation-catalogue)).

## Current Gaps

- **No control-rig baking.** Hand-keyed control-rig motion cannot yet be baked into an `authored` take.
- **No root-path or pin capture.** The control rig captures only full-body poses; root paths and end-effector pins
  come from the locomotion recipes, not from posing.
- **Actual-rig evidence.** Temporal evidence of the shipped `default` idle and locomotion on both reference bodies,
  in Godot native playback, is not yet recorded.
- **Shoulder deformation.** At high arm elevation the MakeHuman meshes deform poorly at the shoulders: their skinning
  has no helper bones or corrective shapes, so a calibrated pose cannot fully hide it.

## Key Decisions

- **One project per owner.** Finding projects by location keeps content packs self-contained and lets templates name
  a project by path, with no registry to keep in step.
- **Manifest beside the blend.** Metadata in JSON stays readable and diffable without Blender, while Actions stay
  where Blender and Godot's importer already handle them.
- **Import, don't export.** Letting Godot's own `.blend` import produce the Animations, with a post-import step for
  selection and metadata, avoids a second exporter and keeps every project, including a pack's, importing alike.
- **SOMA, not characters.** Storing motion on the canonical skeleton and retargeting live makes one take serve every
  character of a body type, and keeps character data out of content.
- **Approval in the tool.** Recording approval and range in the manifest replaces external records and hash locks;
  any later edit is visible in the diff.
- **Propose, then confirm.** The tool finds cycles and turn episodes because doing it by hand is slow and
  inconsistent, but the author decides, so a detector's mistake never ships unseen.

## Constraints

- Calibrated setups and other inputs are never modified; project data never contains characters, control rigs or
  workspace references.
- A failed operation leaves the project unchanged and says why; a missing Kimodo setup fails clearly.
- Generated and imported data is never hand-edited to hide a mismatch.
- Temporary output stays under `game/temp/`, as `AGENTS.md` requires.

## External Dependencies

- **Blender** with the bundled Rigify add-on: the extension, previews, sample rendering and the control rig.
- **Kimodo** (`kimodo_gen`): motion generation and the SOMA skeleton definition, in a per-machine environment.
- **ffmpeg**: tiling sample grids.
- **Godot (`godot-mono`)**: the import step, catalogue validation and native-rest derivation.

## Verification

- Core tests run without Blender: manifest round trip and every rejection, owner discovery by location, paired saves
  keeping the previous pair on failure, recipe and provenance capture, cycle proposal, loop preparation, walk loops
  and turn measurement on fixture motion.
- Headless Blender tests cover project creation, take import and Action naming, linking the setups without changing
  them, refusing helper-animating takes, and saved projects free of character and control-rig data.
- Generation tests use a stub for `kimodo_gen`, needing no model or network; captured poses match the evaluated SOMA
  pose at their frames and appear in picked takes' provenance.
- A cache-free import of fixture projects, including a fixture pack's, yields only approved takes trimmed to their
  ranges, with their loop modes and measurements, and reports what it dropped.
- Rig-data exports reproduce the committed files without modifying their inputs.
