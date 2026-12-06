# Character Minds: Pacing

This page belongs to [Character Minds](index.md). It covers when a character gets its next turn: automatic
parking, the wait gate and the scene decisions that feed it.

## Automatic Parking

After a batch settles, the session parks through the wait gate when a tool actually committed a world action and the
batch did not already enter the gate through an explicit `wait`. Tools declare their parking role at composition, and
the runner judges actual outcomes, not tool names. Speech counts at playback hand-off, even if later interrupted;
rejected or withdrawn speech does not. Lore, visual-context, stance and gait tools never park. Calls in one batch all
run before the pause. After an automatic park, a runtime-authored, argument-free `wait` exchange is retained so the
model sees the pause.

## Wait Gate

A mind has at most one active wait. An explicit `wait` may supply a finite, positive duration, which arms an
unjittered wall-clock deadline; without one, the deadline stays unarmed until a decision arms it.

While parked, the gate evaluates two choice questions at a regular cadence and on coalesced nudges. A nudge is
accepted player speech, an attended speaker starting, resuming or finishing, or a change in scene membership. A nudge
requests an early evaluation and skips any failure backoff, but never wakes the character itself.

- **Response**: whether the character's latest contribution called for a response, and whether one arrived
  (`expecting_pending`, `expecting_arrived`, `not_expecting`). Words, actions and pointed refusal all count.
- **Initiative**: how strongly the situation calls for action (`must_act`, `may_act`, `no_reason`). The instructions
  remind the model that most moments in a group scene give no particular reason to act.

Speech addressed to the waiting character gets an evaluation when the line ends, whoever the speaker is. Accepting
the line raises the speaker's attention, so by the time their speaking window closes they are an attended speaker,
and that closing nudges the gate. The decision model then sees the addressed line in the evidence and can wake the
character with `expecting_arrived` or `must_act`. A rare, very long line can outlast the speaker's attention; the
regular evaluation then picks it up instead, which is accepted.

`expecting_arrived` or `must_act` wakes the character at once. Otherwise the answers propose a deadline, and these
defaults set how the pacing feels:

| Answers                         | Default deadline |
|---------------------------------|------------------|
| `expecting_pending`             | 5 s              |
| `not_expecting` and `may_act`   | 3 s              |
| `not_expecting` and `no_reason` | 10 s             |

Each proposed deadline is scaled by a random factor within ±20% by default, so waiting characters do not act in
lockstep. All four values are configurable in the `DecisionWait` section. A proposal arms the timer only when none is
armed or it is earlier; an armed deadline is never extended. Expiry wakes the character even while an evaluation is
pending. A failed evaluation proposes the no-reason deadline and backs off its re-polling; it never invalidates
conversational work.

Observation types can opt in to waking a parked character; today only navigation arrival and failure do. Such an
observation ends any parked wait at once with the act-now reason, without a fresh-turn signal, and stays wake-pending
until an accepted request has presented it.

A wait reports only why it ended, the elapsed game time and the current game time. Scheduling signals, wait results
and runtime `wait` exchanges never carry observation text, and waiting never moves the delivery watermark.

## Scene Decisions

Each mind assembles its own list of decision gates; today these are the wait gate and gaze (see
[Attention And Gaze](../attention-and-gaze.md#gaze-selection)). A gate supplies a group of uniquely named questions
only when it is due, and consumes only its own answers. On the Godot thread, the mind gathers due groups; with none, it
captures nothing and sends nothing. Otherwise it captures evidence once and sends one request.

The evidence is the same whichever gates take part. It is selected deterministically, and every bound is a fixed
limit in code, not configuration:

- **Owner**: the character's canonical ID.
- **Premise**: the description of the scenario fixed at session start (see
  [Stories And Lore](../stories-and-lore.md#current-gaps) for how it is resolved today). It is trimmed, and past a
  length limit it is cut at the last word boundary and ends with an ellipsis. With no scenario, it is absent.
- **Roster**: the other characters in the scene, up to a count limit. When there are more, the roster keeps the
  characters the owner pays most attention to, breaking ties by canonical ID (see
  [Current Gaps](index.md#current-gaps)). Each entry carries the character's own lore description of that
  person when one exists, and only the ID otherwise.
- **Recent history**: the last few entries of the character's own event timeline, so including their own speech. The
  entries are rendered in the same observer-relative text as scene delivery, with ages relative to the evaluation.
  The oldest whole lines are then dropped until the text fits a length limit. A single remaining line that is still
  too long is cut at a word boundary and ends with an ellipsis.
- **Own activity**: while the character waits and is not speaking, "hearing" an attended speaker, with whether that
  speaker's latest line was addressed to the character, to someone else or to nobody stated. Without an attended
  speaker it is "waiting". Otherwise it is gaze's description of the character's current action, or idle.
- **Gaze cue**: the gaze cue currently applied and how long it has been held, or none.

Only the character's own timeline is used, so characters' private histories are never mixed.

At most one call per character is in flight. A pending nudge stays with its own gate without making others due.
Results are routed by question name on the Godot thread. Results for an expired wait or registration are ignored
without discarding a live sibling's result. The flight is cancelled when the character stops or every contributing
group is abandoned. Wait deadlines run independently of decision latency, and decision output is never shown to the
conversational model.
