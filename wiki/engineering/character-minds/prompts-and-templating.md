# Character Minds: Prompts and Templating

This page belongs to [Character Minds](index.md). It covers the authored prompt stacks, the scene-status
projectors, the shared instructions and the templating system that renders them.

## Prompts

An agentic mind has two authored prompt stacks:

- **System instruction**: compiled, validated and rendered once at session start, with no dynamic scene content.
- **Current scene status**: compiled and validated at session start, then rendered for every logical request.

A stack is an ordered list of named sections, written as `<Name>…</Name>` blocks and compiled as one template. A
section that holds authored data rather than template text, such as dialogue examples or the animation catalogue,
is template-opaque: its content is escaped so it renders exactly as written. Lore sections are template text, so
authors can use placeholders in lore (see [Stories And Lore](../stories-and-lore.md#template-processing)).

The system instruction renders against a session-fixed context: `character`, `characters` (the character and those
attention-eligible at session start) and `scenario` (see [Stories And Lore](../stories-and-lore.md#scenarios)). No
value singles out the player's character (see [Current Gaps](index.md#current-gaps)). Observations are never
render-context values. The shipped stack's sections are the shared instructions, Lore,
Characters, Dialogue Examples, Lore Catalogue, the Animation Catalogue and Scenario; their neighbouring areas own
their content (see [Stories And Lore](../stories-and-lore.md#selection) for the lore, dialogue example and scenario
sections).

The mind discovers `ISceneStatusProjector` children in scene order. Each has a stable ID and produces a typed,
immutable projection from current mind state. A projection section binds one projector by ID and declared root type.
A duplicate ID, missing projector, wrong root type or invalid projection fails session start. The shipped projectors
cover attended characters, with relative positions, and the character's own stance and gait. The status always
states the current game time, even when nobody is attended. Its capture is frozen with its request, and a fresh
capture never changes the session-fixed context.

The shared instructions (`game/prompts/mind.md`) must cover, in character-neutral terms:

- how the scene reaches the character: retained own exchanges, automatic scene updates and the final status message,
  and that neither a scene update nor an own action means a contribution was answered;
- addressee wording, and inferring the addressee from context when wording makes no claim;
- the current scene as a fresh, evidence-limited snapshot on one game clock, with event ages fixed at delivery;
- action selection: replying to unresolved replies, treating overheard speech as context, automatic parking,
  batching one contribution, `wait` as chosen quiet time, and a wake as an opportunity rather than a command;
- lore: bodies versus catalogue entries, canonical lore IDs as bare `read_lore` arguments, and retrieval before acting
  when relevant, never mandatory.

The prose is tunable but must never contradict the runtime.

## Templating

Templating compiles authored text once, synchronously, into a reusable template and renders it asynchronously with a
plain key/value context. The compiler is a global `ITemplateCompiler` service configured in Godot, and every
consumer uses it: prompts, scene status and visual cue descriptions.

- **Syntax.** Liquid. Partials load from a configured directory, named by file name without extension, and are
  included with `{% include 'name' %}`. Tools are callable as functions or filters with positional arguments.
- **Built-in tools.** `add` (integer sum), `eq` (case-insensitive equality), `eqOrdinal` (exact equality), `nf`
  (fixed-point number), `repeat`, and `ago` (a relative-time phrase from "just now" up to weeks; future times read
  "just now", invalid input renders empty). Project tools implement `ITemplateTool` and are configured as resources.
- **Semantics.** Only nil and false are falsy. Output is never HTML-encoded. Plain objects expose members
  permissively and dictionaries are adapted.
- **Curated access.** An interface marked sealed exposes only its members marked exposed; every other member renders
  nil. `ICharacter` is sealed and exposes only its canonical full ID, so no template can reach component state or the
  Godot node. Curation is discovered once per process. The same member name curated on two interfaces fails at
  discovery, because interface lookup order is unspecified.
- **Authored sources only.** No template text is generated at runtime.
