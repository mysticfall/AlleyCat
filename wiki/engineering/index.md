# Engineering

This section records how we build AlleyCat: the principles, conventions and technical knowledge that every
implementation should follow, whoever writes it.

Use this section to decide how to implement a change, and to review whether an implementation is consistent with the
rest of the project. The [Game](../game/index.md) section says what to build and why.

## Pages

- [Speech](speech.md): voices, speech generation, lip-sync, transcription, voice detection and hearing.
- [Game Shell](game-shell.md): startup flow, loading, the widget overlay, the game menu, pausing and exit.
- [Content Packs](content-packs.md): pack selection, start-scene and language resolution, and the current-content
  context.
- [Character Minds](character-minds/index.md): observation memory, the agent session, pacing and scene decisions,
  prompts, templating, model providers, the decision client and session transcripts.
- [Stories And Lore](stories-and-lore.md): perspective lore layout, selection, the catalogue and `read_lore`,
  scenarios and dialogue examples.
- [Attention And Gaze](attention-and-gaze.md): perception faculties, attention, gaze selection, eyes, visual cues and
  surveys, head orientation and vision image capture.
- [Awareness Of Space](awareness-of-space.md): minimap markers and renderer, the editor preview, visual context
  modes and images, and the coordinate navigation tools.
- [Character Movement](character-movement.md): navigation requests and outcomes, route following, role selection,
  terminal turns, locomotion sources, the animation catalogue, idles and bridges, and stance and gait in the mind.
- [Player Body](player-body.md): character IK and target providers, the target pipeline, player VR integration,
  neck, arm and leg solving, pose states, hip reconciliation, forearm twist and the physical rig.
- [Hand Tracking](hand-tracking.md): the XR manager and runtime contract, hand-pose mode arbitration, the optical
  wrist, finger retargeting, grab presentation handoff and the measurements optical grab recognition uses.
- [Player Movement](player-movement.md): stick input and roles, source-guided walking and steering, stationary
  turns, settling and tracked idle, and the shared motion runtime: SOMA conversion, native retargeted presentation
  and realised-pose feedback.
- [Touch And Grabbing](touch-and-grabbing/index.md): grabbables, grab points and candidates, the hand grab
  lifecycle, controller and optical grab input, the physical interaction API, contact sensing and classification,
  and the physics chain.
- [Characters](characters.md): the humanoid skeleton contract, the character root and its component projection,
  identity, three-layer composition and role installation, and the scene context.
- [Runtime Foundations](runtime-foundations/index.md): the global scene and game root, service resolution,
  configuration, logging and notices, the main-thread dispatcher, components, scene installers, shared model services
  and shutdown.
- [Testing](testing/index.md): unit and integration test layers, persistent Godot sessions and their protocol, outcomes,
  baseline restoration, isolated process tests, the live LLM gate and experiment harness, and visual verification.
- [Developer Tools](developer-tools/index.md): the tool layout contract, the character generator, the animation
  authoring tool, the GDScript API documentation generator, the documentation lint and the spec citation check.

## Tool Manuals

Usage manuals stay with each tool; the design is in [Developer Tools](developer-tools/index.md).

- [Animation Authoring README](../../tools/animation-authoring/README.md)
- [Character Generator README](../../tools/character-generator/README.md)
- [GDScript API Documentation Generator README](../../tools/gdscript-api-doc-generator/README.md)
- [Markdown Lint README](../../tools/markdown-lint/README.md)
- [Spec Citation Check README](../../tools/spec-citation-check/README.md)

## What Belongs Here

- Implementation principles and the qualities we value in code, assets and tests.
- Conventions for architecture, languages, Godot usage, testing and tooling.
- Developer reference that explains how existing systems work.

## Current State

Every feature area has its engineering page above; they are the source of truth for how each area is built.
Cross-cutting conventions are still being assembled, as each part is agreed with the user.
