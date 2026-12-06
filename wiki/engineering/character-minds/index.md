# Character Minds

## Overview

A character mind turns what a character perceives into memory and runs one AI agent session that decides what the
character says and does. It owns the character's observations and their retention, delivers them to a conversational
model as tool exchanges, paces the character's turns with a separate typed decision model, and renders authored
instructions through a templating system. It also records optional per-turn transcripts for developers. The
experience it must deliver is on the [Character Minds game page](../../game/character-minds.md).

## Design

### Parts

| Part                    | Role                                                                                    |
|-------------------------|-----------------------------------------------------------------------------------------|
| Mind                    | Per-character node: observation intake, retention, event timeline, waits.               |
| Agentic mind            | A mind that runs one agent session: composes prompts, tools, model client and recorder. |
| Session runner          | Character-agnostic request loop: materialise, request, validate, run tools, retain.     |
| `Observation`           | One accepted fact: canonical text, scheduling, attention and wake behaviour.            |
| Lifetime policy         | Per observation type: suppression, supersession, expiry, event eligibility.             |
| `AgentTool`             | A model-facing tool bound to its character at composition.                              |
| `PromptStack`           | Ordered, named `PromptSection`s compiled into one template.                             |
| `ISceneStatusProjector` | Produces one typed, immutable view of current state for the scene-status prompt.        |
| `ITemplateCompiler`     | Compiles authored Liquid text; `ITemplateTool` adds helpers.                            |
| `ClientProvider`        | Builds the conversational chat client for one character session.                       |
| Decision client         | Typed boolean, choice and score decisions over shared evidence.                         |
| Scene decisions         | Per-character batching of decision questions from several gates into one request.       |
| Transcript recorder     | Optional per-cycle Markdown transcripts and a per-character index.                      |

`Observation`, the lifetime policy, `AgentTool`, `PromptSection`, `ISceneStatusProjector`, `ITemplateTool` and
`ClientProvider` are extension points. The mind sits on the character node, with its perception faculties and
scene-status projectors as direct children.

### Pages

- [Memory and Session](memory-and-session.md): observations and retention, speech semantics, the agent session
  (request shape, scene delivery, retention, failure, invalidation, continuations) and tools.
- [Pacing](pacing.md): automatic parking, the wait gate and its default deadlines, and scene decisions.
- [Prompts and Templating](prompts-and-templating.md): the two prompt stacks, scene-status projectors, the shared
  instructions and the templating system.
- [Models and Decisions](models-and-decisions.md): the conversational provider, its protocols and settings, and the
  decision client.
- [Transcripts](transcripts.md): optional per-cycle session transcripts and the per-character index.

### Interfaces

- **Observation intake.** Perception faculties and tools submit observations to the mind's serial queue; new
  observation types plug in through `Observation` and a lifetime policy.
