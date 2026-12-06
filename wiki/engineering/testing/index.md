# Testing

## Overview

Testing proves the game's behaviour at three levels: plain unit tests, integration tests that need a running Godot
engine, and on-demand visual checks for what only a person or an image can confirm. The integration framework is the
largest part: it must run Godot-backed tests locally, windowed or headless, select them narrowly, keep each result
attributable to its test, separate test failures from framework faults, and keep full runs fast by reusing Godot
processes. Tests that call real LLM providers stay opt-in, so a default run needs no credentials and costs nothing.
This is an engineering-only area: nothing in it is player-visible, so it has no game page.

How to run, filter, author and triage tests is in the
[Godot Integration Testing skill](../../../.opencode/skills/godot-integration-testing/SKILL.md); this page holds the
design that procedure relies on.

## Design

### Parts

| Part                    | Role                                                                                     |
|-------------------------|------------------------------------------------------------------------------------------|
| Unit tests              | xUnit tests against the game assembly that need no running engine (`tests/`).            |
| Integration host        | A Microsoft Testing Platform framework that discovers, selects and dispatches tests.    |
| Session runtime         | An autoload in the game that runs dispatched tests inside a persistent Godot process.   |
| Lifecycle executor      | Runs one test's construction, setup, body and teardown inside the session.              |
| Framework tests         | Unit tests for the host, driven by a fake Godot process (`test-framework/test/`).       |
| Live LLM support        | Opt-in clients, scenario execution, judging, batching and traces for real-provider tests. |
| Visual verification     | Photobooth scenes and directly run capture scripts, outside every test run.              |

