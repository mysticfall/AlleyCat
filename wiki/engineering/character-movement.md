# Character Movement

## Overview

Character movement walks non-player characters along the navigation map and animates their whole body while they
stand, walk and turn. Godot's navigation owns routes; the game turns the route into short future pose targets drawn
from approved locomotion takes; and MotionBricks, an in-process motion-generation model, connects the character's
actual displayed pose to those targets. Idles are SOMA takes shown through the same live retarget. A per-character
animation catalogue, built from animation projects, selects which idles and gaits a character can use, and the
character's mind can choose between them. The experience
it must deliver is on the [Character Movement game page](../game/character-movement.md).

## Design

### Parts

| Part                            | Role                                                                             |
|---------------------------------|----------------------------------------------------------------------------------|
| `INavigation` and `INavigator`  | The character-facing navigation capability: requests, status and outcomes.      |
| `NavigationBase`                | The capability over Godot's navigation agent: validation, routes, lifecycle.     |
| `MotionBricksNavigation`        | The shipped backend: generated locomotion, idles, bridges and variant control.   |
| Role selection                  | Chooses the locomotion role from remaining travel, realised motion and facing.   |
| Locomotion set                  | Eight role takes with measurements, sampled by a game-owned phase clock.         |
| `AnimationCatalogue`            | The character's composed idle and locomotion entries, views and defaults.       |
| `AnimationVariantLayer`         | One template's ordered add, remove and replace operations on the catalogue.      |
| `IAnimationVariantControl`      | Stance and gait preferences, the displayed entry and transition-started events.  |
| Mind integration                | `change_stance`, `change_gait`, the catalogue prompt section, status and sight.  |
| Navigation playtest             | The test scene, its destination controls and the automatic feedback recorder.    |

`INavigation`, `NavigationBase`, `AnimationCatalogue`, `AnimationVariantLayer`, animation projects and
`IAnimationVariantControl` are extension points or authoring surfaces. The NPC role templates install
`MotionBricksNavigation` as the character's navigation component; it is the normal movement path, not a diagnostic
controller beside it.

### Navigation Requests

