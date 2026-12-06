# Runtime Foundations

## Overview

Runtime foundations are the session-wide infrastructure every other area builds on: the global game root and its
scene, service resolution, configuration, logging and player notifications, the main-thread dispatcher, the
component system, scene installers and shared model services. They must be available from the first frame, outlive
scene changes, and stop cleanly at exit without freezing the game. This is an engineering-only area: nothing in it is
player-visible on its own, so it has no game page.

## Design

### Parts

| Part                      | Role                                                                                   |
|---------------------------|----------------------------------------------------------------------------------------|
| Global scene              | The autoload present for the whole session; hosts the game root, XR runtime and UI.    |
| Game root (`Game`)        | Owns the service provider, the dispatcher, the shared model registry and the stop.     |
| `IServiceRegistrar`       | Lets scene nodes and resources register their own services before the provider builds. |
| Configuration             | Shipped YAML defaults merged with optional per-user overrides.                         |
| Logging                   | Structured logging routed to Godot output and, when eligible, to on-screen notices.    |
| `IMainThreadDispatcher`   | Starts Godot-bound work on the main thread from any thread, awaitably.                 |
| Component system          | `IComponent` and `IComponentHolder`: capabilities resolved locally through a holder.  |
| Scene installers          | `ISceneInstaller`: template-backed assembly of scene modules.                          |
| Shared model services     | `ISharedModelRegistry`: one loaded backend per model, shared through fair scheduling.  |

### Pages

- [Logging And Notices](logging-and-notices.md): providers, notification-eligible entries, the notification sink,
  pipeline diagnostics, sensitive payloads and the error-reporting conventions.
- [Scene Installers](scene-installers.md): the installer contract, coordinators and children, copy and rebase,
  reinstall, target-scene precedence, baselines and editor installation.
- [Shared Model Services](shared-model-services.md): layers, keys, loading, scheduling, work items, handles and
  diagnostics.

### Global Scene

