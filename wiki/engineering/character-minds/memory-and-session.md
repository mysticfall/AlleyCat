# Character Minds: Memory and Session

This page belongs to [Character Minds](index.md). It covers how a mind accepts and retains observations, how
speech is addressed, and how the agent session builds requests, delivers the scene and handles failure.

## Observations and Memory

Perception faculties and tools hand observations to the mind through one serial, source-neutral queue. Faculties
and attention are owned by [Attention And Gaze](../attention-and-gaze.md#perception). The mind applies each accepted
observation as one atomic unit: attention effects, retention decision, timestamp, log append, timeline append and
notifications. Invalid work changes nothing and does not block later work.

- **Accepted log.** Mostly append-only. Each entry is immutable and carries a never-reused, increasing sequence ID, a
  game-time timestamp stamped once by the mind, the payload, and whether it requires a fresh turn.
- **Retention.** Each concrete observation type has exactly one lifetime policy; a duplicate registration fails
  activation, and an undeclared type never expires. The policy decides matching, suppression of an equivalent value,
  supersession and expiry; the mind has no type switch. A suppressed observation leaves no entry and no effect.
  Removing an entry by expiry or supersession notifies the projectors and nothing else: no new observation, event,
  scheduling signal, attention change or model text.
- **Event timeline.** Every event-eligible accepted entry is also appended to a persistent timeline that expiry never
  touches. The timeline is the character's canonical memory; the model's transcript is derived from it.
- **Commit identity.** Speech can carry a commit identity. A repeated identity is rejected before acceptance for the
  mind's whole lifetime, independently of policy matching. Voice provenance and speech-group identity travel as
  private ingestion data beside the payload, never as public observation data.

The initial policies:

| Observation           | Retention                                        | Event |
|-----------------------|--------------------------------------------------|-------|
| Speech                | Never expires                                    | Yes   |
| Visual description    | Equal value suppressed; changed value supersedes | No    |
| Relative position     | As above, plus a short evidence window           | No    |
| Stance or gait change | Per subject and category, as above               | Yes   |
| Visual presence       | Attention only; never retained                   | No    |

Relative position is current-scene input rather than an event. Stance and gait changes are defined by
[Character Movement](../character-movement.md#mind-integration).

Every observation type owns its model-facing text: a shared framing around a type-specific body. The base body uses
only the type key, so an unknown type never exposes its payload. Timestamps are absolute game time. When an
observation is rendered for delivery, the framing appends how long ago it happened relative to that moment, and omits
the suffix when either time is unknown. Observation text does not depend on prompting or templating.

## Speech Semantics

Each observer derives one addressee state from the speaker's declared recipient set, and the state decides
scheduling, attention and wording:

| State              | Fresh turn | Attention effect                                    | Wording                           |
|--------------------|------------|-----------------------------------------------------|-----------------------------------|
| Self               | No         | None                                                | ``I said:`` or ``I said to `A`:`` |
| Addressed to me    | Yes        | Speaker, raised above the baseline                  | ``Heard `X` say to me:``          |
| Addressed to other | No         | Speaker at baseline, a smaller effect on addressees | ``Heard `X` say to `A` and `B`:`` |
| Undecided          | No         | Speaker at baseline                                 | ``Heard `X` say:``                |

An unrecognised speaker is always undecided, has its own wording and adds no attention. Addressee lists are
backticked canonical IDs joined by commas and a final "and". Attention weights are tunable; the state mapping and
fresh-turn rules are fixed.

**Player speech latency.** The player's reply must not be disadvantaged by the delay of speaking and being
transcribed, which characters do not have: by the time the player's words arrive, hearers may already be deciding
on older context. The current way to meet this is a workaround that may be replaced. Speech from the player,
identified by trusted provenance set only during ingestion, requires a fresh turn for every hearer whatever its
state, so hearers drop stale work and reconsider with the player's words. Player speech carries no recipients, so it
is undecided. The provenance is never rendered or visible to the model.

The `speak` tool takes optional recipients: canonical character IDs as bare strings. They are resolved against the
live scene roster; duplicates collapse in first-declared order, and none means unspecified, never everyone. An unknown
ID, the speaker's own ID or a blank entry returns a correctable error to the model, with nothing spoken or observed.
A valid declaration raises a speak-intention signal before the turn-taking wait, so attention can react early. The
recipients travel with the voice submission into each hearing percept, never as a hearing filter
([Speech](../speech.md#interfaces)), and the speaker's own observation records them.

## Agent Session

### Lifetime

Each agentic mind runs one logical session, from ready until node exit or a contained unrecoverable failure. By design
it is never restarted: a failed character stays silent for the rest of its time in the scene (see
[Key Decisions](index.md#key-decisions)). Session preparation first waits, event-driven, until the character's
components are projected, so that tool composition sees installed components such as navigation. A character that is
never projected starts no session. The `--no-ai` command-line switch suppresses every session in the process, with one
notice; perception and attention keep running. Node exit is terminal: no queued work, callback or session step produces
any effect after it.

### Request Shape

Every logical request is stateless and contains, in order:

1. The static system instruction, rendered once at session start.
2. The bootstrap user input, which always stays first.
3. Every retained exchange in chronological order, the model's own and runtime-authored ones interleaved.
4. In the automatic visual-context mode only, one fabricated visual-context exchange that is never retained (see
   [Visual Context](../awareness-of-space.md#automatic-delivery)).
5. One fresh current-scene message, rendered for this request.

There is no event-history message and no "new" marker. A request materialises its context once; an exact transport
retry reuses it, while recovery and fresh replacement requests rematerialise.

### Scene Delivery

At each materialisation, every timeline observation not yet delivered is consolidated into one runtime-authored
`scene_update` exchange: an assistant tool call and its result, one observation per line in canonical text and
timeline order. With nothing pending, no exchange is added. Delivery is marked irrevocably when the exchange is
appended, so retries, recovery and replacement never deliver an observation twice.

- The segments of one speech group are joined into one line at the group's latest position.
- The character's own speech is excluded: the model sees it only through its retained `speak` call, exactly as
  spoken. The self observation stays in the timeline as memory.
- The delivery tool is never offered to the model, and calling it is rejected as an unknown tool. Runtime-authored
  call IDs use their own namespace, and call IDs stay unique across the whole session.
- Navigation outcomes are timeline observations delivered the same way (see
  [Coordinate Navigation](../awareness-of-space.md#outcomes)).

### Retention

Every accepted exchange stays in the transcript for the whole session, whole: the assistant's tool calls and any
reasoning content, plus the tool results. Text the model wrote alongside its tool calls is stripped and kept only in
the developer transcript. The single exception replaces generated images with a text placeholder when a fresh
replacement request is materialised; the exchange itself stays. The transcript therefore grows without bound;
compaction is future work.

### Responses and Failure

- A response must carry at least one tool call. Several calls run serially as one batch. The whole response is
  validated before any effect.
- Accepting a valid response appends its exchange and confirms the request's snapshot in one step, which settles the
  freshness and continuations that snapshot covered. Failed, cancelled, stale and invalid work confirms nothing.
- An invalid response has no effect. The session issues a fresh request after a growing backoff. Only invalid
  responses count against the recovery budget, and only consecutive ones: a response that passes validation resets
  the count. The budget and the backoff steps are configurable on the agentic mind.
- A transient transport failure (network or I/O error, timeout, or HTTP 408, 429 or 5xx) is retried with a growing
  backoff, a fixed number of times per request. Retries never count against the recovery budget, and a fresh-turn
  invalidation during a retry supersedes it without using a retry.
- A tool that throws returns a failure message to the model as its result, and a cancelled tool returns a fixed
  cancellation result. Neither counts as a failure, and the session carries on.
- The session ends for good when the recovery budget is exhausted, when transport retries run out, or on any other
  failure: a non-transient provider error, or a failure preparing the session or a request. The character then takes
  no further turns for the rest of its time in the scene, while its perception and attention keep running and the
  scene carries on. The failure goes only to the log, never to the model.

### Fresh-Turn Invalidation

An accepted observation that requires a fresh turn raises a payload-free signal. While the session is not parked, the
active phase (model request, backoff or tool) is cancelled at once. Remaining calls in the batch are skipped, each with
the cancellation result so the exchange stays valid, and the next request rematerialises. While parked, the signal
neither wakes the character nor nudges the wait gate: the wait keeps control, and only the next request's context is
refreshed. A parked character who is addressed is woken, if at all, by the wait gate's evaluation when the line ends
(see [Wait Gate](pacing.md#wait-gate)). Speech already handed off to playback is committed and never cut;
[Speech](../speech.md#cancellation-and-commitment) owns the protected admission that arbitrates this race.

### Continuations

When an attended speaker starts or resumes a speech segment, any work built on their provisional utterance is stale
and is invalidated as above. The next request waits until that segment's speech is in the timeline, or the segment
settles as blank, failed or abandoned. A request that includes the segment marks it as presented; an accepted
response confirms it, and any other outcome releases it. The `speak` tool also waits while an attended speaker's
speaking window is open before it submits.

## Tools

The shipped inventory is `speak`, `wait` and `read_lore` (see
[Stories And Lore](../stories-and-lore.md#retrieval)), and `change_stance` and `change_gait` (see
[Character Movement](../character-movement.md#mind-integration)). The minimap and
view-capture tools join in the tool and automatic visual-context modes. `walk_to`, `turn_to` and `stop` join when the
character has navigation. Authors can add further `AgentTool`s on the mind. Any absent tool is rejected as unknown.

Tools bind the character, content scope and services at composition; the model supplies only arguments, never an
identity or a path. Observations a tool produces go through the mind's queue. Tool descriptions must match runtime
behaviour: none may say that waiting is needed to receive context or that a wait returns events, and `speak` and
`wait` say that their calls stay in context as the character's record.