A request is a destination transform, whose basis gives the terminal facing, its pace as a normalised speed, and an
optional ordered list of pass-through points (see [Current Gaps](#current-gaps) for pace). Validation happens before
anything changes:

- a non-finite destination or point is `Invalid`;
- a navigation map that has not synchronised yet is `NotReady`;
- a destination, or any leg of the pass-through chain, without a native path is `Unreachable`;
- a full store of unacknowledged outcomes is `OutcomeBackpressure`.

A refused request leaves any move under way untouched. An accepted request receives a stable identity. If a request
was active, it is superseded atomically and the new one starts from the current realised motion, without returning
to idle. Pass-through points are passed in order without stopping; arrival rules apply only at the destination. A
point the route passes outside its pass radius is recorded as missed, never backtracked for.

Every accepted request ends with exactly one terminal record, committed in order and held until a consumer
acknowledges it:

| Outcome      | Meaning                                                                                       |
|--------------|-----------------------------------------------------------------------------------------------|
| `Completed`  | The arrival sequence ended. Endpoint errors are diagnostics, not an arrival guarantee.         |
| `Failed`     | An ordinary failure (lost route, rejected result), or motion unavailable.                     |
| `Blocked`    | An obstruction stopped the walk (see [Current Gaps](#current-gaps)).                          |
| `Cancelled`  | An explicit stop, a disabled movement authority, owner removal or a reset, naming the source.  |
| `Superseded` | Replaced by a newer accepted request, naming the successor.                                   |

Each record carries the requested and realised transforms, planar and yaw errors, the configured tolerances and
signed margins, and the physics ticks of acceptance, last movement and commit. When the navigating node is removed,
active work is cancelled and retained records move to a surviving sink, so no outcome is lost with its owner. The
mind maps these records to its own outcomes and tells the character (see
[Awareness Of Space](awareness-of-space.md#outcomes)).

Two tolerances, exposed on the capability, give arrival its meaning. The destination distance decides when the
position counts as reached, which hands over from travel to any terminal turn. The facing tolerance decides whether
a remaining facing error needs a terminal turn at all. Both are recorded with every outcome and set its signed
margins, but neither gates completion: how close a character actually ends depends on the generated arrival, and
nothing corrects it afterwards. The destination and path distances are ordinary scene settings, which no backend
overwrites (see [Current Gaps](#current-gaps)).

### Route Following

Godot's `NavigationAgent3D` owns path selection, path-point progression and ordinary rerouting, including static
detours. The game adapts the current native path into animation targets; it never builds a substitute route, turn
arc or off-path guide, and accepts any path the navigation map produces without its own geometry or clearance
proofs.

- **Targets.** Each submission samples a short window of future source poses from the selected role, and places it
  at a distance ahead along the same ordered path. That distance comes from the agent's progress, the variant's
  physical reference speed, the requested normalised speed and the generation horizon. Placement fits the window
  with one common transform, preserving its uneven local motion, never per-frame clamping or constant-speed
  resampling. Targets follow path order through corners and pass-through points, without shortcuts.
- **Speed.** Each request's pace is a normalised speed, in (0, 1], relative to the selected variant's maximum. It
  changes target displacement, never playback time, and promises no measured speed (see
  [Current Gaps](#current-gaps)).
- **Generation.** MotionBricks takes four context frames of the character's realised pose and the four target
  frames, and returns a pose sequence that connects them. Playback starts the next submission shortly before the
  current sequence ends, so walking continues without a hold. A result is installed only if its request, route
  revision and role decision are still current; otherwise it is discarded and a fresh window is submitted.
- **Root motion.** The game owns actor yaw and moves the actor's collision root with `MoveAndCollide` by the
  generated planar travel, once. The same travel is removed from the source hips, so presentation does not apply it
  twice. Generated motion is presented through native retargeting and fed back from the final displayed pose,
  under the [Shared Motion Runtime](player-movement.md#shared-motion-runtime).
- **Feedback.** The next context comes from the realised pose observed after collision, IK and all skeleton
  modifiers, never from generated endpoints or predictions. The actor is never teleported into agreement.
- **Arrival.** On the final leg, once both the remaining distance and the facing error fall within what one window
  can cover, the backend submits an arrival bridge into the effective idle at the requested position and facing, and
  commits `Completed` when that bridge has played. A larger facing error left at the destination becomes a terminal
  turn.

### Role Selection

The backend selects a role before it builds each window, from the actual realised heading and motion, remaining
journey and destination distance, and desired facing. Each decision records its inputs, role and reason for
diagnostics.

- **Longer journeys** turn towards the route and walk `forward`, turning while stepping. Remaining journey, not the
  length of the next navigation-mesh edge, decides what is long, so short mesh segments never turn a long trip into
  a series of positioning moves.
- **Nearby positioning** moves directly relative to realised facing: `forward` or `backward` steps, or non-crossing
  sidesteps for mostly lateral displacement. A crossing lateral role is used only for a short, oblique move that
  keeps facing. A large facing error on anything but a very short move falls back to turning and walking forward.
- **Stability.** Configurable distance and angle bands with hysteresis keep choices from chattering. Hysteresis never
  delays replacement or cancellation, and never waits for a source cycle to finish. A changed decision invalidates
  incompatible queued or in-flight work, and a late result cannot restore the old role.
- **Terminal facing.** Once the position is reached, a remaining facing error selects a stationary turn.

### Terminal Facing Turns

A terminal turn is a finite plan bound to the unchanged request, the actual starting heading and the signed
remaining arc. It does not change routing and is never needed before departure.

- **Allocation.** The arc is split greedily into cycles of the selected turn source, each up to a shared maximum of
  120 degrees, then the remainder: 180 degrees becomes 120 plus 60, not a chain of receding small turns.
- **Angular mapping.** Within a cycle, each source sample's yaw change from cycle start is scaled by the allocated
  angle over the source's measured signed span, anchored at the planned start facing. Articulation and timing stay
  as authored, so a wider turn places the same foot-lift cues farther apart at the same pace. The player's
  stationary turns use the same mapping.
- **Actor facing.** During a turn cycle the game sets actor facing each tick from the mapped yaw at current planned
  progress, never from generated hips, whose orientation depends on the variant. Planned yaw is applied once.
- **Cue service.** Each cycle's foot-lift landmarks are served in order: the next submission waits until the current
  landmark has actually played. Planned phase is a plan coordinate, separate from elapsed time, horizon and
  generated duration. Each submission still uses actual realised context.
- **Finish.** After the last lift, the remaining mapped angle completes and an arrival bridge connects to the
  effective idle at the requested facing. The turn's own incidental translation never re-gates arrival.
- **Interruption.** Replacement, cancellation, a route or role change before consumption, collision and provider
  failure end the plan at once and truthfully; ordinary lookahead never abandons or skips its landmarks.

### Locomotion Sources

A locomotion set is one gait variant's eight role takes for one body type, as imported SOMA `Animation`s, each with
its own measurement record. All eight bind from the same variant, or loading fails.

- **Roles.** Eight roles: `forward`, `backward`, left and right non-crossing sidesteps, left and right crossing
  lateral travel, and left and right stationary turns. Sidesteps are repeatable positioning moves, not transitions.
  An unsupported role is declared, never relabelled.
- **Variants and stages.** Every variant, such as walking, crawling or limping, shares the same role structure, with
  one speed stage. Each gait role's measured cycle gives a physical reference speed and direction, distinct from
  phase-local velocity, so a crawl never inherits walking speed and a slow phase of a limp is not its full speed.
- **Turn metadata.** Each turn take carries its own measured turn reference: signed angular span, bounds, duration,
  representative rate and sign convention, and each foot's lift landmarks with their phase and angular progress.
  Female and male takes are measured separately. Missing cues are a coverage gap, never fabricated.
- **Dynamic windows.** Windows are four consecutive 30 Hz source frames at a future virtual phase, anywhere in a
  role's usable range, not fixed entry or exit indices.
- **Phase lifecycle.** The game owns variant, role, source phase and target selection; generation never advances
  them. Phase starts within an approved range and advances at source rate with elapsed time. A gait role repeats
  its approved cycle and a turn role its approved turn episode, raw and without boundary processing, accumulating
  each cycle's travel and facing; the measurement record, not the loop mode, declares repetition. A role, stage or
  variant change transfers compatible phase or initialises the new range from its measurements. An abandoned role
  stops advancing at once, and sample-ahead never commits future state.
- **Production.** Each role is its own take per body type, measured and approved in the
  [Animation Authoring](developer-tools/animation-authoring.md#locomotion-workflow) tool. A harmful cycle boundary
  is fixed by authoring a new take, never at import or runtime.

### Animation Catalogue

Each character has one catalogue of variant animations in two categories, `idle` and `locomotion`. Built-in VRIK,
player pose, hand and eye clips are not entries, and no runtime path special-cases an animation named `idle`.

- **Entries.** Each entry is a variant of an animation project, read from its imported resource: SOMA `Animation`s
  with category, id, tags for agents, an observer-worded description and per-role takes attached (see
  [Animation Authoring](developer-tools/animation-authoring.md#project-format)). Identity is (category, id); body
  type is not part of it. The runtime never reads a project's manifest.
- **Selection.** Only explicit template operations select entries, naming the core project or the active content
  pack's by canonical `res://` path. Neither pack activation nor directory contents add entries. Animations resolve
  inside the project's own content root; any other path is rejected by resolved ownership, not text prefix.
- **Layering.** Each template in a character's chain adds its own `AnimationVariantLayer`; a derived template never
  overrides a parent's. Layers apply from base to most derived, in declared order. *Add* names a whole project,
  optionally filtered by category and id, and appends absent keys in project order. *Remove* drops an inherited key.
  *Replace* drops an inherited key and appends the same key from a named project, in the replacing layer's order. A
  colliding add, two operations on one key in one layer, a filter matching nothing, a missing target or a mismatched
  replacement fails construction rather than publishing a partial catalogue. The catalogue is built once before
  first use and stays fixed for the session.
- **Body type.** A character's body type, `female` or `male`, follows its SOMA motion model, the reference rig its
  presentation uses. An entry is compatible when every role has a usable take for that body, its own or a shared
  `both` take, and the character has a SOMA presentation rig. Incompatible entries are left out of that character's
  views, with one log message each.
- **Views and defaults.** Consumers use a per-category view, not raw entries: the idle view resolves an entry's SOMA
  idle take and the locomotion view its [locomotion set](#locomotion-sources), for the character's body type. Each
  category's effective entry is the agent preference, else the template default, else the first compatible entry in
  catalogue order. Templates set, inherit or clear defaults independently of selection. An unknown or incompatible
  preference or default is logged and skipped.
- **Validation.** Catalogue loading and the headless validator share one validation, which never writes files and
  can check a template's composed catalogue without starting a scene.
- **Content.** Both reference base templates add the core project and default to its `default` idle and gait, with
  female and male takes for every role; role templates inherit them. Projects are the only idle and gait source.

The [Animation Variants guide](../../game/assets/animations/README.md) is the manual for template selection and
defaults; the [Animation Authoring README](../../tools/animation-authoring/README.md) covers projects and validation.

### Idle Playback and Transitions

Idles play as SOMA motion; MotionBricks bridges every change between idles and between idle and locomotion.

- **SOMA idle.** The idle take for the character's body type is sampled onto the hidden SOMA source skeleton and
  shown through the same [live retarget](player-movement.md#native-presentation) as locomotion, with no separate idle
  modifier. The animation tree keeps running for blinking, gaze (see [Attention And Gaze](attention-and-gaze.md#eyes))
  and hand poses, as during locomotion. Catalogue idles never play on the player, whose idle stays with VRIK.
- **Transition kinds.** Idle to idle, idle to locomotion and locomotion to idle each run as a bridge from actual
  realised context. Locomotion variant switching follows the source lifecycle's variant-change rule.
- **Idle target.** An idle's target is its start: its first four 30 Hz frames, already SOMA samples, so they need no
  conversion. Target frames are never realised observations. Idles have no authored entry or exit points, and can be
  left at any frame without foot-phase matching or waiting for a loop boundary.
- **Settle easing.** A bridge into an idle eases out over its final part, settling into the idle's first frame; a
  bridge out of an idle eases in at its start. This is the only time warp on generated playback, and it covers only
  bridges into and out of catalogue idles.
- **Bridge body.** The bridge carries the source hips, including lateral sway. Bones outside the SOMA map, such as
  breasts and forearm twists, stay with the animation tree throughout, so they never snap at a seam. The seam into
  the idle stays continuous within a tunable tolerance.
- **Interruption.** A new request during a bridge abandons the old target, but the current bridge keeps playing
  until its replacement is ready, so the pose never freezes. The replacement starts at the time already elapsed since
  its context, with a short velocity blend from the presented pose; a blend still running continues inside the new
  one. A result whose context is too old is regenerated from fresh context, and superseded results are discarded.
- **Preferences.** A new idle preference bridges at once when standing, or is adopted on settling. A new gait applies
  to current or next movement.
- **Transition-started event.** When a bridge starts, the character raises the subject, category, target entry and
  kind. An interruption raises a new event only when its target differs.

### Failure and Unavailability

- **Ordinary failure.** A collision that stops generated travel ends the request as `Blocked` (see
  [Current Gaps](#current-gaps)). A route the agent reports unreachable, a turn plan that loses ownership, or a valid
  result that misses its handoff ends it as `Failed`. Engine collision stays active throughout. The character stops
  where it is, and one generated bridge brings it into idle; there is no retry loop, corrective manoeuvre or stall
  recovery. A destination refused at request time changes nothing. An explicit stop (`Cancelled`) likewise ends in one
  generated bridge into idle.
- **Motion unavailable.** If setup or inference fails, or a request exceeds its time budget, the cause is logged and
  kept. Active and later requests fail with `MotionUnavailable`, and the character holds its last safe pose, or keeps
  playing the catalogue idle that owns its body. No fallback animation is attempted.
- **Model lifetime.** The model is a shared backend under
  [Shared Model Services](runtime-foundations/shared-model-services.md). Each NPC's worker is a per-consumer handle
  that owns its request ownership and latest-wins supersession; submission, cancellation and result consumption stay
  on the main thread, and worker code never touches scene nodes. Scene exit releases the handle without waiting.
  Native calls cannot be interrupted, so cancellation and timeouts are logical.

### Mind Integration

- **Tools.** The agentic mind composes `change_stance(id)` and `change_gait(id)` when the character has a catalogue
  and its navigation provides variant control. The model supplies only the id. A valid id sets the standing
  preference and returns without waiting for a transition; the tools never park the character (see
  [Pacing](character-minds/pacing.md#automatic-parking)). An unknown or incompatible id is refused in character,
  leaving the preference unchanged.
- **Prompt section.** A static section of the session-start system instruction, after the lore catalogue, lists each
  compatible entry once as its backticked id and tags, under in-character stance and gait headings. Gaits are listed
  by variant, never by role. Empty categories are omitted.
- **Status line.** A scene-status projector gives the character's own current stance and gait, each as its
  description and backticked id (see [Prompts](character-minds/prompts-and-templating.md#prompts)).
- **Sight of others.** An NPC observes other NPCs' stance and gait, never the player's or its own, and only for its
  current focus (see [Perception](attention-and-gaze.md#perception)). The last observed entry is tracked per
  observer, subject and category. On newly gaining focus, the observer checks only the category the subject is
  displaying, idle while standing or bridging into idle and gait while moving, and receives an observation when it
  differs from the last one or there is none. While focused, a transition-started event whose target differs from
  the last observed entry produces an observation at bridge start, whatever its kind. Walking off in the same gait or
  stopping into the same idle is silent, and an unfocused event leaves the last observed entry unchanged.
- **Observation content.** The subject's identity and the entry's description only, never its id or tags, with the
  same text for first look and change. Retention and delivery follow
  [Memory and Session](character-minds/memory-and-session.md#observations-and-memory).

### Navigation Playtest

The navigation test scene is the playable check for this area, with orbit, pan and zoom camera gestures, a speed
slider, destination placement by press-and-drag for facing, and shift-click pass-through points. Destination hover
uses physics hits on the default collision layer, not a navigability filter, so an obstacle may preview without a
route. Every launch records automatically: numbered attempts including refusals, accepted requests, submitted
contexts and targets, returned motion, role decisions, final displayed poses, camera and outcomes. The user marks
issues and saves readable checkpoints while playing. Recording only observes: it never changes navigation, bounds
its memory, reports loss, and its failure never fails navigation. The
[Navigation Playtest Feedback README](../../game/src/Navigation/Recording/README.md) is the manual and schema.

### Interfaces

- **`INavigation` and `INavigator`.** Destination requests with pace and optional pass-through points, synchronous
  refusal reasons, current status, ordered terminal records with acknowledgement, clearing, and movement authority.
  Every accepted request gets exactly one terminal record; refusals change nothing. Pace is honoured by every
  backend (see [Current Gaps](#current-gaps)).
- **`IAnimationVariantControl`.** Idle and locomotion preferences returning acceptance, the current idle, current
  gait and displayed category, and the transition-started event. Provided by the character's navigation backend.
- **Catalogue views.** Compatible entries in order, lookup by id, the effective entry, and idle take or locomotion
  set resolution for the character's body type. The player's locomotion consumes the same locomotion view.
- **Animation projects and template layers.** The authoring surface for selectable variants and their defaults;
  the project's imported resource is the only runtime input (see
  [Animation Authoring](developer-tools/animation-authoring.md#godot-import)).

### Current Gaps

- **Pace is backend-specific.** Requests carry no pace. Speed is a property of `MotionBricksNavigation` that persists
  until changed; only that backend honours it, and any other backend silently ignores the mind's pace.
- **Obstructions report `Failed`.** A collision that stops generated travel commits `Failed` with a convergence
  reason; the shipped backend never commits `Blocked`.
- **Distances overwritten.** `MotionBricksNavigation` sets the destination and path distances in code when it starts,
  replacing the scene's values.
- **Actual-rig evidence.** Captures of each transition kind and of the shipped `default` idle and gait on both
  reference characters, in Godot native playback, are not yet recorded.

## Key Decisions

- **Native routes, generated bodies.** Godot already plans, detours and reroutes; the model only connects poses to
  targets. A second planner or geometry proof would veto valid routes and duplicate what the engine does well.
- **Realised context, never predictions.** Feeding back the displayed pose after collision and IK keeps generation
  honest about blocked steps and perturbations; feeding back targets would drift silently from what the player sees.
- **The game owns phase.** Generated duration varies, so letting output advance source phase would make pace and cue
  order depend on the model. A source-rate clock keeps intent predictable and interruptible.
- **Truthful failure over correction.** Foot IK rescue, endpoint repair, seam stitching or retry loops would hide
  model limitations and produce shuffling. A failure ends once, bridges into idle and says why.
- **Completion is sequence completion.** Arrival accuracy depends on the model; reporting a played arrival with
  measured errors keeps outcomes honest without inventing a convergence gate.
- **Planned yaw for turns.** Hip orientation varies by variant (a crawl's hips point elsewhere), so actor facing
  follows the mapped plan, not generated bones.
- **Scale angles, not time.** Mapping a wider turn onto the same source cycle keeps its pacing and both foot cues;
  time-warping or chaining small turns reads as shuffling.
- **SOMA idles, generated bridges.** Playing idles through the same retarget as locomotion lets one take serve every
  character of a body type and makes idle targets native SOMA samples; bridges from realised context make every
  change continuous without authored entry or exit points.
- **Explicit selection.** Variants reach a character only through template operations, so installing content never
  changes a character by accident, and layering lets packs add or replace one variant at a time.

## Constraints

- **Threading.** Navigation requests, polling, root motion, result consumption and outcomes run on the main thread in
  physics ticks. Worker code holds no scene nodes, copies submitted poses and keeps only the latest request.
- **Single movement owner.** The navigation backend alone moves the collision root, once per tick, with
  `MoveAndCollide`. No teleporting, predictive physics admission or clearance forecast.
- **Generation interface.** Four consecutive 30 Hz context frames and four target frames per request.
- **No parallel machinery.** No legacy clip planner, foot-IK rescue, procedural locomotion or fallback movement.
  Unrelated character, VR, arm and hand IK and physical interaction keep their behaviour.
- **Fixed per session.** The catalogue is built once and never changes during a session.
- **Configuration surfaces.**
  - Navigation scene settings: destination and facing tolerances, path distances, pass-through radius, avoidance
    settings (see [Current Gaps](#current-gaps)).
  - Request: pace, as a normalised speed.
  - `MotionBricksNavigation`: model path, role-selection bands and hysteresis, idle ease-in and ease-out, transition
    blend time and maximum context age.
  - The `MOTIONBRICKS_MODEL` environment variable, which overrides the model path when set and not blank.
  - Templates: catalogue layers and the default idle and gait.

## External Dependencies

- **MotionBricks model**: generates pose sequences connecting realised context to targets. It runs through ONNX
  Runtime with CUDA on NVIDIA hardware, from separately provisioned, separately licensed weights, never committed
  (see the [Shared Motion Runtime README](../../game/src/Motion/README.md)).
- **Godot navigation**: `NavigationAgent3D` and the navigation server for paths, progression and rerouting.
- **Shared motion runtime**: SOMA conversion, native retargeted presentation and realised-pose feedback, on
  [Player Movement](player-movement.md#shared-motion-runtime).
- **Character templates**: the template chain and installer that place catalogue layers (see
  [Composition](characters.md#composition)).
- **Content packs**: which pack's animation project is eligible (see [Content Packs](content-packs.md#interfaces)).
- **Agent session and perception**: tool composition, prompt sections, status projectors, focus and observation
  delivery (see [Character Minds](character-minds/index.md) and [Attention And Gaze](attention-and-gaze.md)).

## Verification

Tests must prove the rules in Design hold, especially these, which are easy to break:

- **Requests.** Each refusal leaves state unchanged; replacement supersedes atomically from realised motion;
  exactly one ordered terminal record per accepted request, kept across owner removal; pass-through order without
  stops, and missed points recorded.
- **Route following.** Native-valid paths accepted without custom geometry gates; targets in path order through a
  corner and pass-through points; collision-realised root motion applied once and absent from the source hips;
  context from post-modifier observations, including a blocked step and a perturbed bone; no endpoint teleport;
  completion recorded independently of convergence, with errors and margins.
- **Role selection.** Short versus long contrasts, including remaining journey versus short mesh segments; sidestep,
  direct and crossing choices; hysteresis that never delays replacement; selection before window placement; stale
  results unable to restore an old role.
- **Turns.** 120 plus 60 allocation; the same mapping component as the player; landmark placement against measured
  source yaw with unchanged timing; actor yaw from the plan, unaffected by varied hip yaw and applied once; every
  landmark played before handoff; a finite finish into idle.
- **Sources.** All eight role takes and measurements bound from one variant and body, or a clear failure; physical
  metadata against the actual takes; windows at several phases and across wraps; accumulated travel without origin
  resets; phase transfer on switches; abandoned phase frozen.
- **Catalogue.** Explicit project references and owner-bound Animations; whole-project and filtered add, remove and
  replace across layers, order, the same id in both categories and every invalid operation; preference, default and
  fallback precedence, including a default whose entry was removed; body-type take selection, shared `both` takes
  and exclusion of an entry lacking the character's body; every validator rejection with a diagnostic; an installed
  fixture pack adding and replacing variants.
- **Idles and bridges.** Idles presented through the source skeleton and retarget, never on the player, with blink
  and gaze kept; four-frame start targets; any-frame exit; easing only on catalogue-idle bridges; hips carry with
  unmapped bones left to the animation tree; seam continuity; interruption without freezing, elapsed-time starts,
  velocity blending, stale regeneration; transition events with the right kind.
- **Failure.** An obstruction ending as `Blocked`; ordinary failure followed by one idle bridge; unavailable motion
  keeping its cause and the last safe pose; stale results rejected; scene exit not blocking on native work.
- **Mind.** Tool acceptance, refusal and no parking; prompt listing of compatible entries only; the status line; the
  observation rules for first look, re-focus, change, interruption, focus gating, player and self exclusion, and
  description-only text.
- **In play.** Actual-rig temporal captures on both reference characters of departure, walking, detours,
  pass-through points, a terminal turn, settled arrival, replacement, failure into idle and each transition kind.
  Measurements are diagnostic; the user judges motion naturalness and endpoint precision.