The global scene is a Godot autoload, so it exists before the first scene and survives every scene change. Its root
is the game root. Beneath it sit the XR manager, which owns XR runtime selection and the composited UI panel (see
[XR Runtime Boundary](../hand-tracking.md#xr-runtime-boundary)), and a dedicated UI viewport of 1800 × 1200 pixels with
a transparent background. All 2D shell UI, including the loading screen and the widget overlay, lives in that viewport
(see [Game Shell](../game-shell.md)).

The game root exposes two configuration surfaces for startup: the fallback start scene, as a scene path, and the
splash scene, as a packed scene. The startup flow that uses them belongs to
[Game Shell: Startup Flow](../game-shell.md#startup-flow). When the game runs for an integration test, or a test
scene is launched directly, the game root still builds its services but skips the startup flow, so the test scene
runs as it is.

Only one game root may be active at a time; a second one fails. The one exception is an integration test: there, a
game root that is not the autoload's may take over from the autoload's root, so a test scene can bring its own.

### Service Resolution

The game root is the global `IServiceProvider`, backed by Microsoft dependency injection and reachable through a
static instance accessor. Systems resolve shared services from it instead of reaching for scene paths or autoload
nodes. The provider is built exactly once, when the game root enters the tree, in this order:

1. The game root's own instances: the dispatcher and the shared model registry, each registered as the exact
   instance the root owns, never the root itself.
2. Configuration and logging infrastructure, so every later service can consume them.
3. The game root's built-in services, such as content resolution, scene context and lore queries.
4. Resource registrars: resources listed on the game root that implement `IServiceRegistrar`, in list order.
5. Scene registrars: nodes beneath the game root that implement `IServiceRegistrar`, found depth-first in child
   order, so startup is reproducible. The XR manager registers itself this way.

After the build, the root resolves the services it needs for startup, such as the XR manager, from the provider.
Nothing registers after the build. Resolving a service that is not registered returns nothing; resolving before the
build or after the root leaves the tree fails.

- **Ownership.** An instance handed to the collection stays owned by whoever created it: the root's dispatcher and
  registry, the configuration, the notification sink, and every node or resource a registrar registers as itself,
  which Godot frees with its scene. The provider owns only the services it constructs, and disposes the disposable
  ones when the root leaves the tree.
- **Duplicates.** Registrations are not checked. A later registration of a service type replaces an earlier one when
  a single service is resolved, so the order above is also the override order, with scene registrars last.
- **Start-up failure.** If start-up fails, because the shipped configuration file is missing or a registrar or the
  provider build throws, the game root catches the failure, writes it to the engine's error output (logging may not
  exist yet) and quits with a failure code. Not yet implemented; see [Current Gaps](#current-gaps).

A new service is added by registering it, through the root's built-in list or through a registrar, without changing
any consumer.

### Configuration

Configuration uses Microsoft configuration with YAML sources:

- **Shipped defaults** in `res://AlleyCat.yaml` (the repository's `game/AlleyCat.yaml`), required. The file documents
  its own settings and the override mechanism in comments.
- **User overrides** in `user://AlleyCat.yaml`, optional. Values merge over the defaults with standard Microsoft
  configuration precedence, so a user file holds only what changes. A missing file is not an error.

Godot `res://` and `user://` paths are converted to physical paths at the boundary, since the .NET configuration
providers read real files. Configuration is read once at startup; there is no hot reload.

Core registers only the merged `IConfiguration` for settings. Each subsystem owns its option sections: binding,
validation and behaviour when a required value is missing. A subsystem that needs a single explicit YAML file, for
example for an editor tool or test, builds that source itself from the same helper. Core never references a
subsystem's options.

The top-level sections are each owned by their area: `STT` and `TTS` by [Speech](../speech.md#constraints), `AI`,
`DecisionWait` and `Diagnostics` by [Character Minds](../character-minds/index.md), and `Logging` by
[Logging](logging-and-notices.md#logging).

### Game Clock

`IGameClock` is the shared source of game time, registered by the game root. It reports seconds since the clock was
created at start-up, from a steady high-resolution timer, and never runs backwards or below zero. It measures real
time, so it keeps running while the scene tree is paused. A timer reading that is not a finite number is an error,
not a time. Consumers that stamp events or measure ages read this clock rather than engine frame time.

### Main-Thread Dispatcher

The dispatcher is the one awaitable boundary for starting Godot-bound work from any thread. The game root creates and
owns it for its lifetime, supplies Godot's deferred call and main-thread check, and registers it as
`IMainThreadDispatcher`. It is a plain service, not a scene node, and the root does not implement it.

- **Two forms.** A submission is either a synchronous action or an asynchronous function that receives a cancellation
  token. Each takes a caller token and returns an awaitable for that one invocation.
- **Inline on the main thread.** A submission made on the main thread runs at once, without a queue hop; a
  synchronous one returns already completed. Its exceptions still surface through the awaitable, never synchronously.
  Without a main-thread check, every submission is queued.
- **FIFO off the main thread.** Other submissions are queued and start on the main thread through Godot's deferred
  calls, in global acceptance order. Each flush takes a snapshot of its batch; work queued during a flush runs in a
  later deferred callback.
- **Cancellation.** A submission whose token is already cancelled is rejected and never queued. Cancelling before a
  queued item starts settles it as cancelled without running it. A started asynchronous function receives a token
  linked to the caller's token and the game root's lifetime.
- **Results.** Failures fault the returned awaitable. Completions schedule their continuations asynchronously, never
  inline with queue processing. Only the start of the work is on the main thread; code after an incomplete await
  inside it may continue elsewhere.
- **Shutdown.** When the game root leaves the tree, the dispatcher atomically stops admission and drops its queue.
  Every accepted awaitable, queued or running, settles as cancelled at once; running asynchronous work is told to stop
  through its token, but nothing waits for it. Later submissions return cancelled.

Both paths share the same admission, cancellation and shutdown rules. Agent tools start their Godot-side actions
through this dispatcher (see [Character Minds](../character-minds/index.md)).

### Components

The component system attaches reusable capabilities to game entities through interfaces rather than inheritance or
scene paths. `IComponent` marks a component; a component may implement several capability interfaces.
`IComponentHolder` exposes an ordered, explicit list of components, which the holder builds and caches itself. There
is no recursive discovery through the scene tree. Both Godot nodes and plain objects can be holders.

Typed queries on a holder:

- **Try get.** Succeeds only when exactly one component matches.
- **Get all.** Every matching component, in the holder's own order.
- **Require.** The single match, or a failure naming the holder's type, its node name and path when it is a node, and
  the requested type, when there are none or several.

A holder is also a local `IServiceProvider`. Resolving a type returns nothing for no matching component, that exact
component for one, and fails for several, counting duplicate entries of the same instance. It resolves only the
holder's own components: never the holder itself, nested holders or global services, and it never constructs,
caches, injects or disposes anything.

Capability interfaces name a behaviour, such as `ILocomotion`. Holder trait interfaces, which say what an entity can
do, use adjectives or nouns, such as `ISeeing` or `IAnimatable`, or `IHasX` when clearer, and may provide default
members for typed access. The character root is the main holder (see [Characters](../characters.md#character-root)).

### Shutdown

The game root stops its foundations when its lifetime ends. The stop is shared by the application-shutdown boundary
(the game shell's [exit request](../game-shell.md#exit)) and the root's tree exit, and is idempotent, so whichever comes
second does nothing:

1. Every model scheduler stops admission and settles queued items as cancelled, and loads still in progress are asked
   to cancel. Motion workers stop at the same time.
2. Each backend is disposed on a worker thread once its load has settled and no item is running. A load that finishes
   after the stop is disposed at once.
3. Diagnostic recorders that registered a drain, such as motion traces, then finish, after the model work whose
   output they record.

The stop returns one aggregate completion and never blocks the main thread. A disposal failure faults that
completion; the exit request logs it and quits anyway. Drains still run when the model or motion stop faults, and a
drain failure is logged without faulting the shared completion. Native calls cannot be interrupted, so a native call
that never returns still prevents a graceful exit.

The order of the dispatcher and the stop depends on which boundary comes first:

- **Exit request.** The dispatcher stays open and the main thread keeps running while the stop and drains complete;
  the quit is then scheduled on the main thread. At tree exit the dispatcher closes and the second stop does nothing.
- **Tree exit first,** as when a game root is freed between integration tests. The dispatcher closes first, then the
  stop starts and the provider is disposed without waiting for it. A later stop failure can then reach only the
  engine's own error output, since logging is gone.

Model work never waits on the dispatcher. Loads, backends and work items run off the main thread and touch no Godot
API, so closing the dispatcher cannot hold up disposal. Disposal waits for the whole of a running item, so an item that
awaited main-thread work would hold its backend until that work settled; this is one reason work items must stay free
of Godot.

### Interfaces

- **Game root (`Game`).** Static instance and `IServiceProvider`; the fallback start scene and splash scene
  settings; the pause flag and exit request owned by [Game Shell](../game-shell.md#interfaces).
- **`IServiceRegistrar`.** Registers a node's or resource's services before the provider is built.
- **`IConfiguration`.** The merged configuration, available before any consumer is constructed.
- **`ILogger` and `ILogger<T>`.** Structured logging with configured category levels (see
  [Logging And Notices](logging-and-notices.md)).
- **`IUINotificationEntry`.** Entry state that makes a log entry show as a notice: notice text and lifetime.
- **`IMainThreadDispatcher`.** Awaitable main-thread start with the inline, FIFO, cancellation and shutdown
  guarantees above.
- **`IComponent` and `IComponentHolder`.** Ordered local components with try, get-all, require and local service
  resolution.
- **`ISceneInstaller`.** Installation into a typed context, with the copy, rebase, precedence and baseline rules of
  [Scene Installers](scene-installers.md).
- **`ISharedModelRegistry`.** Resolves a shared model by definition; its handle submits work items and reports the
  shared load (see [Shared Model Services](shared-model-services.md)).

### Current Gaps

- **Direct Godot output.** About two dozen gameplay, UI, speech and IK files still print diagnostics straight to
  Godot output instead of going through the logger (see
  [Errors And Notices](logging-and-notices.md#errors-and-notices)).
- **Start-up failure not caught.** A missing shipped configuration file, or a registrar or provider build that
  throws, escapes the root's tree entry. Nothing is caught or undone: the root stays claimed without a provider, every
  later resolution fails, and the game does not quit (see [Service Resolution](#service-resolution)).
- **Template references not cleared.** Copying leaves a reference that cannot be rebased pointing at the template
  node, and nothing clears it or fails afterwards; only the character runtime step checks its own references. Once
  the template instance is freed, the installed node holds a reference to a freed node (see
  [Copy And Rebase](scene-installers.md#copy-and-rebase)).
- **Motion knowledge in core.** Core installation code itself tries the motion runtime's native skeleton mount and
  the humanoid skeleton's node name when finding target equivalents, instead of asking the motion runtime (see
  [Finding Target Equivalents](scene-installers.md#finding-target-equivalents)).
- **Implicit child installers.** The character role coordinator falls back to running its direct child installers
  when it lists none (see [Coordinator And Children](scene-installers.md#coordinator-and-children)).

## Key Decisions

- **One global provider on the autoload.** Systems resolve services from the game root rather than from scene paths
  or static accessors, so placement can change without breaking consumers, and registration needs no consumer
  changes.
- **Registrars instead of hard-coded nodes.** Scene nodes and resources register themselves, so the game root needs no
  knowledge of which nodes provide services.
- **Core owns infrastructure, not options.** Keeping subsystem option types out of core stops core depending on every
  feature and leaves validation with the code that understands the values.
- **One switch per diagnostic category.** Tying notices to the category level means one setting turns a diagnostic on
  or off everywhere, and the level filter keeps disabled diagnostics nearly free.
- **Notices are entry state.** An entry decides whether it can appear on screen; the provider never inspects
  categories or messages, so features add notices without touching core.
- **An inline fast path.** Main-thread callers skip a frame of latency, while off-thread callers keep strict
  ordering. Asynchronous continuations protect callers from re-entrancy inside the queue.
- **Explicit components, not discovery.** A cached, ordered list gives deterministic queries and clear failures;
  scanning the tree would tie capabilities to scene layout.
- **Templates are the wiring.** Inspectable templates let contributors read and edit how a module is wired, and
  template edits reach installed scenes without code changes.
- **Precedence from the local scene only.** Reading only what the target scene itself serialises is a simple,
  predictable rule; a value-based merge would need a snapshot of earlier templates and guess at intent.
- **Baseline deltas.** Applying only template-versus-baseline differences lets templates adjust content the target
  already owns, such as a facing correction, without overwriting the target's own values.
- **Share backends, not state.** Sharing one native session per model saves memory; keeping state per consumer keeps
  behaviour identical to unshared use. Fair round-robin stops one busy consumer starving others.
- **Never interrupt native calls.** Native inference cannot be cancelled safely, so cancellation is logical and
  disposal waits for the call to return.

## Constraints

- **Threading.** Godot APIs and UI nodes are touched only on the main thread. Background work reaches them through
  the dispatcher. Model backends and work items never touch Godot.
- **Startup order.** Configuration and logging are registered before any service that consumes them; nothing
  registers after the provider is built.
- **Start-up failure.** A failed start-up is reported to the engine's error output and quits with a failure code.
- **Single ownership.** The game root owns exactly one dispatcher and one shared model registry, registered as those
  exact instances.
- **Non-blocking shutdown.** Stopping never blocks the main thread and is idempotent.
- **Logging.** All diagnostics use the logger API with structured templates and fitting levels. Error notices go
  through the notification provider; diagnostic notices through notification-eligible entries.
- **Core independence.** Core never references subsystem option models, feature-specific log categories or
  feature-specific notice entries.
- **Installers.** Installers use relative paths, template-authored references or component binding; no absolute
  paths or concrete model names outside reference fixtures.
- **Configuration surfaces.**
  - `res://AlleyCat.yaml` and `user://AlleyCat.yaml`, including the `Logging:LogLevel` section.
  - Game root: fallback start scene, splash scene and its list of resource registrars.
  - Installers: the inspector install trigger; coordinators: template and baseline.

## External Dependencies

- **Microsoft.Extensions.DependencyInjection**: the global service provider.
- **Microsoft.Extensions.Configuration** with the NetEscapades YAML provider: configuration sources.
- **Microsoft.Extensions.Logging**: logging framework and category filtering.
- **Godot autoloads, deferred calls and main-thread check**: the global scene and the dispatcher's scheduling.
- **Godot packed scene state**: target-scene override detection.

## Verification

- The global scene is an autoload with the XR manager, a 1800 × 1200 transparent UI viewport and the game root's
  startup settings.
- Resolving the dispatcher and the shared model registry returns the exact instances the game root owns, not the root.
  Scene and resource registrars are discovered before the provider builds, and the XR manager resolves through it.
  A later registration of a service type wins over an earlier one, and the provider disposes only what it built.
- With only the shipped file, the game starts with its defaults; a user file overrides matching values and leaves the
  rest. Core registration references no subsystem options. A missing shipped file or a throwing registrar reports the
  failure and quits with a failure code (intended; see [Current Gaps](#current-gaps)).
- The game clock starts near zero, never decreases, keeps running while paused and rejects non-finite readings.
- Error and critical entries post notices; ordinary entries below that level never do. A notification-eligible entry
  posts its own text and lifetime below the error floor, and posting is guarded against re-entry. A post from a
  background thread reaches the notice widget through the dispatcher.
- Pipeline entries log at `Trace` under `AlleyCat.Pipeline`; only the three milestones post; a shortened notice
  detail leaves the console line complete; a `Trace` override enables console and notices together, and the shipped
  level keeps both off. A child category's level alone toggles its entries, tested with neutral fixtures.
- A sensitive payload logger keeps its own category and serialises nothing below its required level or while its
  feature switch is off. A missing required logger fails clearly.
- The dispatcher runs main-thread submissions inline and queues others in FIFO order on the main thread; flushes take
  a snapshot; pre-cancelled and cancelled-before-start work never runs; started work sees caller and lifetime
  cancellation; failures reach awaiters; continuations are not inline; shutdown settles everything and refuses new
  work.
- Component queries follow the try, get-all and require rules with detailed failures, and local service resolution
  returns nothing, the exact component or fails on several, without touching the holder, nested holders or global
  services.
- Installers rebase references before nodes enter the tree, reconcile reused subtrees, honour target-scene
  precedence from local scene state only, keep template-wins without a source scene, copy only template-added content
  with a baseline, apply only baseline deltas, resolve or skip target equivalents as described (including ambiguous
  matches), and are idempotent. Editor undo clears and redo reinstalls installer output. After installation no node
  references the template instance, and a coordinator runs only the installers it lists (both intended; see
  [Current Gaps](#current-gaps)).
- Shared models load once per key regardless of consumer count and coalesce concurrent loads; failures reach every
  requester without retry; round-robin serves every consumer before any gets a second turn, also under continuous
  arrival; the first definition fixes a key's limit and policy; supersession, cancellation and per-item failure
  behave as described; handles keep per-call inputs isolated; diagnostics for a key arrive in order.
- Stopping cancels queued work and pending loads, disposes each backend once after its load settles and its running
  items finish, and never blocks; freeing the game root without the exit request closes the dispatcher, then stops
  the registry the same way.
- On the supported NVIDIA host, with several characters that move, speak and lip-sync, each model loads once, every
  character is served, and quitting or leaving the scene during model work keeps the main thread responsive and exits
  cleanly once native calls return.