- **Retention notifications.** Projectors learn when retained entries are added or removed.
- **Speech-lifecycle consumption.** The mind consumes Speech's speaking windows, segment start, resume and settlement
  events, and protected admission ([Speech](../speech.md#interfaces)).
- **Speak intention and attended speaker.** Attention-driven systems can observe the declared recipients before
  speech and ask whether an attended speaker is speaking.
- **Scene decision gates.** Another system registers a gate with a character's scene decisions without changing
  dispatch; gaze does.
- **Decision client.** Any consumer can obtain the configured client explicitly.
- **Templating.** The global template compiler and its sealed character surface serve every authored template.

### Current Gaps

The code does not yet follow this design here:

- **Roster cut by ID only.** When the scene has more characters than the decision evidence's roster holds, the
  roster is cut in canonical-ID order alone instead of attention first ([Pacing](pacing.md#scene-decisions)).
- **A `player` template value.** The core render context still gives templates a `player` value naming the
  player's character. It contradicts
  [The Player Is Just Another Character](../../game/vision.md#the-player-is-just-another-character) and should be
  removed ([Prompts and Templating](prompts-and-templating.md#prompts)). Shipped scenarios no longer use it; they
  name participants by lore ID (see [Stories And Lore](../stories-and-lore.md#scenarios)).

## Key Decisions

- **One session per mind, never restarted.** A mind has exactly one logical session, so its transcript stays one
  continuous record of what the character said and did. A failure is contained to that character: it ends the
  session but never crashes the scene, and no replacement session is started.
- **The timeline is memory; the model transcript is presentation.** Time-based work reads the mind's store, so the
  transcript's shape can change without losing what a character knows.
- **Deliver scene events as tool exchanges, and only there.** Models are trained on tool calls and results, so a
  delivered event reads as information already available to answer, not something to wait for. Keeping observation
  text out of scheduling means nothing arrives twice or out of order.
- **Confirm only on accepted responses.** Failed or invalid provider work never makes a character forget, or falsely
  believe it has seen, scene context.
- **Freshness invalidates but never wakes.** Addressed speech refreshes an active character's reasoning, but a parked
  character stays parked until the gate decides, so characters do not jump in on every line.
- **Code owns timing; a typed decision model judges the situation.** Neither the conversational model nor gaze
  decides when a waiting character acts. Deadlines that only shorten guarantee every character a chance to act.
- **Park automatically after world actions.** Making room for others does not depend on the model remembering to
  wait.
- **Policy-owned retention.** New observation types need no change to the mind.
- **Typed projections and sealed templates.** Prompts render only data a projector chose to expose, and authored
  templates, including those in content packs, cannot reach live component state.
- **A separate decision configuration with explicit dialects.** Decisions never inherit conversational credentials
  or send an unrequested paid call. The three APIs differ in wire format, which hostname inference would confuse.
- **Transcripts at the runner.** Only the request loop sees a whole cycle, so a transport-level recorder could not
  produce one.

## Constraints

- **Threading.** Observation intake is serial and each acceptance is atomic. Tools run through the main-thread
  dispatcher. Scene decisions are gathered and routed on the Godot thread. After node exit no late work may change
  state or emit events.
- **Identity.** Characters, recipients and attention keys use canonical full IDs, compared by value.
- **Model inputs.** The model supplies only tool arguments and canonical IDs, never an observer, content root or path.
- **Integration tests.** Inside an integration-test run, production chat client construction fails closed; tests use
  offline injected providers or the explicit live-test configuration (see
  [Testing: Live LLM Tests](../testing/live-llm-tests.md#gate-and-configuration)).
- **Diagnostics never change behaviour.** No recorder or log may add transcript entries or alter validation,
  retention, scheduling or cancellation. Ordinary logs never contain API keys or raw decision bodies.
- **Configuration surfaces.**
  - `AI` section: host, model, API key, timeout, reasoning effort, reasoning summary detail, chat client kind, and
    visual-context mode (owned by Visual Context).
  - `Decision` section: API kind, host, model, API key, timeout.
  - `DecisionWait` section: response-pending, may-act and no-reason deadlines, and timeout jitter.
  - `Diagnostics:AI`: session transcripts and decision dumps.
  - Agentic mind exports: system instruction, current scene status, client provider, scenario manager, recovery
    budget and backoff, extra tools.
  - Mind exports: enabled, wait evaluation cadence, attention settings.
  - Provider exports: chat client kind, slot pinning.
  - Template compiler exports: partial directory and tools.
  - Command line: `--no-ai` (usage: [Launch Options](../../../README.md#-launch-options)).

Configuration follows
[Runtime Foundations: Configuration](../runtime-foundations/index.md#configuration): user
overrides in `user://AlleyCat.yaml` win over the shipped `res://AlleyCat.yaml`, and a blank override clears a shipped
value.

## External Dependencies

- **OpenAI-compatible chat endpoint**: the conversational model. The shipped configuration uses a cloud model through
  OpenRouter, which needs an API key; local servers such as llama.cpp work too.
- **OpenAI .NET SDK and Microsoft.Extensions.AI**: chat clients and tool-function plumbing.
- **Kev decision service**: the local default decision backend, a llama.cpp server run in Docker (see
  [docker/README.md](../../../docker/README.md)).
- **OpenRouter and OpenAI decision APIs**: optional hosted decision backends.
- **Fluid**: the Liquid template engine.

## Verification

Tests must prove the rules on the subpages hold, especially these, which are easy to break:

- **Memory.** Accepted entries are immutable and ordered; each type has exactly one policy; expiry and supersession
  produce no observation, event, signal or model text; the timeline outlives expiry; a repeated commit identity has
  no effect; unknown types render only their type key.
- **Speech semantics.** Each addressee state gets its fresh-turn rule, attention effect and wording; player
  provenance is never exposed; invalid `speak` recipients speak nothing, and valid ones never limit who hears.
- **Request integrity.** The fixed request order holds, with one status message last; every observation is delivered
  exactly once across retries, recovery and replacement; every accepted exchange persists; own speech appears only
  through `speak` calls.
- **Failure.** Only valid accepted responses confirm anything; invalid responses have no effect and only consecutive
  ones exhaust the budget; transient transport failures retry a bounded number of times; tool errors never end the
  session; every terminal failure ends the session quietly, for good, without affecting the scene.
- **Invalidation and continuations.** An active character's work is cancelled and its batch skipped, but handed-off
  or protected speech is never cut. A parked character stays parked. A resumed attended segment makes work stale
  until that segment settles.
- **Pacing.** Parking happens only after an actual commit, and only once; act-now verdicts and wake-eligible
  observations wake at once; deadlines shorten but never extend; failure arms the no-reason deadline. Nudges trigger
  an evaluation but never wake. The end of a line addressed to a waiting character triggers an evaluation.
- **Scene decisions.** One capture and one request however many gates are due, and none when no gate is due. A new
  gate needs no dispatch change. Stale results never touch a new wait or live gaze. Evidence stays within its bounds,
  keeps the most-attended characters in the roster and uses only the character's own timeline.
- **No text in scheduling.** Wait results and scheduling signals never carry observation text.
- **Prompts and templating.** The system instruction renders once and status once per request, always with the game
  time. Projector wiring errors fail session start. The shared instructions cover every required concept. A real
  character exposes only its full ID to templates.
- **Providers and decisions.** Settings emit exactly the documented fields, or fail locally. Tool-result images reach
  the model on both protocols. Returned reasoning is never fabricated. Slot pinning is a no-op when off. Production
  clients fail closed in integration tests. Decision dialects keep question identity and order, and invalid output,
  cancellation, timeout and HTTP failures surface as typed outcomes without leaking secrets.
- **Transcripts.** One file per cycle, including anomalies; no file work when off; failures are contained.
