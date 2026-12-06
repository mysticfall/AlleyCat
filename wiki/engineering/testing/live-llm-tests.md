# Testing: Live LLM Tests

This page belongs to [Testing](index.md). It covers the opt-in gate for tests that call real LLM providers, their
configuration boundary and the experiment harness: scenarios, judging, fixed batches and traces.

Live tests call real, billable providers. The design keeps them opt-in, keeps credentials out of the repository and
of every output, and treats each live test as a bounded experiment whose evidence outlives the run.

## Gate And Configuration

- **Gate.** `[LiveLlm]` on a method or its class marks a live test. The run-wide live option takes no argument and
  only permits: ordinary tests still run, and headless, selection, session and result rules are unchanged. Without
  it, an excluded live test produces no node at all, never a pass. If command-line options cannot be read, the gate
  stays closed.
- **Production boundary.** In an integration session, production AI client construction fails closed, whatever the
  run's options, so scenes that start minds themselves cannot make a billable call. Offline injected providers still
  run real mind sessions. The boundary is owned by
  [Character Minds](../character-minds/index.md#constraints).
- **Configuration.** Live clients read only the `AITest` section of the running game root's merged configuration:
  host (an absolute HTTP(S) URL with its API base path), model, API key and an optional positive timeout in seconds.
  The production `AI` section is never a fallback. The shipped file has no active `AITest` section; each contributor
  supplies one in their user override. Each invalid shape has its own fixed message that names the key and never
  echoes its value. Live clients disable SDK retries and message-content logging.
- **Client pair.** `LiveLLMClientFactory` builds a `LiveLLMClientPair`: separately built target and judge clients
  from the same settings, each injectable for fakes or future substitution. The test owns the pair for its whole
  lifetime and disposes it once; execution and evaluation only borrow it.

## Experiment Harness

- **Three stages.** *Execution* runs a scenario and captures evidence; *evaluation* judges that evidence; *assertion*
  turns the reported results into the test outcome.
- **Scenario.** Caller code that drives one execution through a context living only for that execution. Before it
  starts, the scenario declares its bounds: the most target requests, continuation requests and tool results it may
  make, and a time budget. The executor borrows the target client and an optional continuation generator and never
  disposes them. Generated continuations use a separate history, so the target's and generator's contexts never mix.
  Exceeding a bound or the budget, or a scenario check failing, never escapes as an exception: the execution
  completes as failed, with a sanitised failure classification and its partial trace.
- **Evaluator.** Works on a completed execution's trace: it rebuilds the final target exchange from the recorded
  evidence and asks the judge, never contacting the target. A trial may carry several judge verdicts. A failed
  execution makes an execution-failure trial; otherwise any invalid verdict makes an invalid-evaluation trial;
  otherwise the trial succeeds only if every verdict meets its threshold.
- **Tools.** Requests may carry tool definitions and settings. A tool call in a response is captured as experimental
  output, and the scenario decides whether it is valid. The harness never executes a model-selected function: tool
  results are scripted or come from explicit bounded handlers, and are labelled simulated.
- **Judging.** A judge result counts only when the evaluator declares exactly one numeric metric whose value is finite
  and on the 1 to 5 rubric, with a non-empty reason, no error diagnostics and an interpretation not marked failed.
  The threshold is inclusive. Malformed judge output is an evaluation error that can never pass. Failure output holds
  only the metric name, score, rating, threshold and bounded, sanitised reasoning.
- **Fixed batches.** An experiment declares its trial count and required success rate before it starts. Every
  attempted trial is reported as successful, valid but unsuccessful, invalid evaluation or execution failure. The
  success rate divides by the declared count, so an incomplete batch cannot pass as a subset. Trials run serially to
  the end: no retry until pass and no early stop.
- **Traces.** Every execution produces a versioned, sanitised, immutable trace: requests with tool schemas and
  settings, responses with tool-call IDs and arguments, simulated tool results, ordering, purpose labels, and timing
  and usage when the provider supplies them. Each entry is a deep copy taken when it is recorded, so later changes to
  the caller's objects cannot alter evidence. A failed or interrupted execution keeps its partial trace. The
  experiment persists traces through a trace writer, apart from evaluation results, under the ignored
  `game/temp/live-traces`; only sanitised summaries may be committed.
- **Single-shot helper.** `LiveLLMEvaluation` composes one text-only request with an immediate judgement and disposes
  the pair itself; those restrictions belong to the helper, not the harness.

How to write and run an experiment with these parts is in the
[LLM Experiment-Driven Development skill](../../../.opencode/skills/llm-experiment-driven-development/SKILL.md).
