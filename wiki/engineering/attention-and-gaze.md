# Attention And Gaze

## Overview

Attention and gaze turn what a character's senses pick up into attention, decide where the character looks, and
present that choice through the eyes and head. Senses publish immutable percepts; perception faculties on the mind
interpret them into observations and attention; a gaze selector asks the decision model which attended cue to look
at; the eyes fixate the assigned cue; and a head controller decides when and how far the head follows. The vision
component also captures still images of what a character sees. The experience it must deliver is on the
[Attention And Gaze game page](../game/attention-and-gaze.md).

## Design

### Parts

| Part                    | Role                                                                                       |
|-------------------------|--------------------------------------------------------------------------------------------|
| `IVision`               | The character's vision: look target, visual percepts, vision camera and image capture.     |
| Eyes                    | `IVision` implementation: fixation, saccades, blinking, surveys and look-target changes.   |
| `VisualCue`             | An authored point worth looking at, with prominence, visibility bounds and a description. |
| `IVisualSubject`        | An identifiable thing in the scene, such as a character, that owns visual cues.            |
| `VisionOccluder`        | Marks geometry that blocks sight.                                                          |
| `IPerception`           | A mind faculty interpreting one family of percepts into observations.                     |
| Active-look faculty     | Base for faculties limited to the character's current focus.                               |
| Attention               | Per-mind decaying salience per character, read as immutable snapshots.                     |
| Gaze selector           | Offers attended cues to the decision model and assigns the chosen one to vision.           |
| Orienting controller    | Turns the assigned look target into a head-orientation intent for the neck-spine IK.       |

`IVision`, `VisualCue` (with `StaticVisualCue` and the point, sphere and box `VisualBounds`), `IVisualSubject`,
`VisionOccluder`, `IPerception` and the active-look faculty base are extension points. The gaze selector and the
orienting controller are direct children of the mind in NPC templates only; the player has no mind, so the player's
avatar keeps the eyes' fallback gaze and an XR-driven head.

### Perception

Senses such as hearing and vision publish immutable, behaviour-free percepts through one synchronous, non-generic
event, and declare the exact percept types they can publish. The mind discovers its perception faculties as direct
children in scene order, validates every declared type against them before any sensing starts, and queues each
percept without blocking the publisher. Faculties interpret percepts serially in arrival order. A faculty that fails
on one percept changes nothing for it, and earlier or later work is unaffected. Invalid sense or faculty configuration
fails before processing begins.