The integration tests themselves (`integration-tests/`) are an ordinary assembly that the host discovers and the
session runtime loads. The host and the runtime meet only through the
[session protocol](sessions-and-isolation.md#session-protocol).

### Pages

- [Sessions And Isolation](sessions-and-isolation.md): the session protocol, baseline restoration, session restarts,
  isolated process tests and fixture inference systems.
- [Live LLM Tests](live-llm-tests.md): the opt-in gate, the production boundary, `AITest` configuration, scenarios,
  judging, fixed batches and traces.

### Platform Integration

The integration-test project builds as a Microsoft Testing Platform executable. Its build includes a
hook that adds the framework's run options and registers the host as the platform's test framework. The platform then
makes two kinds of request, and the host completes each once all its nodes are published:

- **Discovery** publishes one discovered node per eligible test, without starting Godot.
- **Execution** runs the probe, then walks the eligible tests in order. For each it publishes an in-progress node,
  dispatches the test to a session, and publishes one terminal node (passed, failed, skipped or error) from the
  session result. A fact skipped in its xUnit attribute gets a skipped node and is never dispatched.

One identity links the layers: the platform node's identity, the platform's identity filters and the protocol's
request ID are the same value. It is a hash of the test's assembly, declaring type, method name, generic arity and
parameter types, so it is stable across runs and unique across overloads. Every test is reported individually, so a
failure stays attributable to the test that produced it.

### Discovery And Selection

The host discovers public parameterless xUnit facts and parameterised theories that carry at least one xUnit data
attribute. A theory is one test node (see [Lifecycle](#lifecycle) for its rows).

A test is eligible when it matches the run's selection **and** the live-LLM gate admits it:

- **Selection.** Microsoft Testing Platform identity filters, an exact class list or an exact method list. Selectors
  are exact fully qualified names, comma-separated for a union; a method list wins over a class list. Malformed
  method entries and all-empty class lists are rejected before the run.
- **Live-LLM gate.** A test marked `[LiveLlm]` is eligible only when the run permits live tests (see
  [Live LLM Tests](live-llm-tests.md)).

One filter serves both discovery and execution, so no selector can admit a test the gate excludes. Trait and category
filters are not supported.

### Sessions

Starting Godot per test is slow, so the host runs tests inside persistent session processes and dispatches tests into
them:

- **Partition by rendering mode.** A process's rendering mode is fixed at launch, so the host keeps at most one
  windowed and one headless session, each started lazily when the first test needing it arrives.
- **Routing.** Each test goes to the session matching its effective headless mode (see
  [Headless Mode](#headless-mode)).
- **Serial.** One test runs in a session at a time, and tests run in selection order.
- **No retries.** The active test is never retried automatically.
- **Cancellation.** Host cancellation stops scheduling and kills every session.

Before the first session starts, a one-off probe launches Godot headless, loads the test assembly and waits for a
success marker, proving the build and import cache are usable. If the probe fails, every dispatchable test reports an
error, because none could start safely. Every framework launch disables XR, and none ever imports or uses recovery
mode: an imported `game/.godot` cache is a precondition supplied by worktree setup or one manual import, as the
[integration testing skill](../../../.opencode/skills/godot-integration-testing/SKILL.md#import-cache-precondition)
describes.

When the session runtime starts, it loads the test assembly once, disables session transcripts and decision dumps
process-wide (see [Character Minds: Transcripts](../character-minds/transcripts.md)), captures the startup baseline and
announces readiness.

### Outcomes

| Outcome   | Meaning                                                                                       |
|-----------|-----------------------------------------------------------------------------------------------|
| `passed`  | The test and the baseline restoration after it succeeded.                                     |
| `failed`  | A test-owned failure: assertion, setup or teardown.                                           |
| `skipped` | The test found a declared host precondition unmet and stopped itself, with a reason.          |
| `error`   | A framework, runtime, preflight, timeout, process or protocol fault.                          |

A test skips itself by throwing `IntegrationTestSkippedException`, whose message is the reason. Only facts may skip
themselves: a theory row that throws it is a failed row, and a skip followed by a teardown failure is `failed`.

### Lifecycle

Inside the session each test follows the xUnit lifecycle:

1. Construct the test class through its parameterless constructor; there is no constructor injection, and a static
   test method needs no instance.
2. Run asynchronous setup when the class implements xUnit's async lifetime.
3. Run the test body.
4. Always attempt teardown: the async lifetime's disposal, then asynchronous or synchronous disposal.

A setup failure fails the test without running the body. When both the body and teardown fail, the body's failure is
primary and the teardown failure is appended. Class and collection fixtures are not supported.

A theory runs every row of its data attributes, each with a fresh instance and the full lifecycle. A data attribute
marked skipped contributes no rows. One row failing never stops the others. Body failures and teardown failures are
gathered separately, each naming how many rows failed and every failing row with its arguments, and the theory fails
when either list is non-empty. Generic theories and rows that do not fit the parameters fail. A theory whose rows are
all skipped runs nothing and reports `skipped` (not yet; see [Current Gaps](#current-gaps)).

### Headless Mode

Tests run windowed by default, because it mirrors the real renderer more closely. `[Headless]` opts a test into
headless mode and `[Headless(false)]` states windowed mode explicitly. The method's attribute wins over the class's.
The run-wide headless option forces every test headless and so collapses the run into the single headless session.

### Visual Verification

Visual verification checks what logic assertions cannot: how something looks, or how it moves over time. It is an
on-demand debug device for feature work and human review, never part of a test run.

- **Outside the suite.** Photobooth scenes and capture scripts run directly. No screenshot, capture or photobooth
  check is written as a test or placed where a run would discover it. Integration tests may still back a visual
  claim with non-visual assertions.
- **Evidence matches the claim.** A static claim needs evidence exposing the pose, placement, framing or appearance.
  A temporal claim needs time-resolved evidence over the whole transition and its settling; screenshots, endpoints,
  state flags and other mechanism checks cannot stand in for it.
- **Least intrusive method.** An existing scene or harness is preferred when it represents the claim; screenshots,
  scripts and photobooths are used only when they add proof.
- **Screenshots need a renderer,** valid framing and independent inspection of the images; successful capture alone
  proves nothing.
- **Layout.** Reusable photobooth bases live under `game/assets/testing/photobooth/`; feature photobooths inherit one
  under `game/tests/<feature>/`; artefacts go to the disposable `game/temp/`.

How captures are run, inspected and reported for review is in the
[Godot Visual Verification skill](../../../.opencode/skills/godot-visual-verification/SKILL.md). Direct run commands for
specific test scenes are in [Scene and Motion Test Commands][scene-commands].

[scene-commands]: ../../../.opencode/skills/godot-integration-testing/references/scene-and-motion-commands.md

### Interfaces

- **`[Headless]`, `[LiveLlm]`, `[IsolatedProcess]`.** Method or class markers, inherited, read by the host for
  routing, gating and process isolation as above.
- **`IntegrationTestSkippedException`.** A fact's way to report an unmet host precondition as `skipped`.
- **`RuntimeContext.IsIntegrationTest()`.** True in probe and session processes, under the explicit runtime-context
  environment variable, and when Godot is launched with a test scene or script. Other areas use it to stay hermetic:
  the XR manager picks its mock runtime ([Hand Tracking](../hand-tracking.md)), content resolution uses built-in content
  ([Content Packs](../content-packs.md)), production AI clients fail closed, and the game root skips its startup flow.
- **`NativeFreeMotion`.** Scope that gives motion consumers a model-free session in fixtures.
- **`LiveLLMClientFactory` and `LiveLLMClientPair`.** The only authorised reader of live credentials, and the
  caller-owned target and judge clients.

### Current Gaps

- **All-skipped theories pass.** A theory whose data attributes are all marked skipped runs no rows and reports
  `passed` instead of `skipped` (see [Lifecycle](#lifecycle)).
- **Own-game-root tests are listed in the runner.** The tests that build their own game root are a fixed list of class
  names inside the session runtime, not a marker on the test class (see
  [Baseline Restoration](sessions-and-isolation.md#baseline-restoration)).

## Key Decisions

- **Persistent sessions, not a process per test.** Startup dominates per-test cost; reusing processes, with baseline
  restoration and restarts bounding the blast radius, makes full runs fast enough for every handoff.
- **The runtime judges reusability.** Only the process can tell whether teardown and restoration succeeded; the host
  acts on its verdict rather than guessing.
- **Free game roots by type, and observe it.** Godot renames colliding nodes, and frees are deferred; matching by name
  or waiting a fixed number of frames lets a stale root survive into the next test.
- **Failed versus error.** Keeping test-owned failures apart from framework faults tells a contributor at once whether
  to fix the behaviour or the environment.
- **Exclude, don't skip, ungated live tests.** A skipped node still looks like coverage; no node at all means a green
  run can never imply live coverage.
- **A structural production boundary.** Gating only the live tests would still let ordinary scenes start a production
  client; failing construction closed in every integration session makes billable calls through scene composition
  impossible by default. Suppressing all providers would also remove offline coverage, so the boundary is scoped.
- **Experiments, not single assertions.** Live behaviour varies; fixed batches and kept traces give an honest result
  where retry-until-pass would hide failures.
- **Visual checks outside the suite.** Image checks need a renderer, framing and human judgement, and break easily;
  as on-demand tools they help feature work without making the suite flaky.

## Constraints

- **Precondition.** The framework never imports or runs recovery mode; it requires an existing import cache.
- **Timing.** The per-request timeout bounds a whole dispatched test, and no cancellation token reaches the test
  body. A live test must fit its whole declared batch, including every target, continuation and judge request, inside
  that timeout; `AITest`'s own timeout covers a single request.
- **Secrets.** Credentials, configuration and client objects and raw provider exceptions never reach traces,
  diagnostics or assertion output, and credentials are never committed.
- **Dependencies.** Evaluation libraries are referenced only by the integration-test project, never by the game.
- **Configuration surfaces.**
  - Run options: exact class and method selectors, headless override and live permission (see the
    [integration testing skill](../../../.opencode/skills/godot-integration-testing/SKILL.md#targeted-runs)).
  - Environment: `GODOT_PATH` for the Godot binary (default `godot-mono`); positive-millisecond timeouts
    `ALLEYCAT_GODOT_PREFLIGHT_TIMEOUT_MS` (probe and session start), `ALLEYCAT_GODOT_RUN_FACT_TIMEOUT_MS` (one test)
    and `ALLEYCAT_GODOT_CLEANUP_TIMEOUT_MS` (shutdown acknowledgement); an unset or invalid value keeps the default.
  - The `AITest` section of `user://AlleyCat.yaml`.

## External Dependencies

- **Microsoft Testing Platform**: the host extension point, command-line options, test nodes and identity filters.
- **xUnit**: test attributes, data attributes and lifecycle interfaces, reused inside the session.
- **Godot (`godot-mono`)**: the session and probe processes.
- **Microsoft.Extensions.AI and its OpenAI client**: live target and judge clients.
- **Microsoft.Extensions.AI.Evaluation.Quality**: judge evaluators for live tests.
- **Xvfb** (optional): a virtual display for windowed runs, as the integration testing skill describes.

## Verification

- Discovery accepts facts and data-driven theories, gives each a stable, unique identity, and reports one in-progress
  and one terminal node per test; every theory row runs with a fresh instance despite earlier failures, and every
  failing row is named.
- Exact class and method selection, list unions, method-over-class precedence and identity filters select exactly the
  requested tests; malformed selectors are rejected.
- Without live permission, live tests produce no node under any selection; with it, they run alongside ordinary tests
  with unchanged semantics; the option rejects arguments and fails closed.
- Same-mode tests share one process; a mixed run uses at most one session per mode; the headless override collapses
  everything into one headless session.
- Each outcome maps as described; an assertion failure with clean teardown keeps the session, while teardown, baseline,
  protocol, timeout and crash faults replace it without retrying the test; a non-reusable pass or skip becomes `error`.
- The baseline is restored and validated after every test, including freeing every game root by type and re-creating
  the global autoload; a failed test with clean teardown does not affect the next.
- The protocol rejects blank or missing required fields, tells a false reusability verdict from a missing one, faults
  on a result for an unexpected request, and forces termination on a missing or mismatched shutdown acknowledgement;
  the probe runs once, and no launch imports.
- Isolated tests are selected by every selection mode and each runs in its own fresh process with no other session
  alive; a host-wide test reports `skipped` with the process it found and runs fully on a clean host.
- In every integration session, production AI client construction fails closed before reading production settings or
  building a transport, proven by its diagnostic; offline providers still complete mind sessions. Live configuration
  reads only `AITest` and rejects each invalid shape with its own secret-free message.
- With fake clients: evaluation never re-runs the target; tool calls are captured and never executed; the pair is
  disposed once, by its owner; judging fails closed; batches categorise every trial, cannot pass incomplete, and
  neither retry nor stop early; traces are sanitised and survive partial failure.
- A full default run, including isolated tests, completes without exhausting host or video memory on the supported
  NVIDIA host.
- No screenshot, capture or photobooth check exists in any test project.
