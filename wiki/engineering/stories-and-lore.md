# Stories And Lore

## Overview

Stories and lore supply a character mind with authored context: per-character perspective lore that is injected into
the session-start instructions or looked up on demand, an optional scenario that frames the character's current
interactions, and dialogue examples that hint at the character's voice. Everything is read-only Markdown resolved from
the selected content. Prompt assembly, templating, sessions and tools belong to
[Character Minds](character-minds/index.md); this page owns what those prompts and tools say about lore, scenarios and
dialogue examples. The experience it must deliver is on the [Stories And Lore game page](../game/stories-and-lore.md).

## Design

### Parts

| Part                            | Role                                                                                   |
|---------------------------------|----------------------------------------------------------------------------------------|
| `ILoreQueryService`             | Asynchronous lore reads: contextual, catalogue and canonical-ID queries.               |
| `ILorePromptFormatter`          | Renders a batch of entries as model-facing Markdown.                                   |
| `ILoreCataloguePromptFormatter` | Renders the grouped catalogue of entries the character can look up.                    |
| Lore sections                   | Essential world lore, scene-character lore and the catalogue in the instructions.      |
| `read_lore`                     | Tool that returns entry bodies by canonical ID.                                        |
| Character lore descriptions     | One character's description as another character knows it, for summaries.             |
| `IScenarioManager`              | Contract that resolves the scenario for a session from the core render context.        |
| `ScenarioManager`               | Godot-authorable base for managers set on an agentic mind; the fixed one reads a file. |
| Scenario section                | A plain file section that renders the scenario when there is one.                      |
| Dialogue examples section       | Injects the character's dialogue examples with their guidance.                         |

The interfaces above, the `ScenarioManager` base that a new manager subclasses so authors can set it in Godot, and
the prompt sections (as `PromptSection`s) are extension points. The shipped backend reads Markdown files directly
behind `ILoreQueryService`.

### Content Layout

