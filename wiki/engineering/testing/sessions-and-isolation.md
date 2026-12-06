# Testing: Sessions And Isolation

This page belongs to [Testing](index.md). It covers how the host and a session runtime talk, how the runtime returns
a session to its startup state after each test, when a session is replaced, and which tests need a process of their
own. Session partitioning and routing are under [Sessions](index.md#sessions).

## Session Protocol

Host and runtime exchange newline-delimited JSON over the session's redirected standard input and output. Runtime lines
carry a fixed prefix; any other output is kept as diagnostics. Every message carries a protocol version and a kind:

| Kind                | Direction       | Carries                                                                     |
|---------------------|-----------------|-----------------------------------------------------------------------------|
| `ready`             | Runtime to host | Session start; on startup failure, an error outcome and message.            |
| `run`               | Host to runtime | The test identity as request ID, its type and method.                       |
| `result`            | Runtime to host | Request ID, outcome, message, stack, and whether the session is reusable.   |
| `shutdown`          | Host to runtime | A request ID.                                                               |
| `shutdown-complete` | Runtime to host | The same request ID as the `shutdown`.                                      |

- **One request outstanding.** The host sends a `run` only after the previous result, and the runtime reads its next
  command only after finishing the current one, baseline restoration included.
- **Correlation.** The host accepts a result only for the request it is waiting on. A result for any other ID
  (unknown, repeated, or arriving after its timeout) is a protocol fault. The runtime keeps no record of IDs and runs
  every valid command it receives, so unique IDs are the host's responsibility.
- **One version, no negotiation.** A runtime line with another version is a protocol fault. The runtime treats a host
  command with another version as malformed and skips it, so the host sees only its timeout; this is by design.
- **Strict shapes.** Required strings must be present and non-blank; required Booleans must be real Booleans. A
  reusability verdict of false is a valid answer, distinct from a missing one.
- **Asymmetric tolerance.** The runtime skips a malformed host line with a warning and keeps serving; the host's
  per-request timeout bounds the stall. Malformed runtime output is a protocol fault.
- **Faults end the session.** A protocol fault or timeout makes the waiting test an `error` and kills the process.
  If the process exits while a test is outstanding, that test is an `error` carrying the captured output; a result
  emitted just before exit is still accepted.
- **Unresolvable tests.** A `run` naming a type or method the test assembly lacks gets an `error` result, and the
  session stays reusable.
- **Runtime self-termination.** After reporting a non-reusable result, or failing inside a command, the runtime
  quits on its own.
- **Graceful shutdown** succeeds only when the acknowledgement carries the same non-blank request ID. A missing,
  malformed or mismatched acknowledgement is a fault, and the host kills the process within the cleanup timeout.
- **Orphan safety.** If its input closes without a shutdown, the runtime assumes the host has gone and quits.

## Baseline Restoration

The baseline is a snapshot, not a declaration. Once the session process has settled and its main scene is attached,
the runtime records:

- the engine time scale and the configured main scene;
- the global autoload instance;
- every other child of the tree root at that moment, such as the other autoloads and the runtime itself, as protected
  instances.

After every test, including failures, the runtime restores that arrangement and checks it:

- Unpause the scene tree and restore the recorded time scale.
- Free the current scene and every root child outside the protected set, and let deferred frees settle. Protected
  children are kept as the same instances, not reset.
- Free every game root attached to the tree root, matched by type rather than name, and wait for the frees to be
  observed within a bounded frame budget. A surviving root would keep the single-instance claim and fail the next
  fixture. Freeing a game root stops its shared models, as
  [Runtime Foundations: Shutdown](../runtime-foundations/index.md#shutdown) describes.
- Instantiate a fresh global autoload and a fresh main scene from the project settings. Keeping the old global would
  leak its services, logging, XR state and game root.
- Validate: runtime still in the tree, tree unpaused, the fresh global and main scene in place, and no root child
  outside the restored set.

Between commands, and again before quitting, the runtime runs a full garbage collection and waits for finalisers, so
engine object wrappers are released against a live engine rather than during a later test or engine teardown.

Some test classes need no global game root at all, because they build their own. Such a class declares this with a
marker (not yet; see [Current Gaps](index.md#current-gaps)). For these the runtime frees the autoload's game roots
before the test, by the same type-matched, observed rule; the baseline re-creates them
afterwards. [Runtime Foundations: Global Scene](../runtime-foundations/index.md#global-scene) owns the test-only rule
that lets a test scene's own game root take over.

The baseline cannot reset everything. Tests own the cleanup of CLR static state and static event subscriptions,
native singletons, the resource cache and mutated shared resources, detached background tasks, and input map, audio,
rendering, project-setting and OS changes. Process and CLR isolation between tests in one session is not guaranteed.

## Restarting Sessions

The runtime decides reusability after each test: a session stays reusable only when teardown succeeded and the
baseline was restored and validated. Teardown failure can leave static or native state the baseline cannot see, so
only a new process clears it.

- An assertion failure with clean teardown reports `failed` and keeps the session.
- A teardown or baseline failure, protocol fault, per-test timeout or crash reports the test as `failed` or `error`,
  discards the session, and starts a replacement lazily for the remaining tests.
- A `passed` result whose session is not reusable becomes `error`, carrying the baseline diagnostics; a `skipped` one
  becomes `error` but keeps its skip reason as the message.

## Isolated Process Tests

Some tests cannot share a process: they set process-wide native state that can be set only once, load a real shared
model, or observe every process on the host. These carry `[IsolatedProcess]` on the method or its class.

- Selection treats them like any other test, so default, class, method and identity-filtered runs all include them,
  and the live-LLM gate still applies.
- Before one runs, the host shuts down every session; the test runs in a newly started session, which the host shuts
  down afterwards. Several isolated tests each get their own process; later ordinary tests start a replacement.
- Isolation covers only processes the framework launches. A test that observes host-wide activity first checks for
  Godot processes it did not launch; if it finds one, it reports `skipped` with a reason naming each process, and on a
  clean host it runs fully.

## Fixture Inference Systems

A fixture loads a live inference system, such as the motion, speech or lip-sync models, only when the behaviour under
test needs it, since a reused session would carry its memory into later tests. A test that needs a real shared model
is an isolated process test. A fixture that does not need one removes or disables it itself; the framework applies no
load policy.

A fixture may instead keep the production consumer nodes and give them a test-scoped stand-in session that loads no
model. `NativeFreeMotion` does this for motion: while its class or method scope is active, every motion consumer
entering the tree gets a model-free session before it initialises. Tests that verify generated motion must not use
it.
