# Runtime Foundations: Shared Model Services

This page belongs to [Runtime Foundations](index.md). It covers how each local AI model is loaded once per game
session and shared by every consumer, so adding characters that move, speak or lip-sync does not add another copy to
video or system memory. Consumers keep their own interfaces and per-consumer state; sharing changes resource use, not
behaviour. The shared stop at exit is under [Shutdown](index.md#shutdown).

Current consumers are MotionBricks for [character](../character-movement.md) and
[player movement](../player-movement.md#shared-motion-runtime), and Supertonic speech generation
for [Speech](../speech.md).

## Layers

A model-agnostic base layer holds the registry, a scheduler per backend and work items. It knows nothing of ONNX
Runtime, execution providers, file paths or Godot, and does not assume in-process execution: a backend is an opaque,
disposable resource that work runs against asynchronously. Model-specific layers own loading, key construction,
per-call execution and declared concurrency.

## Registry And Keys

The game root owns one registry and registers it as `ISharedModelRegistry`; consumers also accept an injected
registry for tests. A consumer resolves a model by passing a model definition, the model-specific layer's extension
point, which supplies the key, the loader, the concurrency limit and the scheduling policy.

- A model key covers everything that changes the loaded artefact, such as the absolute model path and execution
  provider. Equal keys share one backend; unequal keys never do.
- The first resolve of a key creates its scheduler from that definition. Later resolves of the same key share it, and
  their limits and policies are ignored, so a key's limit and policy never change during a session.
- Resolving a key already bound to a different backend type fails, and so does resolving after the registry has
  stopped.

## Loading

- Loading is lazy, off the main thread and exactly once per key; concurrent first requests wait on the same load.
- Items submitted before the load finishes are queued and start once it succeeds.
- A failed load is cached: every queued item faults with the load error, and later submissions fault at once,
  without retrying until the next session.
- A load that degrades internally, such as a fall back from GPU to CPU, counts as a success and reports its
  diagnostics once per backend.
- Backends stay loaded until the game root's lifetime ends; releasing a consumer never unloads one.

## Scheduling

Each backend's scheduler has a concurrency limit, one by default; a model layer may declare more only where
concurrent calls are verified safe. Whenever a slot frees, a scheduling policy, an extension point, picks one queued
item. The shipped policy serves the consumer served least recently:

- A consumer never served counts as least recent, so a new consumer is served next.
- Ties between consumers go to submission order, and within a consumer the oldest item goes first.
- So, however much work keeps arriving, every consumer with queued work is served once before any is served twice.
- Cancelled items are removed before the choice, so a cancellation never costs a consumer its turn.
- If a policy throws or returns an invalid choice, the error is logged and the oldest queued item is served.

## Work Items

An item carries the consumer identity, an optional supersession key, a cancellation token and a metadata bag reserved
for future priority or budget policies.

- A new item replaces the same consumer's queued item with the same supersession key.
- Replaced or cancelled items that have not started settle as cancelled without running.
- Running calls are never interrupted. If cancelled or superseded, their result is discarded and the consumer sees
  cancellation, never a stale result.
- A failure faults only its own item; the scheduler keeps serving others.
- Completions are delivered asynchronously, and submission is thread-safe.

## Handles

Each consumer gets a handle that implements its existing interface, so code above that interface is unchanged.

- Per-consumer state stays in the handle, and per-call inputs such as a voice style travel with the item. A backend
  carries nothing from one consumer's call into another's.
- A failure in a consumer's own state, such as missing joints in its motion codec, is that handle's failure and is
  never cached under the model key.
- Disposing a handle cancels its queued items, discards its in-flight results and releases its state without waiting
  for native work.
- Backends and work items never touch Godot APIs; consumers resolve paths on the main thread before building keys.

## Diagnostics

Load and item events are exposed through an observer seam and log-only diagnostics, neither of which affects
scheduling:

- **Events.** Load started, succeeded or failed; item queued, started, completed (succeeded, faulted or discarded) or
  dropped (cancelled, superseded, shut down or load failed); backend disposed.
- **Order.** Events for one key are raised in the order they happen: load started at the first resolve, then the load
  outcome, item events, and backend disposed last. On a failed load, its failure event comes before the drop event of
  each item it fails.
- **Levels.** Load start, success and disposal log as Information. A load failure logs once per key as an Error, so
  it also shows once as a notice (see [Logging](logging-and-notices.md#logging)). Item faults and drops log at Debug
  and other item events at Trace; consumers report their own request failures.
- **Containment.** An observer failure is logged and ignored. When logging is not available, events are silent.