Each faculty turns percepts into observations, which enter the mind's serial queue (see
[Memory and Session](character-minds/memory-and-session.md#observations-and-memory)). Accepting an observation
applies its attention effects
and its retention as one atomic step. Retention, event eligibility and expiry belong to each observation type's
lifetime policy.

| Faculty              | Input                     | Observation                                                     |
|----------------------|---------------------------|-----------------------------------------------------------------|
| Speech               | Hearing percepts          | Speech, with addressee state and attention effects              |
| Visual survey        | Survey percepts           | Visual presence for each visible subject: attention only        |
| Relative position    | Focus, polled             | Distance and reciprocal direction, latest only, not an event    |
| Stance and gait      | Focus, polled and changes | Stance or gait change, an event                                 |

- **Speech.** Each hearing character interprets speech through the speaker's declared recipients only, never by
  orientation, gaze, name mentions or a model. Recipients are a declaration, not a hearing filter: everyone in reach
  hears the speech. Addressee states, their attention effects and the temporary player rule, whose trusted
  provenance perception resolves from scene membership, are owned by
  [Memory and Session](character-minds/memory-and-session.md#speech-semantics).
- **Visual presence** refreshes attention and nothing else: no retained entry, timeline record, scheduling signal or
  model text. Routine sight therefore never becomes memory.
- **Focus** is the subject owning the character's current look target. Focus-limited faculties derive from the
  active-look base, which tracks the current cue and subject, cancels in-flight work when focus changes or ends, and
  revalidates that the cue is still live and still belongs to the same subject before emitting anything.
- **Relative position** samples the focused subject at first look and then periodically, and keeps reporting it for
  as long as focus lasts: distance and both reciprocal directions (front, back, left or right of the other's facing
  on the ground plane). A materially changed value supersedes the previous one at once. Each report expires after a
  short window, so a position stops being reported soon after focus ends. Only the latest report is retained, and it
  is never an event: it reaches the model only through the fresh current-scene status, so positions never pile up in
  the model's context (see [Current Gaps](#current-gaps)).
- **Stance and gait** observation is defined by
  [Character Movement](character-movement.md#mind-integration);
  only the focused subject is observed, and never the player.

Sensing, faculties and attention never assign a look target, alter eye presentation or make a model request.

### Attention

Attention is a per-mind map from canonical character ID to a salience value. An observation's attention effects
reinforce entries toward a maximum by a fraction of the remaining headroom, so repeated reinforcement saturates rather
than grows without bound. Every value decays linearly with elapsed game time, so attention freezes while the game is
paused (see [Current Gaps](#current-gaps)). An entry falling below the retention threshold is removed. Two thresholds
give attention its meaning:

- **Attended**: any retained entry. Attended characters appear in the current-scene status, are offered as gaze
  candidates, and decide who counts as an attended speaker for turn-taking. How turn-taking and waking use it is
  owned by [Pacing](character-minds/pacing.md).
- **Context-eligible**: at or above the context threshold. Characters context-eligible at session start form the
  `characters` the system instruction renders (see
  [Prompts and Templating](character-minds/prompts-and-templating.md#prompts)).

Reads return an immutable snapshot, ordered by canonical ID and stamped with the moment decay was applied. Attention
creates no event history of its own. Maximum, decay rate and both thresholds are mind settings, validated so that
retention ≤ context ≤ maximum.

The attended-character status projection lists every attended character the scene can resolve. Each is described by
the observer's own lore description of that character, or only by its backticked ID when there is none (see
[Stories And Lore](stories-and-lore.md#character-lore-descriptions)). When unexpired relative-position evidence
exists, the entry adds distance, both directions and how long ago it was observed.

### Gaze Selection

The gaze selector is a decision gate on the character's scene decisions (see
[Pacing](character-minds/pacing.md#scene-decisions)): the model chooses where to look, from the cues of the people
the character attends to, or nothing in particular. Attention and prominence bound what is offered; neither decides
the answer.

- **Candidates.** Each attended subject the scene resolves offers its live cues with positive prominence. Cues per
  subject and the total offer are capped. Subjects are ordered by attention, then canonical ID. A subject's cues are
  included by prominence, then authored order, and listed in the question by prominence, then cue ID. Each option's
  value encodes subject and cue unambiguously, and option text
  carries the cue's rendered description, falling back to its ID, plus attention and prominence as weak hints.
- **Question.** One choice question with the cue options and `none`. Its instructions frame the choice as where the
  character would naturally look now, say that resting on whoever speaks or is addressed is usual, that wandering is
  natural and staring is not, that the numbers are hints rather than a ranking, and that `none` is a common answer.
  One context sentence names the freshest trigger, such as being about to speak to someone, or otherwise the
  character's current action: speaking to someone, hearing an attended speaker, or idle.
- **Due.** Evaluation runs at bind time, then on a regular cadence, and early on nudges: the character's speak
  intention (with its recipients), the end of their own speech, an attended speaker starting, resuming or finishing,
  a newly attended subject, or the applied subject leaving attention. Nudges coalesce; at most one evaluation is in
  flight. With no candidates and nothing applied, no question is asked. With something applied but no candidates,
  only `none` is offered.
- **Applying.** The chosen subject and cue are resolved again from the live scene and revalidated before assignment.
  An unavailable choice keeps the current target. Choosing the cue already applied changes nothing and does not reset
  its dwell time. `none` clears an applied target. The dwell time is context for the model, never a minimum hold or a
  timer that forces a switch. Like attention, it is measured in game time and freezes while the game is paused (see
  [Current Gaps](#current-gaps)).
- **Failure.** A refusal, unknown answer, or failed or timed-out request keeps the current target and backs off the
  regular cadence with a growing backoff, up to a bound. Nudges and a membership change skip the backoff.
  Cancelled work never changes the target.
- **Lifetime.** Vision is bound only after the character's components are projected, and rebinding invalidates
  outstanding work. Teardown cancels work but never clears the target: the selector holds no ownership token for
  vision's assignment.

### Eyes

#### Visual Cues and Subjects

A visual subject is an identifiable scene object with a world transform that owns a published, read-only list of
visual cues. A cue has an ID unique within its provider, a non-negative prominence (zero disables it), cue-local
visibility bounds, a maximum visible distance (zero for unlimited), a representative position for gaze, and an
asynchronous description. A static cue's description is an authored template rendered with the observer's vision
and, when one exists, the nearest subject ancestor. It never uses the character's prompt render context. Providers
validate IDs, prominence and that each cue's nearest provider ancestor is themselves when they publish or refresh;
their topology stays fixed until an explicit refresh. The reference character templates author one `face` cue on the
head with a generic description; each character overrides it with their own appearance description.

#### Surveys and Look-Target Changes

Vision publishes exactly two percept types:

- **Survey.** At a fixed, validated interval, at most once per frame and without catch-up, the eyes snapshot the
  scene's visual subjects and publish the ordered canonical IDs of those with at least one visible cue. A cue is
  visible when any representative sample of its bounds is within its distance limit, inside the eye-origin view cone
  and not blocked: a ray to the sample hits no occluder before the endpoint, within a tolerance. The observer's own
  subject and disabled cues are excluded. Surveys never render descriptions, select gaze or touch eye presentation.
  The eyes also keep the latest survey's visible cues, which Visual Context describes beside a captured image.
- **Look-target change.** Each effective change of the assigned cue publishes one previous-and-current percept.
  Assigning the same cue again, or clearing an empty target, publishes nothing.

#### Fixation

On every gaze evaluation, the eyes resolve the live position of the assigned cue, or a point one metre ahead of the
current eye origin when none is assigned. Both eyes share one direction from a single eye origin: yaw and pitch are
extracted from the target direction in that frame, clamped independently to the eye limits, and applied to both eyes,
so there is no vergence. Targets behind keep their full signed yaw before clamping. Smoothing makes a new target's
acquisition quick but not instant.

Saccades are presentation offsets around the live anchor: bounded, finite, independently timed and always returning
to fixation. Target resolution never waits on saccade timing, so a moving target is tracked continuously.

The eyes are composed against the same solved head pose the renderer presents, never the previous frame's: gaze
composition runs in a late pass after the frame's skeleton solve and before presentation, while blinking keeps the
regular process pass (see [Current Gaps](#current-gaps) for the blend-shape backend). Temporal state advances once
per active binding; recomposition-only callbacks do not advance smoothing, blink or saccade clocks, or consume random
state. Deferred work checks binding generation, so a torn-down or rebound binding receives no writes.

#### Backends and Blinking

The backend is inferred from authoring, never selected by a flag: no eye nodes assigned selects the default
blend-shape backend; both left and right eye nodes select the transform backend; exactly one fails activation and
installer validation. The reference templates ship separate eye models and assign both nodes, so every shipped
character uses the transform backend.

- **Blend shapes.** Horizontal and vertical look are normalised one-second animations driven by time-seek, with the
  midpoint as neutral. The eyes keep both look blends enabled at runtime so inherited overrides cannot disable them.
- **Transform.** Each eye's authored neutral local transform is captured on activation, and every frame rebuilds
  rotation from it, so gaze never drifts. The shared, clamped and smoothed yaw and pitch are transferred into each
  eye's parent frame; eyes may have different parents and positive non-uniform scale. Look blends are held at zero.
- **Ownership.** Each backend is the only writer of its outputs while active; transform-mode eyes must carry no
  authored animation tracks.

Blinking fires a one-shot blink animation at random intervals within a configured range, with a configured duration,
in both backends. Eye animation is a partial blend in the animation tree, parallel to other facial animation, in both
player and NPC trees.

Character import guarantees the eye animation contract: it creates an animation player when the source lacks one and
generates an `eyes` library with blink, horizontal and vertical look animations, with tracks discovered from the
model's eye blend shapes. A model without recognised eye shapes gets an invisible placeholder and no-op tracks.
Installation validates the library, animations and track targets before enabling the eyes.

### Head Orientation

The orienting controller is the NPC's head-target intent provider for the neck-spine IK (see
[Neck and Spine](player-body.md#neck-and-spine)). It reads only its character's look target, its world
position and how long the same cue has been assigned, and publishes a target transform and influence; zero influence
deactivates the neck-spine chain. It decides when and how far the head follows, never where to look, and tracks the
anchor itself, never saccade offsets.

#### Engagement

- **Saturation.** When the anchor direction leaves the eye comfort cone, the head makes the smallest change that
  brings predicted gaze back inside it, within the orientation envelope and without roll.
- **Sustained centring.** Once the same cue has been assigned continuously for the centring delay, the head centres
  on it fully, even when the eyes alone could reach. Head orientation encodes engagement, not geometry.
- **Glances.** Assignment duration alone separates glances from sustained looks; there is no speech or conversation
  detection. During a glance the head holds its pre-glance command relative to the character and keeps easing toward
  it, adding only the comfort correction a far glance needs. A new assignment resumes the policy; clearing releases.
  A new episode never inherits an earlier episode's held command.
- **Strain.** A target beyond the envelope drives the head to the envelope edge while the eyes keep tracking. Joint
  constraints remain the final authority on the achievable pose.

The comfort cone and envelope are per-axis and asymmetric, like a person's: by default the eyes carry about ±15°
horizontally, 10° up and 15° down, and the head turns up to about ±75° horizontally, 40° up and 55° down. The eye
limits themselves (35° horizontal, 25° vertical) belong to the eyes. The default centring delay is 0.6 s.

#### Motion

The head must read as slower than the eyes: engagement waits a short reaction delay at onset only, then rotates with
rate-limited smoothing and an influence ramp. Angle and engagement hysteresis stop a target near a threshold from
flapping the head. While engaged and still far from its target, the head must keep moving; a full freeze is a defect
unless it is a designed glance dwell, a saturation park awaiting centring, or a verified rest at the envelope limit.
On clear, the head eases toward the current animated pose without roll while influence decays; at zero influence,
animation owns the pose, including its authored roll. The eyes' one-metre fallback gaze never engages the head.

#### Reference Frames

Three references are kept apart: the upstream animated pose, the anatomical envelope and the commanded orientation.

- **Upstream input** is captured from the skeleton before head-target evaluation each frame: head and neck poses and
  the authored face, viewpoint and pivot offsets. Solved output is never read back as upstream input.
- **The envelope** comes from authored anatomical geometry, carried by the character root and never moved by idle
  animation or the solved pose.
- **Comfort feedback** is the previous evaluation's solved face, captured when the skeleton finishes updating and
  carried through the current root transform. Comfort is measured from the solved eye origin in the solved face's own
  frame.
- **Commands** are orientations in the stable anatomical frame. The published basis is rebuilt from the commanded
  forward and the character's up, so it carries no roll by construction.

The policy advances exactly once per skeleton evaluation with that evaluation's delta; a zero-delta recomposition
refreshes geometry without ageing any timer or state. Missing upstream input makes the provider inactive rather than
reconstructing a neutral pose from solved output. The engagement and aim logic is a Godot-free seam, so unit tests
drive it deterministically.

#### Aimed Origin and Stoop

The published target position orbits the upstream head around an authored neck pivot by the rotation from the
upstream face to the commanded face, so an unchanged command reproduces the upstream head exactly. Without a valid
pivot, the upstream head origin is published. For downward commands, the controller instead predicts a fold of the
neck and upper spine within each joint's authored constraint, re-anchored on this frame's animated pose and never
writing it. It blends from the orbit into the fold as downward demand grows, then carries the result round by yaw.
The look-down therefore spreads across the chain, with the head flexing the same way as the face, never
counter-extending at the skull base. Gaze prediction and publication share this one geometry. Unsupported geometry
falls back to the orbit construction with the reason reported, without deactivating the provider.

### Image Capture

`IVision` exposes the character's vision camera and an asynchronous capture that returns one fresh still image:

- **Player**: exactly the active XR runtime camera, resolved at player composition outside vision.
- **NPC**: a template-authored viewport under the head's viewpoint anchor, rendering nothing at rest. A capture
  re-syncs the camera from the eye origin and the camera's authored offset, because a camera in a viewport does not
  inherit the head's transform, renders exactly one frame, reads it back and restores the idle mode.

A capture never reconfigures a continuously rendering live view, publishes no percepts and changes no gaze. Each
image reflects its own render frame. Concurrent captures are serialised, each with its own frame. A missing, invalid
or freed camera fails clearly, and teardown invalidates in-flight captures. The reference templates' default rig is a
square image with a natural conversational field of view and a slight downward tilt, and every value can be
overridden per character. Image interpretation belongs to consumers (see
[Visual Context](awareness-of-space.md#visual-context)).

### Interfaces

- **Attention snapshot.** Immutable, keyed by canonical ID, ordered, timestamped. Its membership is the attended set;
  the context threshold marks context-eligible characters. Its values are what Character Minds reads for the
  intended attention order of the scene-decision roster (see [Character Minds](character-minds/index.md#current-gaps)).
- **Look target.** `IVision` lets one system assign or clear a cue, and lets any consumer read the current cue, its
  live position and its assignment. Only the gaze selector assigns.
- **Focus.** Faculties deriving from the active-look base observe the focused subject with stale-work protection.
- **Authoring surface.** `VisualCue`, `StaticVisualCue`, `VisualBounds`, `IVisualSubject` and `VisionOccluder`.
  Scene membership of visual subjects is defined by
  [Scene Context](characters.md#scene-context).
- **Head intent.** The orienting controller fills the character IK's head-intent slot with a roll-free target and an
  influence.
- **Gaze evidence.** The applied cue, its dwell time and the character's own-action description feed the shared
  scene-decision evidence, including the wait gate's.
- **Image capture.** The vision camera and still capture, for consumers such as Visual Context.
- **Latest visible cues.** The visible cues from the most recent survey, for Visual Context. Reading them runs no new
  visibility test; they may lag the live view by up to one survey interval and are absent before the first survey.

### Current Gaps

- **Relative position stops while still looking.** The faculty compares each sample with the last value it emitted
  for that subject and keeps that comparison for its whole lifetime, across focus changes. An unmoved subject is
  therefore reported once, the report expires after its short window, and a later look at the same unmoved subject
  reports nothing.
- **Attention and gaze dwell run in real time.** Attention decay and the applied cue's dwell time are both measured
  on wall-clock timers, so a pause still ages them: the first attention read after resuming applies the whole paused
  interval, and the dwell time reported to the decision model includes it.
- **Eye–head synchronisation in the blend-shape backend.** Only the transform backend composes the eyes in the late
  pass. The blend-shape backend, which no shipped character uses, still composes in the regular process pass, which
  can be a frame behind the presented head.

## Key Decisions

- **Senses publish; the mind interprets.** Senses know nothing about the mind, so new senses and faculties plug in
  through percept types without coupling.
- **Seeing someone is attention, not memory.** Visual presence would flood memory and the model with routine
  sightings; it only keeps attention alive.
- **Attention bounds the choice; the model makes it.** A fixed rule such as "look at the most attended" stares and
  feels mechanical. Letting the decision model choose from the scene gives natural wandering and turning to the
  person being addressed, while caps keep the question small.
- **One assigner of gaze.** Only the gaze selector assigns, and vision only presents, so sensing can never fight the
  selector for the eyes.
- **Head follows assignment duration, not semantics.** Inferring conversation would duplicate the gaze decision.
  Holding the same cue already means sustained attention, and quick changes already mean glances.
- **Keep upstream, envelope and solved pose apart.** Deriving neutral or the envelope from solved output makes idle
  sway, partial influence and IK roll accumulate into drift and cocked heads.
- **Roll-free by construction.** Stripping roll after the fact still lets it creep back; rebuilding the basis from
  forward and up cannot carry roll.
- **Predict the stoop from authored joint limits.** Rotating the head alone at the skull base reads as a swan neck;
  folding within the authored constraints spreads the look-down without retuning the IK.
- **Infer the eye backend from authoring.** A flag could disagree with the authored eye nodes; assignment alone
  cannot.

## Constraints

- **Threading.** Percept intake never blocks a publisher; faculties run serially; gaze assignment happens on the
  Godot thread. After teardown, no late work may assign a target, write eyes or publish head intent.
- **Identity.** Attention, gaze options and percepts use canonical full IDs, compared ordinally.
- **NPC-only.** Gaze selection and head orientation are composed only in NPC templates; the player's head stays
  XR-owned.
- **Eyes never depend on the mind.** Vision has no mind or attention dependency and no hard XR lookup where
  injection or authoring suffices.
- **Validated settings.** Survey interval, gaze cadence, poll intervals, relative-position thresholds and every head
  angle, delay and rate must be finite and validated before activation, with each envelope angle above its
  comfort-cone angle.
- **IK unchanged.** The orienting controller never changes the IK solver, modifier ordering or authored joint
  constraints.
- **Configuration surfaces.**
  - Mind exports: attention maximum, decay rate, retention and context thresholds.
  - Gaze selector: evaluation interval.
  - Orienting controller: neck pivot, comfort cone, envelope, centring and reaction delays, rates, smoothing,
    influence ramps, hysteresis margins and residual eccentricity.
  - Eyes: eye nodes, eye origin, survey interval, view-cone half angles, occluder mask and endpoint tolerance,
    saccade interval, speed and amplitude, eye limits, look smoothing, blink interval range and duration.
  - Focus faculties: poll interval; relative position's distance and direction thresholds.
  - Visual cues: ID, prominence, bounds, maximum distance and description.

## External Dependencies

- **Decision client**: answers the gaze question as part of the character's scene decisions, within its request
  deadline (see [Models and Decisions](character-minds/models-and-decisions.md#decision-client)).
- **Godot animation tree and skeleton modifiers**: eye time-seek and blink one-shot nodes, and the neck-spine CCDIK
  chain the head drives (see [Neck and Spine](player-body.md#neck-and-spine)).
- **Godot physics**: occlusion rays for visual surveys.
- **XR runtime**: the player's vision camera (see [Hand Tracking](hand-tracking.md#xr-runtime-boundary)).

## Verification

Tests must prove the rules in Design hold, especially these, which are easy to break:

- **Perception.** Exact-type percept declarations, non-blocking intake, ordered serial interpretation and contained
  faculty failure. Visual presence changes attention only. Position is reported for as long as focus lasts, keeps
  only the latest value, expires after focus ends and is never an event. Declared recipients resolve
  to the right addressee state without limiting who hears.
- **Attention.** Reinforcement saturates, decay evicts and stops while paused, snapshots are immutable and ordered,
  threshold ordering is validated, and no sensing or attention path assigns a look target.
- **Gaze selection.** Bounded, deterministic offers with unambiguous values; invalid cues excluded; both empty cases;
  revalidation when a subject vanishes or a cue becomes invalid. Scripted choices can pick a lower-prominence cue,
  hold on a repeat, switch and release with `none`, with no stale or redundant vision write. Cadence, coalesced
  nudges, refusal, failure backoff and cancellation behave as designed, with and without a due wait gate. Dwell time
  stops while paused. Teardown never clears the target.
- **Eyes.** Live-target and fallback resolution; bounded saccades returning to fixation; both eyes within a small
  angular error of the independently derived constrained direction while fixating, for fixed and moving targets,
  mixed axes and out-of-range directions, in both backends; quick acquisition without overshoot; backend inference
  and partial-pair rejection; drift-free transform rebuild; exclusive output ownership; blinking unchanged in both
  backends; import and installation validation.
- **Surveys and changes.** Only visible, non-self, enabled cues are reported, with occlusion and distance honoured;
  surveys never describe or touch gaze; one change percept per effective change, none for a repeat or an empty clear.
- **Head.** Saturation, sustained centring inside the comfort cone, glance hold and reset, release hysteresis,
  envelope strain and clear to zero influence. The published basis has no roll, even with an externally rolled head.
  A low target produces a distributed stoop with the head same-signed with the face pitch. No stall during transit to
  a sustained target. References stay independent of solved pose and idle animation; once-only advancement and
  zero-delta non-ageing hold. Player templates contain no controller.
- **Capture.** The player camera is the XR camera itself; NPC captures are fresh, re-synced to the eye origin and
  free of idle rendering; the live view is undisturbed; overlap, failure and teardown behave as designed. Rendered
  captures with the default rig frame a facing person naturally.
