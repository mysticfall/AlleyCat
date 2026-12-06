# Awareness Of Space

## Overview

Awareness of space gives agentic characters a picture of the space around them and lets them move through it. A
character-agnostic minimap renderer draws scene-authored markers on a world-coordinate grid. Visual context hands the
character's model a self-centred minimap and a fresh image from the character's own eyes, on request or before every
decision. Coordinate navigation tools let the model walk to grid coordinates, turn to compass bearings and stop, with
outcomes reported back later. The experience it must deliver is on the
[Awareness Of Space game page](../game/awareness-of-space.md).

## Design

### Parts

| Part                     | Role                                                                                      |
|--------------------------|-------------------------------------------------------------------------------------------|
| `MiniMapMarker`          | A scene node that puts one entity on the map, owning an ordered list of primitives.       |
| `MiniMapPrimitive`       | A rectangle, circle, triangle or label, authored in the marker's local ground plane.      |
| `MiniMapRenderer`        | A service that renders a requested area to SVG and a raster image.                        |
| Editor preview           | An editor addon previewing the scene's map and drawing primitive footprints as gizmos.    |
| Visual context           | Composes the self-centred minimap and own-eyes view for the agent session, by mode.      |
| Coordinate navigation    | `walk_to`, `turn_to` and `stop`, a per-session controller and its outcome observations.   |

