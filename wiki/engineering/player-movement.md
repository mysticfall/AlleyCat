# Player Movement

## Overview

Player movement turns the two controller sticks into generated whole-body motion for the player's avatar. Current
stick intent selects a locomotion role and builds short future pose targets from the same reviewed sources the
non-player characters use; MotionBricks, an in-process motion-generation model, connects the avatar's actual
displayed pose to those targets. When the sticks are released, the body settles into the player's own tracked
posture and hands back to tracking. This page also holds the shared motion runtime both player and non-player
movement rely on: SOMA conversion, native retargeted presentation and realised-pose feedback. The experience it must
deliver is on the [Player Movement game page](../game/player-movement.md).

## Design

### Parts

| Part                    | Role                                                                                   |
|-------------------------|----------------------------------------------------------------------------------------|
| Player control          | Routes both controllers' primary sticks, ignores them while paused, clears on pause.   |
| `PlayerMotionBricks`    | The player's motion owner and its settings; processes sticks and reports failure.     |
| Motion driver           | Roles, targets, submission, playback, root motion, facing, settling and idle entry.    |
| Steering prediction     | Places walking targets on a curved trajectory from measured and requested velocity.   |
| Stationary-turn plan    | Allocates angular cycles and submits one request per foot-lift cue.                    |
| Reviewed role sampler   | Shared with NPCs: role sources, the game-owned phase clock and window placement.       |
| Shared motion runtime   | SOMA conversion, the inference worker, the native rig and realised-pose history.       |

