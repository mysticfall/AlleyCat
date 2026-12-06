# Character Minds: Transcripts

This page belongs to [Character Minds](index.md). It covers the optional per-cycle transcripts developers can
turn on to inspect each character's model traffic. Integration test sessions turn off both transcripts and decision
dumps, whatever the configuration says (see [Testing](../testing/index.md#sessions)).

## Session Transcripts

With `Diagnostics:AI:EnableSessionTranscriptLogging` on (off by default and independent of request and response
logging), every provider request cycle writes one Markdown file to
`user://logs/mind/<run-timestamp>/<character-id>/turn-NNNN.md`. Turn numbers continue across mind re-creation within
one run. When off, a null recorder does no file work at all.

- **Placement.** The agentic mind injects the recorder into the runner, which stays character-agnostic. A
  transport-level wrapper could not see validation, tool results, retention or invalidation, or group retries into
  one cycle.
- **Coverage.** Anomalous cycles (transport retry, invalid-response recovery, stale discard) also get files, visibly
  annotated.
- **Contents.** A metadata header, the instructions, the full role-labelled request with runtime-authored exchanges
  marked, stripped text, the response with reasoning marked, and one block per tool invocation. Rendering works from
  live objects: section blocks become headings, nested headings are demoted, line breaks are kept and non-ASCII text
  appears literally.
- **Invalid responses** are annotated with the specific validation failure, including the failing argument path, plus
  the finish reason when supplied. Diagnostics come only from the parsed response, never raw provider payloads,
  headers or credentials.
- **Images** that visual context generated are written beside the turn page and linked where they appeared.
- **Index.** Each character folder's `index.md` lists every cycle in turn order with a link and the same tool blocks.
  Interleaved timestamped notes record each decision question's first answer and later changes, and exactly one
  cause for each actual wake. Notes link a decision dump when one was written (see
  [Decision Dumps](#decision-dumps)).
- **Containment.** Recording failures only warn. Index updates per character are serialised and written so that a
  failed update keeps the previous index.

## Decision Dumps

With `Diagnostics:AI:EnableDecisionPayloadLogging` on (off by default and independent of session transcripts and
the visual-context mode), every settled evaluation of a scene-decision gate writes one local JSON file. Dumps share
the transcripts' run directory but each producer has its own folder:
`user://logs/mind/<run-timestamp>/<character-id>/decision-payloads/gaze/` and `.../wait/`. When off, no recorder
exists and nothing is composed or written.

- **Purpose.** A developer can tell gaze from wait decisions for each character in one run, and see why a wait
  resumed or kept its deadline, even when the decision call failed.
- **One record per gate.** A combined scene-decision request still yields a separate record for each gate taking
  part. The records carry the same shared evidence, and each carries only its own gate's questions and outcome.
- **Contents.** Character identity, timestamp, trigger, evidence composition and decision latency, the shared
  evidence exactly as sent, the gate's questions with their instructions and option criteria as dispatched, and
  the observed result or the contained failure. Answers and their distributions are recorded when the model
  supplied them, never invented. No credentials are recorded.
- **Wait records** cover both an explicit `wait` and automatic parking (see [Wait Gate](pacing.md#wait-gate)). Each
  records both questions and how the gate resolved: acting now, arming a deadline, keeping the armed one, or
  failing. Where it applies, the record adds the proposed delay, the time left on the deadline in effect, and
  whether that deadline came from an explicit wait or a decision. A failed evaluation is marked as failed, separate
  from the no-reason deadline it falls back to, so it never reads as a successful answer.
- **Index links.** Only a successful write gives the session index a relative link to the dump.
- **Containment.** A failed write only warns and never affects the evaluation or scheduling.
