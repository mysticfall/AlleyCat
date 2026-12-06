# Characters

## Overview

Every character, player or not, is one Godot `CharacterBody3D` root on a humanoid model. The root is the character's
single gameplay handle: it carries the character's identity and exposes its embodied capabilities (eyes, voice,
hearing, hands and navigation) through one deterministic component projection. Characters are assembled from three
authored layers (the character's own imported model, an optional per-character template and a role installer) so
that shared templates supply the whole runtime and each character owns only what is truly theirs. A scene context
gives other systems a snapshot of which characters are present, which one is the player, and the active content.
The experience it must deliver is on the [Characters game page](../game/characters.md).

## Design

### Parts

| Part                 | Role                                                                                   |
|----------------------|----------------------------------------------------------------------------------------|
| Humanoid skeleton    | Godot's humanoid skeleton profile as the bone contract every model is imported to.     |
| `ICharacter`         | The embodied humanoid character contract other systems depend on.                     |
| Character root       | The concrete root: identity, capability references, component projection, cues.        |
| Player root          | The player-role root type; adds player-only composition.                               |
| `IIdentifiable`      | The typed identity contract: local ID, type and canonical full ID.                     |
| Base templates       | Role-neutral female and male templates holding everything both roles share.           |
| Role templates       | NPC and player templates built on a base, holding role-specific runtime.              |
| Role installers      | One per role; install a template chain onto a character's imported model.             |
| Character runtime    | The installer step that finalises the root: wiring, validation, identity, projection.  |
| Scene context        | `ISceneContextProvider` and `ISceneContext`: present characters, player, content.      |

`ICharacter`, `IIdentifiable`, `ISceneContextProvider` and `ISceneContext` are the contracts other systems use. The
role installers, role templates and the per-character template are the authoring surfaces for content authors.

### Humanoid Skeleton

Every character model is imported onto Godot's `SkeletonProfileHumanoid`: its bone names and hierarchy are the one
integration contract for IK, retargeting, animation, hand tracking, lip-sync and tooling. Imports map the model's
bones to the profile with a shared bone map, so no system needs per-character bone names. The reference profile
stays aligned with Godot's humanoid profile, without incompatible overrides.

- **Fingers.** The finger set is exactly fifteen bones per side, as the profile defines them: thumb metacarpal,
  proximal and distal, and proximal, intermediate and distal for each other finger. There are no palm, fingertip or
  non-thumb metacarpal bones to target.
- **Deform helpers.** A model may add deform-only helper bones outside the profile, such as the forearm twist bone
  (see [Forearm Twist](player-body.md#forearm-twist)). Helpers never enter the profile, bone map, retargeting, IK
  chains, physical rigs or hand targets.

Beyond the skeleton, a working character has: the imported visual root, an animation player and animation tree, a
viewpoint and hand anchors and other attachment points, a dynamic physical rig generated from a body collider
profile (see [Physical Body](player-body.md#physical-body)), and eye blend shapes bound per character (see
[Eyes](attention-and-gaze.md#eyes)). No system depends on a concrete model's node or mesh names, except
reference-only fixtures and tests.

### Character Root

`ICharacter` is the contract for the current, fully embodied humanoid character. It aggregates the holder traits of
each capability group, each owned by its own area:

- hands (`IHasHands`, [Touch And Grabbing](touch-and-grabbing/index.md#interfaces));
- vision and visual subject (`IHasVision` and `IVisualSubject`, which brings the spatial transform trait;
  [Attention And Gaze](attention-and-gaze.md#interfaces));
- voice and hearing (`IHasVoice` and `IHasHearing`, [Speech](speech.md#interfaces));
- navigation (`INavigator`, [Character Movement](character-movement.md#interfaces));
- identity (`IIdentifiable`, with type `char`; see [Identity](#identity)).

It is a component holder in the sense of the
[component system](runtime-foundations/index.md#components), so capabilities resolve locally through the
character rather than through scene paths. There are no optional future character kinds or non-humanoid trait sets.
Consumers depend on `ICharacter`, not on the concrete root type.

The concrete root extends `CharacterBody3D` and implements `ICharacter`; non-player characters use it directly. The
player role uses a derived player root type, which implements the player-role interface. That interface is a role
marker: it adds no capability to `ICharacter`. Everything player-only, such as posture solving, controls and player
movement, is composition the player template installs. Every installed character
scene root is one of these two: character model imports attach the root script to the imported scene root, with a
`CharacterBody3D`-compatible root type, so the root exists from import onwards rather than being inserted later.

**Capability references.** The root holds explicit, template-authored references to the character's eyes, voice,
left and right hands, plus navigation and hearing for non-player characters. Navigation is required for a
non-player character, and installation enforces it (see [Current Gaps](#current-gaps)); the player has neither
navigation nor hearing. These references are the source of
truth for the capability set. They are never found by scanning the scene tree, and there is no generic authored
component list.

**Component projection.** Refreshing the root rebuilds its components as a deterministic projection of those
references, in a fixed order: eyes, navigation, voice, hearing, left hand, right hand. The player's projection
skips navigation and hearing. Each configured sense appears exactly once, even when it is also a
required capability. The refresh fails clearly when eyes, voice or either hand is missing, when a hand is on the
wrong side, or when two references point at the same component. After it commits, the root publishes a projection
refresh notification at the core level; subscribers do their own rebinding, so the character never depends on the
mind.

**Voice.** The projection is the only authored source of a character's voice. Minds, tools and speech resolve the
voice from the character; nothing else authors or duplicates an output-voice reference.

**Senses.** Non-player characters get vision (from their eyes) and hearing through this ordinary projection (see
[Perception](attention-and-gaze.md#perception)). There is no bespoke perception component, and character and
modality code never depends on the mind, although a scene may place a mind beneath the character.

**Visual cues.** The root owns the character's published visual cues. Each base template authors exactly one cue,
`face`, on the head beside the viewpoint, with placeholder text; each character overrides its
description in their own layer rather than replacing the cue. The root validates its cues when it publishes or
explicitly refreshes them: IDs are non-empty and unique, and the root must be each cue's nearest cue provider. Once
published, the cue set does not change until the next explicit refresh, and gaze code never reconciles or filters
cue ownership while scanning (see [Visual Cues and Subjects](attention-and-gaze.md#visual-cues-and-subjects)).

**Motion mount.** The root names the reference rest-pose asset the shared motion runtime uses, inherited from the
template chain unless the character overrides it. When the character enters the tree, the root mounts that runtime
on its own skeleton (see [Shared Motion Runtime](player-movement.md#shared-motion-runtime)).

Movement differs by role and stays separate: non-player characters navigate through
[Character Movement](character-movement.md), and the player's template installs player movement (see
[Player Movement](player-movement.md)). The two may share only small, clearly neutral infrastructure, never a common
scheduler or a role-agnostic movement model.

### Identity

`IIdentifiable` gives game objects one typed identity:

- **Local ID.** Mutable and authored per asset. It is one or more segments joined by single underscores. Each
  segment holds letters, decimal digits and combining marks; the first segment starts with a letter, later ones
  with a letter or digit, and a combining mark always follows a letter or digit. Cased letters must be lower-case;
  uncased scripts such as Hangul are accepted, and plain ASCII lower `snake_case` is valid unchanged.
- **Rejected.** Empty IDs, upper-case letters, whitespace, control and format characters, path punctuation, colons,
  and leading, trailing or repeated underscores. These rules keep an ID usable as a single path component, for
  example as a transcript directory name; no wider filesystem portability is promised.
- **Type.** Mandatory, read-only ASCII lower `snake_case`. The vocabulary is `char` (characters), `loc` (locations)
  and `voice` (voices).
- **Full ID.** Exactly `Type:Id`, such as `char:vadim`. Every reference from one object to another uses the full
  ID; a local ID is never a cross-object reference.

Validation is purely lexical. Nothing is normalised, case-folded, transliterated or checked for look-alikes: IDs and
full IDs compare as exact ordinal strings, so canonically equivalent Unicode sequences stay distinct. An ID is
validated at the boundary where its object becomes available to other systems: character installation and scene
context construction.

A character's voice takes the character's final local ID during installation, so its full ID is
`voice:<character-id>` (see [Speech Constraints](speech.md#constraints)). Templates carry valid placeholder voice
IDs, which installation replaces and then validates. The voice ID and the voiceprint support attribution only;
neither proves that a voice belongs to a character.

Templates see characters through the
[curated template surface](character-minds/prompts-and-templating.md#templating): the full ID resolves, the bare
local ID never does.

### Composition

Every character asset is composed from exactly three authored layers. Base and role templates are installer inputs
only; a character scene never parents them at any depth.

1. **Character scene.** Rooted in an instance of the character's own model import. It authors only what the
   character owns:
   - the root ID, so identity is valid from instantiation, before any installer runs;
   - group memberships: `Actors`, `VisualSubjects` and, for the player, `Player`. The character scene is their
     only owner; templates don't author them (see [Current Gaps](#current-gaps));
   - the player root script, for the player role;
   - new nodes that must attach to the character's own imported content, such as a separately rigged pair of eyes;
   - the character's role installer.
2. **Per-character template (optional).** Named `<character>_template.tscn`, or `<character>_<role>_template.tscn`
   when the character ships in several roles, beside the character scene. Its root instances a role template, and it
   carries only per-character content: calibration of template-provided nodes such as speech generator settings or
   the appearance cue's description, calibration of the template-provided mind, new nodes such as the scenario
   manager, and the character's
   [animation catalogue](character-movement.md#animation-catalogue) contributions. A character with nothing to
   customise has no local template, and the installer points straight at the role template.
3. **Role installer.** An instance of the NPC or player installer scene. Per character it sets the template (the
   local template or the role template), the template baseline (the character's body-type model, female or male)
   and, where one exists, the character's body collider profile.

The shipped templates are a role-neutral female and male base, an NPC template on each, and a female player
template. Base content stays role-neutral: player-only posture solving, pose states, hip reconciliation and optical
finger retargeting live in the player template, and non-player IK and its providers in the NPC templates (see
[Player Body](player-body.md) and [Finger Retargeting](hand-tracking.md#finger-retargeting)). The player template
also owns the player's animation tree root, which installation binds rather than loading it from code.

The authoring contract is that intentional set. Editor saves accumulate override noise, such as float-jitter
transforms and redundant re-exports; that noise is not required state and must not be copied into new characters.

### Installation

A role installer installs its template chain onto the character's imported model. It follows the generic
[Scene Installers](runtime-foundations/scene-installers.md): template copy and reference rebasing,
baseline-aware installation and target-scene precedence. The character-specific rules are these:

- **Coordinator and modules.** The role installer root loads the template, resolves the target and template
  skeletons once, builds a typed installation context and delegates to ordered child installers. It copies nothing
  itself. Children own their subtree placement, copy mode, binding and idempotency, and take the template, skeletons
  and collider profile only from that context; they expose no template, resource or skeleton settings of their own.
- **Baseline.** The template baseline is the body-type model the template chain is built on. Only content the
  template chain adds beyond it is installed, so a character never receives a second copy of the reference body or
  skeleton. The baseline selects topology only; it does not count as the character's own authored values.
- **Precedence.** Values the character scene or local template sets explicitly, including transforms and the root's
  own settings, win over template defaults. Everything else refreshes from the template on every install, and new or
  missing nodes, including nested ones under reused subtrees, arrive complete. Installer-owned output is preserved.
- **Facing.** The base templates hold the one facing correction, a half turn about the vertical axis on the model's
  container node. It reaches every character, whatever the container is called, through baseline propagation. The
  base owns facing: character scenes never author their own container transform, since under precedence a local
  value would block the base one.
- **Collider profile.** The physical rig installer applies the profile from the role installer root first, then its
  own default, then the copied template rig's profile. Characters never reach into the rig installer to change it.
- **Wiring.** Reusable wiring stays authored in templates. Exported node references are rebased from the template to
  the corresponding target nodes; code is limited to generic rebasing and validation and never encodes capability
  topology.

The character runtime step then finalises the root, before any dependent subsystem uses it:

1. Copy the template root's settings onto the character root, under precedence; a template-carried ID transfers
   here too. Visual cues the character has already resolved are kept.
2. Rebase template references and bind the animation tree and player, including the eye animation library.
3. Validate: the root is a character root; eyes and hands, where present, are fully wired; the character and
   template declare the same role, player or NPC; a non-player character has navigation; hearing is present
   exactly when the template declares it. A missing eyes or hand reference is caught by the projection refresh in
   step 5.
4. Validate the character's identity, assign the final ID to its voice and validate the voice's identity.
5. Refresh the component projection.

A failed step fails that character's installation; a capability that cannot be rebased fails it too. Installation
runs automatically when the character scene loads at runtime, and can also be run in the editor so the assembled
result is inspectable.

### Scene Context

`ISceneContextProvider` builds an `ISceneContext`, a snapshot of the current scene. Consumers obtain the provider
only through [service resolution](runtime-foundations/index.md#service-resolution); there is no static
accessor.

- **Characters.** Discovered from the `Actors` group. `Actors` is strict: every member must be an `ICharacter`, and
  any other node there is an authoring error that fails at once. Items and other objects are never actors. The
  collection is unordered.
- **Validation.** Construction rejects invalid character identities and exact duplicate full IDs. Case-only
  differences are distinct identities, not duplicates.
- **Player.** The discovered character that is a node in the `Player` group, resolved once when the snapshot is
  built and never re-queried. A `Player` member outside `Actors` is not seen. A scene has at most one player:
  - two or more players are an authoring error and fail snapshot construction;
  - a scene without a player is legal. Its snapshot builds, reading its player fails, and every consumer copes
    with a missing player rather than reading it unguarded (see [Current Gaps](#current-gaps)). The decision wait,
    for example, treats a missing player as "no player speech";
  - Player Body's XR binding queries the `Player` group live and binds the first player body it finds. Two
    perceptions also check the group live: speech marks the player's words as player-authored for the
    [player speech latency](character-minds/memory-and-session.md#speech-semantics) workaround, and
    stance and gait sight skips the player (see [Mind Integration](character-movement.md#mind-integration)).
- **Lookup.** Find and resolve a present object by its full ID, compared exactly. Find returns nothing on a miss;
  resolve fails. Each identity type maps to one discovery group, and the only mapping is `char` to `Actors`. A type
  without a mapping has no members: no other group is scanned and no membership is inferred.
- **Content.** The [current-content context](content-packs.md#current-content-context), exposed for convenience.
  Scene context adds no lore, prompt, retrieval or content-path rules of its own.

Membership is fixed when the snapshot is built, but the characters and nodes it returns are live objects. A
consumer takes a fresh snapshot to see changes, or holds one for a bounded piece of work.

`VisualSubjects` is a separate group for everything that can be looked at. It neither implies nor relaxes `Actors`;
[Attention And Gaze](attention-and-gaze.md#surveys-and-look-target-changes) owns its queries and validation. The
minimap finds its markers through its own group, not the scene context (see
[Markers](awareness-of-space.md#markers)).

### Interfaces

- **`ICharacter`.** One embodied humanoid: identity with type `char`, the capability traits above and local
  component resolution. Guarantees a validated, deterministic projection once installed.
- **Projection refresh notification.** Raised after a projection commits; consumers can also ask whether one has
  committed and wait for it before reading capabilities.
- **`IIdentifiable`.** Local ID, type and full ID with the grammar above; full IDs are the only cross-object
  reference and compare ordinally.
- **`ISceneContextProvider` and `ISceneContext`.** A snapshot with unordered characters, the player, the current
  content context, and find and resolve by full ID. Membership is fixed at construction; objects stay live.
- **`Player` group.** Marks the human-controlled character. Systems that serve the human, such as the player's
  [XR binding](player-body.md#player-vr-integration), use it to find the player's body. Character Minds also reads
  it live for player-authored speech and to skip the player's stance and gait; that page owns those rules. Group
  membership itself is never rendered to a model; see the `player` template value gap.

### Current Gaps

The code does not yet follow this design here:

- **Navigation not enforced.** Non-player characters must have navigation, but installation and projection accept
  a non-player character without it.
- **Membership authored twice.** The base templates also author `Actors` and `VisualSubjects`, and installation
  carries the template's memberships to the character, so each character scene repeats them.
- **Unguarded player read at session start.** A mind reads the player unguarded when its session starts, so in a
  scene without a player that character's session fails (see [Character Minds](character-minds/index.md)). The read
  feeds the `player` template value below; removing that value closes this gap.
- **A `player` template value.** The mind's render context still names the player separately; see
  [Character Minds Current Gaps](character-minds/index.md#current-gaps).

## Key Decisions

- **One root per character.** Gameplay treats a character as one embodied actor, so the root is the dependency hub
  and capabilities are reached through it instead of through scene paths. Existing subsystem contracts stay with
  their areas; the root aggregates them rather than re-exposing hands, eyes or voice through its own API.
- **Explicit references, not discovery.** Capability references are authored on the root, and the projection is
  derived from them in a fixed order. Scanning the tree would make the capability set depend on scene layout and
  could silently pick up the wrong node.
- **The player is built like any other character.** Both roles share the base templates, the root type family and
  the projection, so non-player characters perceive the player as another character
  ([The Player Is Just Another Character](../game/vision.md#the-player-is-just-another-character)). The player-role
  interface is only a marker, so nothing can consume a player-only capability through `ICharacter`. Controls and
  movement differ by role; the few mind-side differences follow from how the player plays (see
  [`Player` group](#interfaces)).
- **Templates are the wiring.** Reusable topology and references live in inspectable template scenes, copied and
  rebased at install. A contributor reads a template to see how a role is wired; code only rebases and validates.
- **Three layers, one home per decision.** Identity and membership belong to the character scene, calibration to
  the local template, and everything shared to the base and role templates. Shared templates therefore stay
  character-agnostic, and a template improvement reaches every character without overwriting their settings.
- **Identity before installation.** The ID lives on the character scene so it is valid the moment the scene is
  instantiated; some consumers read it before the installer runs.
- **Typed full IDs.** Local IDs stay readable and authorable per asset, in the author's own script, while the type
  prefix keeps references unambiguous across characters, locations and voices.
- **No normalisation.** Exact ordinal comparison is predictable and cheap. Normalising or transliterating would
  change identities authors wrote and would need a policy the game does not have.
- **A strict actor group.** Failing on any non-character in `Actors` keeps scene context trustworthy, and keeping
  items and visual subjects out of it stops objects being mistaken for people.
- **Snapshots with live objects.** A fixed membership gives consumers a stable picture for a piece of work, while
  live references keep positions and state current without rebuilding the snapshot.

## Constraints

- Every character model uses Godot's humanoid skeleton profile and its fifteen finger bones per side; helper bones
  stay outside it.
- Every installed character root is the character root type or the player root type, both `CharacterBody3D`.
- The projection order is fixed. Eyes, voice and both hands are required, and so is navigation for a non-player
  character.
- Character code never depends on the mind.
- Local IDs follow the grammar above, types are ASCII lower `snake_case`, and full IDs are exactly `Type:Id`.
  Identity comparison is exact and ordinal everywhere.
- Scene context is reached only through service resolution, and its membership never changes after construction.
- `Actors` holds only characters. A scene has at most one player; a snapshot with two players fails, and consumers
  cope with none.
- Shared base and role templates contain nothing specific to one character and author no scene-group membership.
- Character scenes never author their own model container transform; the base owns facing.

## External Dependencies

- **Godot `SkeletonProfileHumanoid` and bone maps.** The skeleton contract and the import-time bone mapping.
- **Godot scene import.** Attaches the character root script and root type to imported models.
- **Godot scene groups.** `Actors`, `VisualSubjects` and `Player` membership.
- **[Character Generator](developer-tools/character-generator.md).** Produces models, sidecars and collider
  sources that meet this contract.

## Verification

- The reference profile matches Godot's humanoid profile, with exactly the canonical thirty finger bones and no
  helper bones in it.
- Model imports attach the character root script to a `CharacterBody3D`-compatible root.
- The projection follows the fixed order for each role, includes every configured sense exactly once, and fails
  clearly on a missing eyes, voice or hand reference, a wrong-side hand or a duplicate reference. Installing a
  non-player character without navigation fails.
- Non-player compositions configure vision and hearing; character code has no mind dependency; the projection
  notification fires after commit.
- Visual-cue publication rejects empty or duplicate IDs and cues owned by another provider; every shipped character
  keeps the shared `face` cue and returns its own appearance description.
- Installation keeps explicitly authored values, including transforms and root settings, refreshes everything else,
  installs nested additions under reused subtrees, and does not treat the baseline as authored values.
- A template-carried ID transfers before voice assignment, and the final character ID drives the voice ID, for
  ASCII and non-ASCII IDs alike; a role mismatch or missing root fails clearly.
- The base facing rotation reaches characters with custom-named model containers, and a character's own container
  transform blocks it.
- The local-ID grammar accepts and rejects the classes above, types stay ASCII, and canonically equivalent sequences
  stay distinct.
- Scene context rejects non-characters in `Actors`, invalid and duplicate identities, and two players; resolves the
  player once without later group queries; finds and resolves by exact full ID; and has no members for unmapped
  types. A player-less snapshot builds, and no consumer fails because the player is missing.
- The production scenes the mirror room uses keep their own identities, and an alternate female player fixture shows
  that player identity is configurable without depending on voice attribution.
- A non-ASCII character passes a real runtime window: it installs, its voice inherits the exact identity, an exact
  `char:` lookup finds it, and one scripted mind request completes with its files under the exact ID directory.