The player template installs the motion owner under the character and binds it to player control; normal startup
needs no activation flag. Its locomotion set comes from the character's
[catalogue locomotion view](character-movement.md#animation-catalogue), by default the `feminine` gait. There is no
fallback movement catalogue.

### Input and Roles

- **Sticks.** Left input is clamped to unit length, with a radial deadzone, and keeps its exact value. Right input
  uses only its horizontal axis, with the same deadzone. Non-finite input counts as released.
- **Roles.** Left input decides first. Within a small band of the fore-aft axis it selects `forward` or `backward`;
  mostly sideways, with almost no fore-aft part, it selects a non-crossing sidestep; otherwise it selects crossing
  lateral travel. With the left stick at rest, the right stick's sign selects a left or right stationary turn. With
  both held, the right stick steers walking (see [Walking](#walking)).
- **Bout frame.** When walking starts from rest, the actor's yaw is captured as the bout frame and kept until
  movement is released. Left input is travel within that frame; it never asks for a heading change, and generated
  yaw is never fed back into it.
- **Speed.** Requested velocity is the processed stick scaled by the active role's physical reference speed, from
  [Character Movement](character-movement.md#locomotion-sources) metadata, not by the velocity of any one source
  window; backward walking uses the forward role's reference. Stick magnitude scales speed and target translation
  within the set's one stage. The backward component alone is multiplied by the backward speed ratio, after
  normalisation and before any steering rotation, without renormalising. This one adjusted velocity feeds every
  prediction, target and compatibility check.
- **Speed stages.** Intended rule: for a set with several speed stages, the original stick magnitude, before the
  backward ratio, selects the stage. Today a set has exactly one stage (see [Current Gaps](#current-gaps)).
- **Pose permission.** The intended rule belongs to Player Body's
  [pose states](player-body.md#movement-permissions): walking only when standing nearly upright, crawling only on
  all fours, and rotation only in every other pose. Player movement does not read that permission source or its crawl
  target, so today stick input walks in every pose (see [Current Gaps](#current-gaps)).
- **Intent changes.** A change of role, a release, a start from rest, or a direction change beyond a sharp-change
  angle relative to the submitted or displayed work retires the current intent (see
  [Ownership and Generation](#ownership-and-generation)). Smaller changes keep the work under way.

### Walking

- **Steering.** While walking, held right input accumulates a yaw offset over real elapsed time, at a rate
  proportional to deflection: 60 degrees per second at full deflection by default. The offset rotates requested
  travel and heading together, relative to the bout frame. Releasing the right stick stops accumulating and keeps the
  offset; a new bout starts from zero. Nothing rotates the actor or view procedurally.
- **Prediction.** Placement starts from the latest actual observation: the ground position of the realised root and
  its measured, collision-realised velocity. Velocity is predicted to blend linearly from the measured value to the
  requested one, under held steering, over the time to the next comparison deadline, measured from the observation so
  that its age counts. A deadline that has come due is advanced before predicting. Beyond the blend the trajectory
  continues on the same curve.
- **Two horizons.** A near prediction at that deadline is a diagnostic marker only. The generation guide lies on the
  same trajectory at a fixed horizon of 49 frames at 30 Hz, chosen from observed native durations; it promises no
  arrival time. The guide's position, heading and terminal velocity, and all four target roots, describe one
  trajectory. Source windows from the role sampler supply articulation, authored heights and phase-local root
  variation around that placement; constant-velocity resampling never replaces an uneven source cycle.
- **Comparison.** At a fixed interval the current guide is compared with the last guide actually submitted, not with
  the previous sample, so gradual change accumulates. A change beyond a position or heading threshold replaces the
  active work, but only if processed input changed since the last submission or steering is held: unchanged input is
  never resubmitted. Accepted changes stay latched until submitted, even if the stick returns.
- **Chaining.** The next request is submitted about ten frames before the current segment ends, from the latest
  actual observation, so held walking continues without waiting.

### Stationary Turns

Stationary turns use the shared [angular mapping](character-movement.md#terminal-facing-turns); this area owns only
the stick-driven allocation and interruption.

- **Allocation.** Each cycle allocates the processed right magnitude times 120 degrees, anchored at the actor's
  actual yaw when the turn starts, and repeats while held. The magnitude is fixed when a cycle begins. A changed
  magnitude in the same direction leaves the active segment and any pending request untouched, with their tickets,
  phase, targets and submitted magnitude; the next cycle uses the latest value without another input event.
- **Cue service.** Each request covers the source interval up to the next foot-lift landmark, at source pace.
  Request granularity never slows the turn or splits a cycle into visibly separate turns.
- **Actor facing.** Each tick the actor's facing is set from the mapped yaw at the played fraction of the returned
  segment, never from the generated hips. The hips keep their world orientation relative to the moving actor frame,
  so planned yaw is applied once. If the actor's yaw changes while a turn request is pending, the turn is retired and
  restarted from the actual yaw.
- **Successor handoff.** When a follow-on result takes over within the same turn, playback starts from the last pose
  supplied before modifiers and the current actor heading, then blends into the incoming motion without changing its
  endpoint or aligning the hips to the actor. Planar travel is still measured from the realised submission root.
- **Retirement.** Release, reversal, or any movement or role change retires the turn at once. Late results cannot
  regain ownership.

### Release and Settling

- **Release.** Releasing movement, or releasing a stationary turn with no movement, retires all queued and in-flight
  work at once and requests a settle; the stale segment is not finished. Releasing only the steering stick while
  walking keeps the course instead.
- **Destination.** The settle targets the player's evaluated animation tree pose, read after the tree's mixer has
  applied, before retargeting and downstream modifiers: the Player Body
  [standing-to-crouching continuum](player-body.md#pose-states). Intended rule: the settle follows the live tracked
  posture, so crouching or rising during a settle changes where it ends. Today the pose is read once, on the first
  tree pass after the release, and stays fixed for that settle; each release makes one settle request (see
  [Current Gaps](#current-gaps)). Head and hand IK keep tracking on top of the settling body. If the tree has
  supplied no pose by the second physics frame after the settle request first waits for it, that is a failure. The
  destination is not a catalogue idle, and Character Movement's settle easing never applies to it.
- **Articulation, not travel.** During a settle the generated hips are local articulation in the release frame. The
  collider receives no generated travel, and the actor is neither pinned nor teleported against external movement.
- **Presentation start.** Where a generated pose is still displayed, its pre-modifier copy, with the actually
  presented root, is passed as a separate start for the post-inference endpoint pass. It changes neither the
  realised context nor the destination.
- **Facing.** Releasing a stationary turn keeps actor facing continuous: the actor does not snap to the generated hip
  heading, and the residual hip-to-actor yaw stays in the skeleton.
- **Interruption.** Fresh input retires an active or pending settle at once. The outgoing stance holds until the
  replacement applies, whose first pose starts from it. The held actor-local hip offset is carried through the
  ensuing travel, while replacement travel goes through collision once from the realised submission anchor. The next
  settle replaces that offset; tracked idle clears it.

### Tracked Idle

Tracked idle is an explicit ownership transition, not a held last sample: a source held on its last frame would still
drive the wrist and spine.

- The retargeter starts inactive, so the player begins in tracked idle, and activates only when a generated pose is
  applied, never on input or submission.
- After a settle, its final displayed pose is observed and kept in history. On a later physics tick, if both sticks
  are within their deadzones and no request is queued or in flight, the retargeter is deactivated. Otherwise
  generated motion keeps the body.
- In tracked idle the body shows the animation tree's own posture with no idle or locomotion loop. VR IK, hand poses
  and gaze keep running throughout (see [Player Body](player-body.md#modifier-pipeline)).

### Ownership and Generation

- **Requests.** Each request carries four realised context frames, four target frames and, when needed, a
  presentation start. Its snapshot (role, phase, targets and stick magnitude) is immutable once submitted.
- **Supersession.** A result is installed only if its request is still current; superseded results are discarded and
  never revive ownership. Retirement abandons intended source progression at once.
- **Splicing.** A chained result starts at the time already elapsed since its context, with a short decaying
  position, velocity and rotation offset from the presented pose, so the join is continuous.
- **Root motion.** The motion driver alone moves the collision root, applying generated planar travel once per tick
  with `MoveAndCollide` on the actual collider. The same travel is removed from the source hips. There is no swept
  forecast, clearance check or test move: obstacles block truthfully. The collision result is not inspected. A
  blocked actor stays where collision leaves it, while held input keeps generating and chaining walking from the
  realised pose and its near-zero measured velocity; nothing stops, settles or reports the block (see
  [Current Gaps](#current-gaps)). Intended rule: when collision stops walking, the walk stops, the body settles as on
  release, and the block is recorded.
- **Walking facing.** Intended rule: while walking, actor facing is held on the steering heading, the bout frame
  rotated by the accumulated steering offset, so only the right stick changes it. The generated hip sway stays in the
  pose as articulation and never turns the actor; left input never requests a turn. Today facing follows the
  generated hips (see [Current Gaps](#current-gaps)).
- **Facing-neutral roles.** The rule rests on one assumption about locomotion content: every locomotion role except
  the turn-on-the-spot variants leaves the character's facing unchanged. A change of heading therefore comes only
  from right-stick input and the motion generated for it, never from a walking or sidestepping role itself.
- **Worker.** Submission and result consumption run on the main thread; a per-consumer worker handle over the shared
  model backend owns latest-wins requests, and the game drains it on exit. Native calls cannot be interrupted, so
  cancellation is logical.
- **Failure.** If setup or inference fails, or a request exceeds its time budget, the cause is logged and kept, and
  the worker is disposed. The worker and model are created on the first request, so a missing or unloadable model
  fails when movement is first asked for, not at startup. No fallback locomotion is attempted. Intended rule: the body
  returns to tracked idle, and a later stick press retries. Today failure lasts for the rest of the scene and holds
  the last generated pose (see [Current Gaps](#current-gaps)).
- **Diagnostics.** Opt-in markers distinguish the near prediction, the last submitted guide and the displayed guide;
  an opt-in trace records input, turn and pose evidence. They only observe. The
  [Player Motion notes](../../game/src/Control/PLAYER-MOTION.md) are the manual.

### Shared Motion Runtime

Player and non-player movement share one runtime. [Character Movement](character-movement.md) owns sources, the
catalogue, idles and NPC lifetime; this section owns how generated motion is computed, shown and observed.

#### SOMA Runtime

- **Helpers.** A C# adaptation of the upstream MotionBricks runtime prepares poses, decodes output, handles boundary
  frames and endpoints, and applies conditioning masks. Raw ONNX output is not the processed motion.
- **Frames.** Canonical source poses convert to the model's BONES joint frames before inference and back after the
  endpoint pass, preserving joint positions. Frame offsets come from Kimodo's SOMA 77-joint skeleton definition, not
  a substitute rest basis.
- **Timing.** Windows are four consecutive 30 Hz frames. Generated playback is never time-warped, except Character
  Movement's [settle easing](character-movement.md#idle-playback-and-transitions) for catalogue-idle bridges. The
  endpoint pass may take a separate presentation start; no procedural endpoint ramp forces a pose.

#### Native Presentation

Generated motion is shown through Godot's `RetargetModifier3D`, not a custom retargeting rig. The supported rigs are
the reference Female and Male, not arbitrary rigs.

- **Import.** Each reference imports from its production `.blend` with the authored `AuthoredT` rest (T-pose body,
  natural MakeHuman hands) as the actual skeleton rest, the MakeHuman bone map, silhouette correction off, no
  exclusion filter and modifiers unapplied. The
  [Character Generator](developer-tools/character-generator.md) supplies that rest. Rest-dependent consumers
  are rechecked against it, and only what visibly fails is reauthored.
- **Hierarchy.** Each actor owns a hidden 77-joint SOMA source skeleton that receives generated samples. Its
  retargeter drives the visible skeleton, its direct child: `Actor/<Model>/SOMA/Native/GeneralSkeleton`. The target
  is resolved explicitly, never by search.
- **Writing.** Samples are written as absolute canonical local poses, never composed with the source's rig-specific
  rest. Playing the canonical rest means writing it, not resetting the source.
- **Mapping.** A semantic humanoid body map transfers local position and rotation, without scale. Fingers use
  non-thumb links 2 to 4 and thumb links 1 to 3.
- **Source rest.** Each rig's source rest carries the F6 hand alignment: SOMA palm-relative finger directions, with
  the thumb at SOMA's rest gap. It is derived deterministically from the rig's rest and skin binds and the F6 donor,
  resolving bones by name; a mismatch fails explicitly. The target rest stays `AuthoredT`.
- **Root and scale.** The game owns actor yaw and applies planar travel once through collision; the retargeter never
  applies it again. Native motion scale affects skeletal translation only, with no legacy constant on top. Canonical
  world roots convert through the actual skeleton transform, including actor yaw, in both directions.
- **Fingers.** The player's profile leaves out every finger bone, so the wrist follows generated motion while
  authored hand poses ([Hand Poses](touch-and-grabbing/grab-lifecycle.md#hand-pose-layer)) or
  [optical tracking](hand-tracking.md#finger-retargeting) keep the fingers. NPCs map their digits.
- **Order.** The retargeter is inactive in the player's tracked idle and during an NPC's native idle. Existing IK,
  hand-tracking and optical-last modifier order is kept (see [Player Body](player-body.md#modifier-pipeline)).
- **Visual authority.** Godot native playback is the reference. A Blender preview counts only where shown to match
  native playback on skinned landmarks.

#### Realised-Pose Feedback

- **Observation.** A reader samples the final visible pose at the target skeleton's update notification, after
  collision-realised root movement, IK, hand tracking and every other modifier, under normal physics scheduling.
- **Conversion.** It converts that pose to SOMA channels, keeping source proportions rather than target bone
  lengths; each inverse accounts for both the corrected source rest and the target rest. Channels the target cannot
  observe keep canonical SOMA local rest and inherit observed parent motion: a declared policy, because no exact
  inverse exists.
- **History.** Timestamped observations form a history from which four 30 Hz context frames are sampled. Targets,
  predictions, source-skeleton samples and pre-modifier poses never enter it. The same conversion turns an idle
  clip's start frames into targets, which likewise never enter history.

#### Content and Licensing

- **Runtime data.** `game/assets/animations/motionbricks/` holds the canonical skeleton poses and provenance, the
  model frames and the per-rig source rests. Calibration and reviewed sets carry no idle samples. Catalogue
  payloads follow the [Animation Variants guide](../../game/assets/animations/README.md); the built-in player-pose,
  hand-pose and eye payloads are not catalogue entries, and
  [Characters](characters.md#composition) owns their bindings.
- **Authoring inputs.** Dedicated inputs and review records stay in ignored `source/` children; shared rigs and
  calibration setups in ignored `authoring/`. Runtime never loads them or anything under `game/temp`, and
  `.gdignore` never hides a playable payload.
- **Model.** Weights are provisioned separately, git-ignored and licensed under the NVIDIA Open Model Agreement,
  apart from the adapted Apache-2.0 runtime, whose licence is retained. No evaluation-only upstream motion samples
  ship. The [model setup](../../game/models/motionbricks/README.md) is the manual.

### Interfaces

- **Shared motion runtime.** Native presentation, realised-pose history and the per-consumer inference worker,
  consumed by [Character Movement](character-movement.md). History holds only post-modifier observations; the
  endpoint pass accepts a presentation start without changing context or destination.
- **Input clearing.** Player control clears both sticks atomically on pause and whenever its controller bindings are
  torn down (rebinding, XR initialisation failure, exit), which acts as a release (see
  [Game Shell](game-shell.md#pausing-gameplay)). Unbound, it retries binding each frame while XR is initialised.
  Afterwards each stick moves the body again only on its next value-change event; a stick held still does nothing
  until it moves. Intended rule: a physical controller dropping out also counts as a release. Today it does not (see
  [Current Gaps](#current-gaps)).
- **Consumed.** The catalogue locomotion view and the angular mapping from Character Movement, and the pose
  permission source from [Player Body](player-body.md#movement-permissions) (see [Current Gaps](#current-gaps)).

### Current Gaps

- **Pose permissions unread.** Player movement consults neither the pose permission source nor its crawl target, so
  the player walks with the normal gait in every pose, including kneeling and on all fours (see
  [Player Body](player-body.md#current-gaps)).
- **Walking facing follows the hips.** Every walking tick copies the generated hips' yaw into actor facing; the SOMA
  data has no root bone, and the hips are its first joint. Hip sway therefore turns the body, which is the likely,
  unproved reason straight walking has felt hard since the move to MotionBricks.
- **Blocks are ignored.** The collision result is never inspected: held input keeps walking into an obstacle, with
  no stop, settle or record.
- **Settle fixed at release.** The destination is read once after release and never follows later posture changes.
- **Failure is permanent.** After a failure the worker is disposed and nothing retries. Each tick re-applies the
  last generated pose, or the body stays in tracked idle if none was shown; stick input submits nothing.
- **Controller loss.** A physical controller dropping out is not a release, so a held stick may keep the player
  moving. Not verified in the headset.
- **Single-stage sets only.** Only single-stage sets load; a set mixing variants or stages is refused. There is no
  magnitude-driven stage selection: magnitude only scales speed within the one stage.
- **Settling snap.** The body can still snap as walking settles into tracked idle (see
  [Player Body](player-body.md#current-gaps)).

## Key Decisions

- **Current input owns motion.** Release and incompatible changes retire work at once rather than finishing a stale
  segment; responsiveness matters more than using every generated frame.
- **A stable bout frame and steered facing.** Feeding generated hip sway back into the travel direction or facing
  would turn a held sideways stick into a series of quarter turns and make straight walking wander. Because only
  turn-on-the-spot roles may change facing, the steering heading can be trusted as the body's facing.
- **Predict from measured motion.** Starting the trajectory from the collision-realised velocity keeps targets
  reachable from where the body actually is; predictions place targets and never become feedback.
- **Compare with the last submission.** Comparing with the previous sample would let slow drift go unnoticed;
  suppressing unchanged resubmission stops small fluctuations from discarding useful work.
- **Settle into the tracked posture.** The player's standing pose is their own tracking, not an animation, so the
  settle targets the animation tree's posture instead of a catalogue idle.
- **Idle is an ownership change.** Deactivating the retargeter, rather than holding the last sample, returns the
  wrist and spine to tracking.
- **Settle hips as articulation.** Treating them as travel would drag the collider through a stop.
- **Planned yaw for stationary turns.** Hip orientation varies by variant; sharing NPC turns' mapping keeps pace and
  foot cues identical for player and characters.
- **Native retargeting.** Godot's retargeter, with a derived source rest for hand alignment, avoids maintaining a
  custom rig per character.
- **Truthful failure.** No fallback locomotion, procedural turn, teleport or foot-IK rescue hides model limits.

## Constraints

- **Threading.** Input, submission, playback, root motion and result consumption run on the main thread in physics
  ticks. Worker code holds no scene nodes and copies submitted poses.
- **Ownership.** The motion driver alone moves the collision root, separate from the XR origin, which
  [Player Body](player-body.md#player-vr-integration) owns with view compensation and the head-yaw allowance.
- **Generation interface.** Four consecutive 30 Hz context frames and four target frames per request.
- **No parallel machinery.** No procedural turn, teleport, foot-IK rescue, predictive physics admission, NPC route
  adaptation or fallback movement. Tracking, hands, gaze and interaction keep their behaviour.
- **Configuration surfaces.**
  - `PlayerMotionBricks`: model path, deadzone, walking steering rate (default 60 degrees per second), comparison
    interval, change and sharp-change thresholds.
  - `PlayerMotionBricks.BackwardSpeedRatio`: default 0.75; accepts (0, 1], clamps larger finite values to 1, and
    uses the default for zero, negative or non-finite values. Copied at initialisation; restart to apply.
  - The `MOTIONBRICKS_MODEL` environment variable, which overrides the model path when set and not blank.

## External Dependencies

- **MotionBricks model**: generates pose sequences from realised context to targets, through ONNX Runtime with CUDA
  on NVIDIA hardware (see the [Shared Motion Runtime README](../../game/src/Motion/README.md)).
- **Shared model services**: one native session per model, shared by all consumers (see
  [Shared Model Services](runtime-foundations/shared-model-services.md)).
- **Godot**: `RetargetModifier3D`, skeleton update notifications and `MoveAndCollide`.
- **Character Movement**: reviewed role sources, the phase lifecycle, the catalogue and the angular mapping.
- **Kimodo and the animation pipeline**: SOMA skeleton definitions and source production (see
  [Animation Pipeline](developer-tools/animation-pipeline.md)).
- **Player Body and Hand Tracking**: VR IK, the pose tree, the XR runtime and finger ownership.

## Verification

Tests must prove the rules in Design hold, especially these, which are easy to break:

- **Input.** Normal startup without activation flags; role selection for each stick region; movement priority; a
  bout frame that survives magnitude and direction changes; left input never changing heading.
- **Walking.** Steering signs, accumulation over elapsed time, retention on right release and reset on a new bout;
  zero steering reducing to the straight blend; both horizons on one trajectory; comparison with the last
  submission; unchanged-input suppression, latched change-and-return and early chaining; actor facing held on the
  steering heading under varied hip sway; a block stopping, settling and recording the walk.
- **Backward ratio.** Backward-only scaling after normalisation and before rotation; diagonals not renormalised;
  backward speed referenced to the forward role; validation, fallback and ratio 1 restoring the plain mapping.
- **Turns.** 120 degrees per full cycle and proportional partial cycles from the shared mapping; same-direction
  magnitude changes keeping tickets, phase and targets, applied at the next cycle; immediate retirement on release,
  reversal or role change; planned yaw applied once; successor handoff continuity; no facing step at release.
- **Settling and idle.** Destination from the evaluated tree; no collider travel while settling; presentation start
  changing only the endpoint start; interruption keeping the stance with travel applied once; two successive
  settle-to-idle cycles in which the retargeter stays off until a new pose applies; a held stick or pending request
  blocking idle; no held sample affecting the wrist or spine in idle; a settle following a posture change.
- **Failure and input loss.** Failure returning the body to tracked idle and a later stick press retrying; pause,
  unbinding and controller loss each acting as a release.
- **Runtime.** Import recipe and hierarchy; deterministic source rest with explicit mismatch failure; matched
  canonical input reproducing F6 hands on both rigs; mapped channels returning in canonical coordinates; after a
  blocked step and a perturbed bone, the next context holding the realised root and the perturbed bone; travel
  absent from the source hips; player digits excluded and NPC digits mapped; stale results rejected; exit not
  blocking on native work.
- **In play.** Full temporal captures through production input of walking, steering, release, turns both ways,
  interruption and settling. Timings are diagnostic, not gates; the user judges feel and comfort in the headset.