Lore lives under the selected content's root: `res://lore/` for the built-in content and
`res://content/<content-id>/lore/` for a pack (see [Content Packs](content-packs.md#interfaces)). Under it are two
bases with the same layout:

- **Canonical wiki** (`wiki/`): the author's omniscient account, for consistency and non-LLM consumers.
- **Perspectives** (`perspectives/<observer-type>/<observer-id>/`): what one observer believes, for example
  `perspectives/char/vadim/` for `char:vadim`. The directory splits the observer's canonical ID with no colon.

Each base has the collections `world/` (pages nested at any depth), `characters/` and `locations/` (one page per
subject, named after it). The wiki also has `scenarios/`, which has no perspective counterpart and is never
available to `read_lore`. A perspective root may also hold `dialogue.md`, which sits outside the collections and is not
lore.

The shipped built-in content has a canonical wiki, one observer's perspective (`char:vadim`) with dialogue examples,
and one interrogation scenario.

### Entries and Identity

Identity is path-authoritative. The collection gives an entry's kind, and the path gives its subject and canonical
ID, `[type]:[wiki-relative path]` with `char`→`characters`, `loc`→`locations` and `world`→`world`: for example
`char:vadim`, `loc:interrogation_room` or `world:notes/nested`. Matching is exact and case-sensitive, except that
hyphens and underscores are equivalent within a segment. Two files in one directory that collide under that
equivalence fail the load, so one canonical ID maps to at most one file per base.

Frontmatter differs by base:

- **Perspective pages**: `title` (required), and optionally `description`, `essential`, `priority`, an authoring
  handle `id` (for example `vadim.charter`) and a `type` that must match the collection.
- **Wiki pages**: a bare `id`, which then needs a `type`, both matching the path, plus optional `title`,
  `description`, `aliases`, `tags`, `essential`, `priority` and typed `links`. A wiki page with a `title` and no `id`
  also loads, and `type` is optional for it.

Frontmatter is a simple `key: value` line format, not YAML. Keys are case-insensitive, surrounding double quotes are
dropped, and unknown keys and lines that are not a pair, such as YAML list items, are ignored. The fields the runtime
uses are validated strictly, never coerced: `title` must be non-blank, `essential` a boolean and `priority` an
integer. A blank `description` means none. `essential` is validated on every page but only selects world entries;
on a character or location page it has no effect.

No field can override the path: a `subject_id` field fails the load. Authoring handles, or path-derived fallbacks
where a page has none, must be unique within one observer's scope; they are used for ordering and diagnostics and
never reach the model. Values are bare; composed canonical IDs appear only in prose and labels. Prose conventions,
such as first-person perspective voice, full-ID subject references and descriptions as scope previews, are in the
[lore writing guide](../../.opencode/skills/writer-guide-lore/SKILL.md).

### Reading and Cleaning

The backend triages every page at read time:

- A page with no frontmatter, or whose frontmatter has neither `id` nor `title`, is an authoring note and is skipped
  silently.
- A page whose frontmatter never closes is skipped with a warning.
- Any other page is runtime-eligible. An invalid `title`, `essential`, `priority` or `type` fails the query rather than
  being skipped. At session start that stops the character's session (see
  [Character Minds](character-minds/memory-and-session.md#responses-and-failure)); in `read_lore` it gives the sanitised
  failure result described under [Retrieval](#retrieval).

Bodies are cleaned before entries are built, everywhere except inside fenced code blocks:

- Blocks between `<!-- lore:ignore -->` and `<!-- /lore:ignore -->` marker lines are removed, then all other HTML
  comments. An unclosed block removes the rest of the body, with a warning.
- Inline, reference, collapsed-reference and autolinks reduce to their label; reference definitions are dropped.
- An annotated wiki reference ``[[path|Title]](`target_id`)`` reduces to ``Title(`target_id`)``, so the target stays
  a usable `read_lore` handle. Bare `[label]`, images and unannotated `[[…]]` links are left as written. Any
  angle-bracket token without spaces is unwrapped as an autolink (see [Current Gaps](#current-gaps)).
- A page left with an empty body is excluded with a warning.

### Perspective Rule

Every LLM-facing path, meaning the lore sections, the catalogue and `read_lore`, resolves only against the owning
character's perspective. A perspective entry replaces the canonical one; a missing perspective entry means the
character knows nothing about that subject, and nothing falls back to the wiki. A subject that exists only in the
wiki is therefore never injected, listed in the catalogue or returned by `read_lore`. Perspective entries are
presented as the character's beliefs. The service can read the canonical wiki without an observer, for tests and
future tooling; nothing model-facing uses that.

### Selection

- **Essential world lore**: perspective world entries marked `essential: true`.
- **Scene-character lore**: the entry for every character in the scene, the owner first and the rest in ordinal
  canonical-ID order. An invalid character ID, two characters mapping to one subject, or an owner missing from the
  scene fails the section rather than merging lore, so the character's session does not start.
- **Locations** are never injected automatically.
- **Order** within a request: `priority` (lower first), then authoring handle, then title, then source path, so
  output never depends on file-system order.
- **Catalogue**: every other runtime-eligible entry in the scope. It reuses the two automatic queries and excludes
  exactly the entries they returned, by canonical ID. Groups appear in World, Characters, Locations order, empty groups
  are omitted, and each row is the backticked canonical ID, the title and the description when there is one, for
  example ``- `world:charter` — The Charter — {description}``. Bodies, handles and paths never appear. No description
  is generated for an entry without one.

The shipped stack places essential lore (`Lore`), scene-character lore (`Characters`), dialogue examples, the lore
catalogue and the scenario in that order, among the sections listed in
[Character Minds](character-minds/prompts-and-templating.md#prompts). All render once, at session start.

### Presentation

The default formatter renders each entry as a `# {title}` heading, its backticked canonical ID on its own line, then
the body. Body headings are demoted as a block so the shallowest starts at `##`, and are never promoted. Hard-wrapped
prose lines are joined, runs of blank lines collapse to one and code fences pass through verbatim. Entries are
separated by one blank line, and the section wrapper surrounds the batch.

In all model-visible text, canonical IDs and tool names are enclosed in backticks, so they read as handles rather than
prose. Tool-call arguments and frontmatter values stay bare.

### Retrieval

`read_lore` takes a non-empty list of canonical IDs. The whole list is validated before any read, so a blank or empty
list returns a correctable error with no partial result. Repeated IDs are read once, in first-request order. Each
requested ID returns either ``Entry `id`:`` and its formatted body, or ``Entry `id`: unavailable.`` An ID is
unavailable when it is unknown in this scope, uses an unsupported type such as `scenario:`, is malformed or is an
authoring handle; the result never reveals whether another scope has it. When the request matches an in-scope
handle, the unavailable result names the canonical ID to use instead.

The observer and content scope are bound at composition; the model supplies only IDs. Results are retained like every
exchange, so they inform the next request (see [Character Minds](character-minds/memory-and-session.md#retention)).
Cancellation cancels the whole batch. A source failure, such as invalid frontmatter, is logged in full and returns a
fixed internal-error result with no paths, distinct from unavailable; the session carries on.

### Character Lore Descriptions

The scene status's attended-character lines and the scene-decision roster summarise each character by the owner's own
lore description of them (see [Character Minds](character-minds/pacing.md#scene-decisions)). Descriptions come from the
owner's perspective, are cached per observer and subject for the process because lore is static, and are absent when
there is no entry, no description or a lookup fails. The consumer then shows only the backticked canonical ID.

### Scenarios

A scenario is the objectives and context of one character's current interactions: a single plain-text description.
It is deliberately separate from the scene context, which records what physically exists. Neither contains or
replaces the other.

Each character chooses its own scenario: the `ScenarioManager` set on its agentic mind, and for the fixed manager the
document that manager names. Nothing discovers documents in `scenarios/`; only the referenced document applies, and a
mind with no manager has no scenario. At session start the mind builds the core render context (`character` and
`characters`, as in [Character Minds](character-minds/prompts-and-templating.md#prompts)), asks the manager once for the
scenario, and adds the result, or nothing, as the reserved `scenario` key. An authored key named `scenario` fails as a
duplicate. The scenario stays fixed for the session. The same session binding (owning character, scene snapshot captured
at session start and scenario) serves the instruction render and every tool call, and the model can never supply or
override it. A failing manager stops the session from starting, under the containment in
[Character Minds](character-minds/memory-and-session.md#responses-and-failure); no manager behaves like a manager that
returns none. Scene decisions use the scenario fixed at session start as their premise (see
[Character Minds](character-minds/pacing.md#scene-decisions) and [Current Gaps](#current-gaps)).

The fixed manager reads one authored document named by its `DescriptionPath`, a full resource path that is not
resolved against the selected content's root. It drops a leading frontmatter block, then renders the body once as a
template against the core context, so `{{character.FullId}}` names the character it belongs to and `scenario` is not
available. Every other participant is named directly by lore ID, as the scenario names any character (for example
`` `char:ally` ``); no template value singles out the player. The code still offers one, which is a
[Character Minds gap](character-minds/index.md#current-gaps). By authoring convention, participant IDs in scenario
text are wrapped in backticks, as speaker labels are in dialogue examples. A missing, unreadable or blank
document, or a template error, fails with the document's path. The result is plain text and is never treated as a
template again.

The scenario section is an ordinary file section: its template prints the description inside a guard, so with no
scenario it renders an empty wrapper. There is no dedicated section type.

### Dialogue Examples

The section reads `dialogue.md` from the owner's perspective root directly, not through the lore service, so
examples never appear in lore queries, the catalogue or `read_lore`. It renders the guidance file named by its
`GuidancePath`, a blank line, then the examples. The path is empty by default and the shared prompt stack sets it to
`res://prompts/dialogue.md` explicitly, so Godot always serialises it. Empty `GuidancePath` leaves the examples alone.

Example content is template-opaque data. Its only substitution is every exact `{{ character.FullId }}`, replaced
with the owner's canonical ID; anything else, including malformed template syntax, reaches the instructions as
written. The file is opaque text: the authoring convention is exchanges separated by `---`, speaker labels as
backticked canonical IDs, with the owner as `{{ character.FullId }}`, partners as fictional IDs such as
`char:visitor`, and optional action descriptions. Nothing parses or validates it.

A missing `dialogue.md` is normal and yields an empty section, guidance included. An existing file that cannot be read
fails session start. An invalid owner ID fails only when the section is used, so stacks without it need no lore
identity.

The guidance is character-neutral, static and template-opaque. It must cover: examples show vocabulary, rhythm,
mannerisms, personality and typical words or actions; they are hints, not rules or scripts, and actual circumstances
decide the response; the exchanges never happened and are not lore, knowledge or memory, so they are never recited,
quoted or taken as fact; and described actions grant no capability, since actions go only through available tools.
The prose is tunable. The shared mind instructions carry no dialogue-examples passage.

### Template Processing

Within the system instruction, dialogue examples are template-opaque and the scenario text is inserted as a value.
The essential lore, scene-character lore and catalogue sections are deliberately not opaque: their content is
compiled with the rest of the stack, so authors can use template placeholders in a lore body, title or description,
and malformed syntax fails session start. `read_lore` results are never templated, so a body that uses placeholders
reads differently in the two places.

### Interfaces

- **Lore queries.** `ILoreQueryService` offers contextual (essential world and subject), catalogue and canonical-ID
  queries for one content context and observer. They are asynchronous, deterministic and cancellable, and
  LLM-facing callers always pass the observer.
- **Character lore descriptions.** Scene status and scene decisions ask for one character's description as another
  character knows it; the answer is cached and may be absent, never fabricated.
- **Scenario.** The `scenario` render key holds the session's scenario or nothing. `IScenarioManager` takes the core
  render context and returns a scenario or nothing. The session calls it through the `ScenarioManager` set on the
  agentic mind. Scene decisions use the scenario fixed at session start as their premise (see
  [Current Gaps](#current-gaps)).
- **Session binding.** The owning character, session-start scene snapshot and scenario, passed to the instruction
  render and every tool invocation.

### Current Gaps

- Only `<url>` autolinks are meant to be unwrapped. Today any angle-bracket token without spaces is unwrapped, so
  inline HTML is mangled: `<em>word</em>` becomes `emword/em`.
- Scene decisions are meant to use the scenario fixed at session start. Today they ask the scenario manager again,
  with a fresh core render context, whenever a gate registers while none is active, and use that result as the
  premise. Evaluation waits until it arrives, and a failed lookup is treated as no scenario. With the fixed manager
  the text is the same.

## Key Decisions

- **Perspective lore only.** Characters receive what they believe, not canonical facts with belief overlays, so
  different characters can disagree and nobody leaks author knowledge. Falling back to the wiki for a missing entry
  would be tempting and wrong.
- **Identity from the path.** Kind, subject and canonical ID are decided once by where a page lives, so no metadata can
  contradict them and the same ID works in bodies, the catalogue, event history and `read_lore`.
- **Inject a baseline, list the rest.** Essential world and scene-character lore are always present; everything else
  costs only one catalogue row until the character asks for it. The catalogue reuses the automatic queries, so
  nothing appears twice or goes missing.
- **Unavailable is an answer, not an error.** Unknown IDs yield an explicit result, so the model sees that the
  character does not know rather than inventing.
- **Clean at read time.** Authors keep notes beside runtime lore, and the formatter's output contract stays independent
  of authoring syntax.
- **Dialogue examples are data, not lore.** Kept outside the collections and template-opaque, they shape voice without
  becoming knowledge, and authored text can never break session start.
- **The scenario is text, resolved once.** Session-fixed plain text keeps the system instruction static. Templating
  happens once in the manager, so participants are named by identity rather than hard-coded names.
- **Lore stays template text.** Authors can use placeholders in lore, so the lore sections are compiled with the
  rest of the instructions. Dialogue examples stay opaque because they are sample data, not instructions.
- **No special section types for absence.** The scenario and dialogue sections handle absence by rendering empty
  content rather than adding skip machinery to the prompt writer.

## Constraints

- **Read-only.** No gameplay path writes lore, scenarios or examples.
- **Model inputs.** The model supplies only canonical IDs to `read_lore`. Observer, content root and scenario come
  from trusted composition.
- **No leaks.** Canonical wiki content, other observers' lore, authoring notes, handles and source paths never reach
  model-visible text. Diagnostics may name sources; model-facing failures may not.
- **Identity validated when used.** Lore and dialogue sections validate the owner's canonical ID themselves; lore
  query state is not part of the general prompt build context, and lore-free stacks need no lore identity.
- **Content isolation.** Lore and dialogue-example reads stay under the selected content's root; a pack does not
  inherit built-in lore. A scenario document is whatever path the character's manager names.
- **Configuration surfaces.**
  - Lore frontmatter fields, per base, as above.
  - Agentic mind export: scenario manager.
  - Fixed scenario manager export: description path.
  - Dialogue examples section export: guidance path.
  - Prompt stack: which lore, dialogue and scenario sections appear, and in what order.

## External Dependencies

- **Markdig**: finds the leading frontmatter block in scenario documents.

## Verification

- **Layout and identity.** Built-in and pack roots resolve; nested world pages get multi-segment IDs; hyphen and
  underscore are equivalent and colliding files fail; `subject_id` and a mismatched `type` fail; a page with a title
  but no handle loads; handles are unique per scope and reusable across scopes.
- **Triage and cleaning.** Every triage outcome and every cleaning form, including the untouched forms, fenced-code
  pass-through and empty-body exclusion. An annotated wiki reference reaches both the injected instructions and a
  replayed `read_lore` result as ``Title(`target_id`)``.
- **Perspective rule.** The same ID is found for one observer and unavailable for another; no LLM-facing result
  contains canonical wiki content; the service still reads the wiki without an observer.
- **Selection and order.** Essential lore is world-only; scene characters are owner first, then by ID; invalid or
  duplicate IDs fail; order follows priority, handle, title and path; the catalogue lists every remaining entry once,
  grouped and ordered, with optional descriptions and no handles.
- **Formatting.** Heading, ID line, heading demotion, reflow and blank-line rules, and backticked IDs in bodies,
  catalogue rows and envelopes.
- **Retrieval.** Single and batch requests, whole-list validation, de-duplication order, mixed found and unavailable
  results, the handle hint, `scenario:` and malformed IDs, retrieval of automatically injected entries, cancellation
  without partial success, and a sanitised source failure. A deterministic provider shows a character requesting
  IDs and receiving the bodies on its next request.
- **Scenarios.** The manager is queried once at session start with a core context lacking `scenario`; the result, or
  nothing, becomes the `scenario` key and stays fixed, and scene decisions use that same scenario; a colliding key
  fails; manager failure stops the session start without retry, and no manager matches a manager returning none; the
  fixed manager strips frontmatter, substitutes participant IDs, passes token-free bodies unchanged and fails naming the
  path; the section renders empty with no scenario.
- **Dialogue examples.** Path resolution for both roots; output equals the file except the sanctioned token; malformed
  template syntax renders literally without breaking session start; a missing file gives an empty section; invalid
  identity fails only when used; the guidance covers every required concept; examples never reach lore queries, the
  catalogue or `read_lore`.
