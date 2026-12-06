# Runtime Foundations: Logging And Notices

This page belongs to [Runtime Foundations](index.md). It covers diagnostics logging, on-screen notices, pipeline
diagnostics and the project-wide conventions for reporting errors.

## Logging

Diagnostics use Microsoft logging, registered with the configuration before the provider is built. Category levels
come from the `Logging` configuration section. Two providers receive every entry that passes the level filter:

- **Console provider.** Writes each entry, with level, category and any exception, to Godot output.
- **Notification provider.** Posts `Error` and `Critical` entries to the on-screen notice widget through the
  notification sink. An entry whose state implements `IUINotificationEntry` posts too, at any level, using the
  entry's own notification text, which may differ from its console text, and its own notice lifetime (five seconds by
  default; ordinary error notices keep the sink's default). The provider guards against re-entrant posting, and
  posting never changes what the console logs.

The notification sink accepts posts from any thread. It marshals each post onto the main thread through the
dispatcher before it touches UI nodes, finds the notice widget in the global overlay by capability, and contains every
failure, including dispatcher shutdown, so logging never throws into its caller.

Consumers receive `ILogger` or `ILogger<T>` through injection where possible. Godot nodes and resources that the
engine constructs use a core logger resolver instead. Resolving a required logger fails clearly when logging
infrastructure is unavailable; a missing logger is never silently replaced by a no-op.

**Pipeline diagnostics.** A shared pipeline log records stages, markers and latencies of the speech and mind
pipeline as `Trace` entries under the `AlleyCat.Pipeline` category. That category's level is the single switch for
both console output and notices: the logging framework filters by level before any provider sees an entry, so an
entry that reaches the notification provider has already been enabled by configuration. The shipped level sits
above `Trace`, keeping both off; a user override such as `Logging:LogLevel:AlleyCat.Pipeline: Trace` enables both.
There is no separate notification switch.

- Only three milestones are notification-eligible: the speak-tool invocation marker, speech audio generation and
  lip-sync preparation. Every other stage, failure, high-frequency step and session-end measurement uses a log-only
  latency kind with the same console coverage and no notice.
- A notification-eligible latency may carry a shorter notice detail, or none; the console line always keeps the full
  detail.
- Any feature may define a child category under `AlleyCat.Pipeline` for its own diagnostics. The child category's
  level alone toggles its entries and notices, and changing it leaves the parent milestones and other notices
  unchanged. The feature owns its entries, their notification eligibility, its shipped level and its tests; the
  speech-to-text dispatch notice is the current instance (see [Speech](../speech.md#constraints)).

**Sensitive payloads.** A third-party component that can log request or response payloads keeps its own category
and level controls. Its payload is serialised only once that category's required level is enabled, and any feature
switch the owning subsystem defines must also be on. The owning subsystem decides what is sensitive and which level
is required (see [Character Minds](../character-minds/index.md)).

## Errors And Notices

These conventions apply to every area:

- **Gameplay-impacting errors are shown to the player** through the notification API: the notice widget (see
  [Widget Overlay](../game-shell.md#widget-overlay)), reached directly or through a notification-eligible log entry.
- **Unexpected errors are logged** through the logger API, at a level that matches their severity, with structured
  message templates.
- **All diagnostics go through the logger,** never straight to Godot output. The only exceptions are the console
  provider itself and failures reported after logging is gone or before it exists, which use the engine's error
  output. Some files still print directly; see [Current Gaps](index.md#current-gaps).
- Expensive or interpolated message details are built only after checking that their level is enabled. Plain
  structured calls with cheap arguments need no guard.
- Protocol output, intentional notices and Godot calls that are not diagnostics are not logging, and may call their
  own APIs directly.