`MiniMapMarker`, the primitives and `MiniMapRenderer` are extension points and authoring surfaces. Visual context and
coordinate navigation are composed by the agentic mind (see
[Character Minds](character-minds/memory-and-session.md#tools)).

### Minimap

#### Markers

Any scene entity appears on the map by hosting a marker anywhere beneath it. Markers join a dedicated scene group on
entering the tree and leave it on exiting, so membership tracks tree presence, including reparenting. The renderer
discovers markers by querying that group at render time; there is no registration API, central root, or character
special case, and it never uses the scene context. The reference character templates carry a marker with a circle,
a heading triangle and an identity label.

- **Primitives.** Rectangle (width and depth), circle (radius) and triangle (apex along local forward, so a triangle
  under a character shows its heading for free), each with an authored fill colour. There is no built-in category
  set or palette. A marker's primitives are an explicit ordered list; a duplicate entry is an authoring error and an
  empty list is legal.
- **Labels.** One label type with two flavours: authored text, or the canonical `FullId` of the nearest
  identifiable ancestor above the marker (see
  [Identity](characters.md#identity)). Labels carry a local offset and a text
  size. Identity text is never transliterated or normalised.
- **Projection.** The marker's world transform is projected onto the X/Z plane: height is ignored, yaw, non-uniform
  and mirroring scale apply, and tilt is projected rather than rejected, because markers ride on moving characters.
- **Draw order.** Each marker has an authored ordinal. Markers paint in ascending ordinal, then by scene node path,
  never by group iteration order; a marker's primitives paint in list order.

#### Rendering

A request names a world centre and optional settings, each overriding a documented service default: inclusion
distance (generous, so everything marked nearby is included), output size, margin, grid text and minimum grid
spacing, and marker overrides. The renderer also renders an explicit viewport and the whole coverage of a scene,
which the editor preview uses.

- **Capture.** One pass on the Godot main thread reads group membership, transforms and identity text into an
  immutable snapshot before composing, so a result never mixes states. Freed or deleting markers are excluded.
  Nothing is cached between requests.
- **Inclusion and framing.** A marker is included when its origin's ground distance from the centre is within the
  inclusion distance. The viewport is the bounding box of included footprints, label anchors included, unioned with
  the centre, expanded by the margin and widened along one axis to the plot area's aspect ratio under one uniform
  scale, never distorted. A small fixed minimum extent keeps a lone or collinear marker set from extreme zoom.
- **Grid.** An always-drawn grid in absolute world metres, +X right and +Z down, anchored at zero. Its step is the
  smallest of 1, 2 or 5 × 10ⁿ metres that keeps the minimum pixel spacing. X labels sit in a reserved top gutter and
  Z labels in a left gutter fitted to the widest label; the plot area is the image minus the gutters, and all marker
  ink is clipped to it. Along each axis a label overlapping the previous one is skipped; grid lines never are. When
  a gutter would take too large a share of a small image, the grid is drawn without labels.
- **Text.** All text becomes filled glyph outlines, so the SVG needs no text support or external fonts. Each
  character resolves through a bundled fallback chain: Inter first, keeping Latin metrics, then an OFL-licensed
  Hangul font. A character no bundled font covers omits the whole label, never part of it.
- **Output.** Self-contained SVG and an image rasterised in process at exactly the requested size, plus the
  viewport, scale, grid step and plot area used, and diagnostics. The same snapshot and settings give byte-identical
  SVG and identical pixels. Rendering writes no files and changes no scene state.

#### Label Placement

Marker labels place in one deterministic pass. Labels of overridden markers go first, then the rest in draw order.
Each label takes the first position from a fixed, bounded candidate list whose box overlaps no placed label, no other
marker's shapes and no gutter: its authored anchor, then a vertical stack above it, then a diagonal fan, stepping by
about one label row in image pixels so the rule holds at any zoom. A label that exhausts the list is omitted, unless
it belongs to an overridden marker, which then keeps its anchor. Displacement changes only where a label is drawn:
never its text, style, the framing or draw order. There are no leader lines and no iterative optimisation.

#### Marker Overrides

A request can restyle specific markers without touching the scene: a map from exact `FullId` to an optional colour,
which recolours every primitive of each matching marker, and optional label text, which replaces the text of every
label of each matching marker. Overrides never change geometry, inclusion, draw order, framing or the grid, and a
request without overrides renders exactly as if the feature did not exist. Only markers with an identifiable
ancestor can match. A null key or entry fails the request.

#### Edge Behaviour

- No markers in range: background and grid over a default extent, with a diagnostic; not a failure.
- Empty label text draws nothing. An invalid authored size or a non-finite value fails the render, naming the
  marker and primitive. A footprint that collapses in a live pose is skipped for that render.
- An identity label with no identifiable ancestor is omitted. In the editor, where character scripts do not run,
  this is an informational notice that the identity appears at runtime, naming the nearest scripted ancestor.
- An override key matching no marker in the group, before the distance filter, is reported and ignored.
- Diagnostics name markers by node path relative to the scene root, never through host UI trees.

#### Editor Preview

The preview opens on the whole coverage of the edited scene, then pans by dragging and zooms on top of the
automatic scale, through the production renderer, so editor and runtime produce the same fragments for the same
scene. It passes no overrides, surfaces diagnostics in its status, never starts gameplay, moves nodes or writes
assets, never shows a stale image after a failed refresh, and releases its resources on close or scene switch.

### Visual Context

`AI:VisualContextMode` selects how the session gets visual context. It is read once at session start and fixed for
the session. Values are trimmed and case-insensitive; unset or blank means `tools`, and any other value fails
locally, naming the key and its values. The shipped configuration documents the key without setting it.

| Mode    | Behaviour                                                                                         |
|---------|---------------------------------------------------------------------------------------------------|
| `tools` | The model can call the zero-argument `minimap` and `capture_view` tools. The default.            |
| `auto`  | As `tools`, and both images are also delivered before every logical request.                      |
| `off`   | No visual tools, no captures, no images. A call to either tool is rejected as unknown.            |

#### The Two Images

Both bind to the session's own character at composition; the model supplies no identity, position, distance or
framing, because it cannot know what matters before it has seen the map.

- **Minimap.** Centred on the character's live position, at the renderer's default inclusion distance, in a fixed
  portrait image with a tight margin, so the character and their neighbours fill it. A fixed grid-spacing override
  makes the grid resolve to one-metre steps at that framing, legible enough to read walking targets from. A marker
  override keyed by the character's `FullId` turns their marker gold and relabels it `*You*`. A character without a
  marker still gets a map. The model sees the raster image; the SVG stays internal.
- **View.** Exactly one fresh capture from the character's own vision camera. The camera, its framing and the
  capture rules belong to [Image Capture](attention-and-gaze.md#image-capture).

Neither creates an observation or changes the world. A missing camera, failed capture or unavailable renderer yields
a textual error result in place of an image. The tool descriptions state the zero-argument, self-bound shape, what
they return, that failure returns an error, and that images are ephemeral, so current visuals need a fresh call.

#### Delivered Text

Each image arrives with text. A tool call's text records the capture: kind, game time and, for a map, its centre
and inclusion radius. The centre is the character's own position, deliberately kept. The automatic delivery's
text instead tells the model what the image is and to treat it as a visual cue for the current scene, with no
capture facts. A view's text, in both modes, then adds through one shared path:

- **Head direction.** One second-person line when the character's look target lies outside the front cone of their
  body facing: turned to the left or right, or back over the left or right shoulder. It names no target and is
  omitted when the look target lies ahead. It exists because the view comes from a turned head while the minimap
  shows body facing. By design it follows where the character looks, not the head's current pose, so during a brief
  glance that moves only the eyes it already states the turn.
- **Visible details.** A `Visible details:` list with one line per cue the eyes' latest survey reports visible (see
  [Surveys and Look-Target Changes](attention-and-gaze.md#surveys-and-look-target-changes) for what counts as
  visible). Each line gives the owner's backticked canonical ID, the cue ID and its rendered description (see
  [Stories And Lore](stories-and-lore.md#presentation)). Lines are capped at eight and ordered by owner ID, then cue
  order. A cue whose description fails or is blank is skipped silently, without affecting the others.

The two additions are composed in one attempt, head direction first. If that attempt fails, a warning is logged and
the text keeps only what was composed before the failure, so a failing list still leaves the head-direction line;
the image is never affected. A minimap's text carries neither addition, and never the character's own position
sentence used by navigation outcomes.

#### Automatic Delivery

At every logical request materialisation in `auto` mode, both images are captured and one fabricated exchange is
composed from the successful captures: an assistant message with a zero-argument call per image, using the real tool
names, and the matching results. It sits immediately before the current-scene message and is never retained. Exact
retries and recovery within that request reuse it; the next logical request, after an accepted response or a
fresh-turn invalidation, rebuilds it from new captures. A failed capture is omitted with a warning; with none
successful, no exchange is added. Fabricated call IDs use their own part of the runtime call-ID namespace. How
images ride each provider protocol is defined by
[Models and Decisions](character-minds/models-and-decisions.md#conversational-provider).

#### Image Lifetime

An image from the character's own tool call is shown at its exchange until the session materialises a fresh
replacement request; continuations, retries and recovery keep it. It is then replaced in place by a placeholder
recording its kind, centre and area for a map, and capture time, inviting a fresh capture; the call and its result
message stay (see [Retention](character-minds/memory-and-session.md#retention)). An automatically delivered image
lives only in its own request cycle and leaves no placeholder. With session transcripts on, each image is written
once beside the turn page that carried it (see [Transcripts](character-minds/transcripts.md)).

### Coordinate Navigation

The three tools are composed only when the character has a navigation component at composition time, which comes
after component projection so role-installed navigation counts; otherwise they are rejected as unknown. They bind
the character's navigation; the model supplies no identity. This is the supplementary mode: a planned name-based tool
("go to the door") will be the main one, so names, descriptions and results speak only of coordinates and bearings.

#### Coordinates, Bearings and Pace

- **Coordinates** are absolute world metres as labelled on the minimap grid, with no offset or rotation. The
  destination's height comes from the navigation map.
- **Bearings** are compass degrees: 0 up the map (−Z), 90 right (+X), 180 down (+Z), 270 left (−X), clockwise. One
  shared conversion maps bearings to world facing and back. Any finite value is normalised into [0, 360); a
  non-finite coordinate or bearing is refused. An arrival heading is the direction to face after arriving, judged
  from the destination point on the map, not from where the character stands now.
- **Pace** is `stroll`, `walk` (the default) or `hurry`, mapped to increasing normalised speeds of the navigation.
  The model never sets a raw speed; an unknown pace is refused.

The descriptions teach exactly these conventions. `walk_to`'s also says that without a heading the character keeps
facing the way they walked, that a new walk replaces the current one, and that a direction judged from the
destination, such as facing a person, is better done by omitting the heading and calling `turn_to` after arriving.

#### Requests

- **`walk_to`** submits one navigation destination with a terminal facing: the given heading, or else the bearing of
  the planned route's final segment, falling back to the straight line, then the current facing. The realised
  approach can differ from the plan, so a turn on the spot after arrival is allowed.
- **`turn_to`** submits a destination at the current position with the requested facing, so navigation turns in
  place.
- **`stop`** clears the destination; the character idles where it stands. With nothing moving it is a no-op.

Calls never block. Each returns as soon as navigation accepts or refuses: a start confirmation naming the pace and
any heading, and whether it replaced an earlier move, or a refusal naming the reason (invalid, unreachable, not ready,
or too many unacknowledged outcomes). A refusal changes nothing, including a move under way. A move accepted during
another replaces it from the current motion without returning to idle. Other tools, including `speak`, stay usable
while moving; the tools add no wait or lock.

#### Outcomes

Every started `walk_to` or `turn_to` receives exactly one outcome within a running session, mapped from the
navigation's terminal outcome: `arrived`, `failed` with a reason (failed, blocked, or any cancellation other than
`stop`), `stopped`, or `replaced`. Outcomes are event observations in the character's timeline and never expire.

- **Publishing.** `replaced` and `stopped` are published during the `walk_to`, `turn_to` or `stop` call that caused
  them, because navigation commits those records at once. `arrived` and `failed` are published when the controller
  polls navigation's terminal records, each frame on the main thread. Each record is acknowledged once published.
- **Visibility.** The model sees an outcome only through the `scene_update` exchange of the next request that
  materialises after the mind accepts it (see [Scene Delivery](character-minds/memory-and-session.md#scene-delivery)).
  A request already in flight is never changed or cancelled, because outcomes raise no fresh-turn signal; the
  outcome waits for the following request.
- **Order and pile-up.** Outcomes are delivered exactly once, in the order the mind accepted them, interleaved with
  other observations by timeline order. Several outcomes waiting for the same request arrive together in that one
  exchange, one line each with how long ago it happened. A replacement followed by an arrival therefore reads as
  "replaced", then "arrived".
- **Waking.** `arrived` and `failed` opt in to waking a parked character with the act-now reason (see
  [Wait Gate](character-minds/pacing.md#wait-gate)). A parked wait ends at once and the next request carries the
  outcome. An outcome accepted during a running turn stays wake-pending until a request presents it, so a wait that
  starts before then ends immediately.
- `stopped` and `replaced` never wake: the character's own call caused them and its result already said so. They
  arrive with the next ordinary request.
- Each outcome text ends with the character's final position and heading, "You are at (x, z), facing N°.", to
  0.1 m and whole degrees in invariant culture, from one shared formatter. Outcomes carry no image.

When the session ends, the controller is released on the main thread: an active move it started is cancelled and its
records are acknowledged without publishing outcomes, since no session remains to receive them.

### Interfaces

- **Marker authoring surface.** `MiniMapMarker`, the primitive types and the marker scene group; any scene can add
  markers, and character templates need nothing else.
- **`MiniMapRenderer`.** A dependency-injected service with centre, explicit-viewport and coverage renders. It
  guarantees snapshot consistency, determinism, no side effects, contained edge behaviour and `FullId`-keyed
  overrides.
- **Visual context images.** Immutable image payloads: minimap PNG or view JPEG, with kind, centre and inclusion
  radius where meaningful, and capture game time. The agent session presents and disposes of them, and transcripts
  write them.
- **`AI:VisualContextMode`.** The configuration surface, fixed per session.
- **Navigation outcome observation.** One per started move, with kind, failure reason, final position and bearing;
  arrival and failure are wake-eligible.

## Key Decisions

- **Markers, not characters.** The renderer knows only markers and identity, so walls, props and people share one
  mechanism, and emphasis such as `*You*` lives in the request, not in a character API.
- **Glyph outlines, not SVG text.** Godot's SVG import does not render text; outlines with a bundled fallback chain
  render identically in editor and runtime and keep non-Latin identities native.
- **No model-chosen framing.** The model cannot judge distances before seeing the map, so centre, reach and size are
  fixed and the map always centres on the caller.
- **Pictures are context, not memory.** Characters move, so lingering pixels mislead; retained images give way to a
  placeholder, and automatic images never outlive their request.
- **Same content in both modes.** One composition path for the head-direction line and visible details means
  delivery mode can never change what the model is told.
- **Head direction from the look target.** A view from a turned head contradicts body-facing imagery; stating only
  the direction reconciles the two without leaking where the character looks.
- **Absolute coordinates read off the map.** The grid labels are the only shared frame between the image and the
  tools, so no subject-relative transform can drift between them.
- **Non-blocking moves with later outcomes.** Waiting for arrival would freeze reasoning and speech; waking only on
  arrival or failure gives prompt reactions without extra turns for the character's own stops and replacements.

## Constraints

- **Threading.** Minimap capture, view capture, navigation calls and outcome polling run on the Godot main thread.
- **Character-agnostic renderer.** No scene-context or character API, no character special cases.
- **Determinism.** Map output is a pure function of the snapshot and settings: invariant number formatting, escaped
  strings, no timestamps or random IDs.
- **Trusted binding.** Visual and navigation tools bind the session's character at composition; the model supplies
  only coordinates, bearings and pace.
- **No side effects.** Visual tools create no observation and change no world state. Navigation tool results carry
  no observation and no image.
- **Contained failure.** Capture and render failures become error results or omissions; the session continues.
- **Configuration surfaces.**
  - `AI:VisualContextMode`.
  - Renderer defaults: inclusion distance, output size, margin, grid text size and minimum spacing.
  - Markers: primitives, colours, sizes, label flavour, text, offset and size, draw ordinal.

## External Dependencies

- **Godot SVG rasteriser**: converts the composed SVG to an image in process.
- **Bundled fonts**: Inter and an OFL-licensed Hangul font under `game/assets/fonts/` for glyph outlines.
- **NPC navigation**: destination requests with terminal facing, normalised speed, replacement, refusals and
  terminal outcomes. Reachability, pathfinding, movement and tolerances belong to
  [Character Movement](character-movement.md#navigation-requests).
- **Godot navigation server**: read-only route and closest-point queries on the navigation map, used only to pick
  the headingless arrival bearing and the destination height. Whether a spot is reachable is navigation's answer.
- **Vision**: the character's camera, still capture and latest visible cues (see
  [Attention And Gaze](attention-and-gaze.md#interfaces)).
- **Agent session**: tool composition, request materialisation, retention, observation queue and wake contract (see
  [Character Minds](character-minds/index.md)).

## Verification

Commands for the minimap demo, editor screenshots and the navigation test arena are in
[Scene and Motion Test Commands][test-commands].

[test-commands]: ../../.opencode/skills/godot-integration-testing/references/scene-and-motion-commands.md

Tests must prove the rules in Design hold, especially these, which are easy to break:

- **Markers.** Group registration follows tree entry and exit, including re-entry; duplicate primitives are
  rejected; the renderer uses no scene-context or character API.
- **Rendering.** Distance-boundary inclusion; bounding box, centre union, margin, minimum extent and aspect fit;
  projection onto the plot area; snapshot capture excluding freed markers; ordering independent of group order;
  byte-identical repeats; exact output size.
- **Grid and text.** Zero-anchored steps at several scales, negative coordinates, no marker ink in the gutters, an
  empty corner, no overlapping grid labels, the small-image fallback; Latin from Inter, Hangul from the fallback, and
  whole-label omission for uncovered characters.
- **Labels and overrides.** Placement order, the three clearance checks, last-resort omission, overridden labels
  never omitted, unchanged framing; overrides restyling only matching markers, unused keys reported, null entries
  rejected, and renders without overrides unchanged.
- **Edges and editor.** Every edge case above, the editor-only identity notice, scope-relative paths; editor and
  runtime fragments equal, with no gameplay side effects or stale images.
- **Visual context.** Mode parsing, default and rejection; inventory per mode; the minimap's centre, settings and
  `*You*` override; one fresh view frame; contained failures with no side effects; descriptions accurate.
- **Automatic delivery.** One fabricated exchange per logical request before the current-scene message, reuse
  across retries and recovery, rebuild after acceptance or invalidation, no earlier image in a later request,
  omission of failed captures, distinct call IDs, and correct carriage on both provider protocols.
- **Delivered text and lifetime.** Each head-direction bucket and its omissions; the visible-details list, its cap,
  order and omissions; identical additions in both modes; disposal only at fresh replacement with an accurate
  placeholder; transcript image files only when enabled.
- **Navigation.** Composition only for navigating characters; bearing conversion and normalisation; pace mapping and
  default; the headingless facing order; refusals leaving a move running; exactly one outcome per started move
  through replacement and `stop`; waking rules, including pending-until-presented; release at session end; the
  shared position text and rounding.
- **Navigation in play.** On a reference character, `walk_to` reaches the spot and heading within navigation
  tolerances. A headingless walk ends facing its planned route's final segment within navigation's facing tolerance,
  and within 30° of the direction it actually arrived from; any turn after arrival is not checked. `turn_to` turns
  in place, and `stop` ends a walk with `stopped`. A role-installed reference NPC's first request carries all three
  tools.
- **Live model.** A five-task run with real prompts and maps but simulated movement: every call valid, position
  within 0.75 m (1.5 m beside an occupied target) in at least 80 % of walking tasks, heading within 30° in at least
  80 % of facing tasks. Facing a person judged from the destination is measured, not gated.
- Fixtures use reference characters only.
