# Content Packs

## Overview

Content-pack resolution decides, once per process, which content set the game runs: the built-in fallback content or
one optional pack. It gives the game shell the start scene to load, and gives every other system a generic
current-content context (identity, root path and spoken language) to load content-relative resources from, without
knowing whether the content is built in or a pack. The experience it must deliver is on the
[Content Packs game page](../game/content-packs.md), which also shows authors how to set up a pack.

## Design

### Content Layout

| Content set       | Identity    | Root                       |
|-------------------|-------------|----------------------------|
| Built-in fallback | `default`   | `res://`                   |
| Optional pack     | `<pack-id>` | `res://content/<pack-id>/` |

- Packs live under the fixed directory `res://content/`, one subdirectory per pack, named by its pack id.
- A pack id must be a single safe path segment: no `/`, no `..` and no surrounding whitespace; a requested id must
  also not be empty. Ids are never trimmed. Ids match directory names exactly. An invalid id, whether requested or
  named by the selection manifest, fails resolution clearly (see [Current Gaps](#current-gaps)).
- The **selection manifest** (`ContentManifest` at `res://content/manifest.tres`) names the default pack. It is the
  only pack-selection contract and carries nothing else. Without it, or with an empty default pack id, no default pack
  is declared. A selection manifest that exists but cannot be loaded as a `ContentManifest` fails resolution clearly,
  as a broken pack manifest does (see [Current Gaps](#current-gaps)).
- The optional **pack manifest** (`ContentPackManifest` at `res://content/<pack-id>/manifest.tres`) declares the
  pack's own metadata: its start scene and its spoken language. Both are optional and default to the conventional
  start scene and English.
- A pack's conventional start scene is `start.tscn` at its root.

### Selection

One rule selects the content, in priority order:

1. **Bypass.** Two conditions skip packs: the `--no-content-pack` switch (the command-line switch the game page
   describes) and integration-test runs, which players never see. Then no pack is considered: the built-in content
   is selected, the supplied fallback start scene is returned, and no pack manifest is read and no start scene
   probed. The switch wins over a requested or default pack without reporting a conflict. When the switch is active,
   the game logs exactly one notice that configured packs are skipped, so an operator can tell from the log why a
   configured pack did not load (see [Current Gaps](#current-gaps)).
2. **Requested pack**, named by `--content-pack <id>` or `--content-pack=<id>`. If its start scene does not exist,
   resolution fails. `--content-pack` without a value, or followed by another option, is an invalid explicit request
   and fails resolution clearly rather than being ignored (see [Current Gaps](#current-gaps)).
3. **Default pack**, named by the selection manifest. If its start scene does not exist, resolution falls through.
4. **Built-in fallback content**, starting the fallback scene the caller supplies.

For each candidate pack, the resolver first reads the pack manifest to find the start-scene path, then probes that
path. A declared start scene is trimmed; blank means the conventional `start.tscn`, a `res://` path is used as
written, and anything else resolves against the pack root. A declared scene wins over an existing `start.tscn`. A pack
manifest that exists but cannot be loaded fails resolution, for the default pack too, because the probe path cannot be
known without it.

The probe checks only that the scene file exists. A scene that exists but cannot be loaded is still selected: that
is not detected here, and loading the scene is the [Game Shell](game-shell.md#startup-flow)'s concern.

### Current-Content Context

The context resolves by the same rule as the start scene, so both always agree on the selected pack; a declared start
scene changes only the probed path, never the identity, root or language. For the selected pack, the declared
language is normalised: trimmed, matched case-insensitively, and reduced to its primary sublanguage (`en-GB` becomes
`en`). The supported set is English and Korean (`en`, `ko`), and the context stores the lowercase code. A blank or
missing declaration, the built-in content and both bypasses resolve English. An unsupported language fails
resolution with a message naming the pack, the manifest path, the declared value and the supported set, and the game
must not then run the pack in another language (see [Current Gaps](#current-gaps)).

The context is cached for the rest of the process once resolved, behind thread-safe lazy initialisation. A failed
resolution is not cached, so the next call retries.

### Startup

The game root registers one resolver as a process-wide service. At startup, before the start scene loads, it
resolves the selected pack together with its spoken language, then asks for the start scene, passing its own
configured fallback scene; the resolver never hardcodes the fallback path. An unreadable pack manifest or an
unsupported language therefore fails startup before the start scene loads, and any resolution failure at startup
fails startup clearly rather than leaving the loading screen waiting (see [Current Gaps](#current-gaps)). Later
consumers read the cached context. Loading and entering the start scene belongs to the
[Game Shell](game-shell.md#startup-flow).

### Interfaces

- **`IContentResolver`**: the service other systems resolve. It returns the start scene for a supplied fallback,
  never nothing, and the current-content context. Both fail rather than silently fall back where the selection rule
  says so.
- **`ContentContext`**: the current content's identity (always present), root path and spoken language. Each
  consumer applies its own rule to it; these are all of them today:
  - **Lore**, including dialogue examples, reads only from folders under the selected content's root, so a pack
    does not inherit built-in lore (see [Stories And Lore](stories-and-lore.md#content-layout)).
  - **Animation variants** accept animation projects owned by the built-in content or by the selected pack, and
    reject any other pack's (see [Character Movement](character-movement.md#animation-catalogue)).
  - **Speech** reads the language for transcription and synthesis (see [Speech](speech.md#constraints)).
  - **The scene context** exposes the context for convenience, which is how lore and decision prompts reach it (see
    [Scene Context](characters.md#scene-context)).
- **`ContentManifest`** and **`ContentPackManifest`**: the resources authors edit; see
  [Setting Up a Pack](../game/content-packs.md#setting-up-a-pack).
- **Command line**: `--content-pack` requests a pack and `--no-content-pack` bypasses packs. Both are user
  arguments, read only after Godot's `--` separator; placed before it, they have no effect (see
  [Current Gaps](#current-gaps)). Syntax and usage: [Launch Options](../../README.md#-launch-options).

### Current Gaps

- **Startup failures are not handled.** If a requested pack's start scene is missing, or a candidate pack's manifest
  cannot be read, start-scene resolution fails inside the game root's startup sequence with nothing handling the
  error, and the loading screen may stay up. This is not confirmed by a run.
- **The language is checked late, and a failed check does not stop the pack.** Startup resolves only the start
  scene, which does not check the language. The context, and with it the language check, resolves in whichever
  consumer asks for it first, after the start scene has loaded: the speech transcriber and character voices when
  they become ready, the animation catalogue when it builds, or the scene-context provider when a character's mind
  first asks for the scene. The engine reports the failure and the scene keeps running. Because failures are not
  cached, every later consumer retries and fails in turn:
  - The scene-context provider fails on every call, so characters' minds cannot start sessions, decide or evaluate
    attention.
  - The speech transcriber is left without request settings, so the player is not transcribed.
  - The animation catalogue does not build.
  - Character voices receive no content language and keep the voice generator's own configured language (English by
    default).
- **The command-line options are read from opposite sides of `--`.** `--content-pack` is read only from the engine
  arguments before `--` and is ignored after it. `--no-content-pack` is read correctly, only after `--`.
- **The bypass notice is logged twice.** With `--no-content-pack`, start-scene resolution logs the notice and
  context resolution logs it again.
- **Pack ids are not validated.** Ids are used verbatim as directory names:
  - `/` and `..` segments pass into the resource path unchecked.
  - Surrounding whitespace is not rejected, so an id such as ` pack` or a whitespace-only id is probed as a pack.
  - `--content-pack=` and `--content-pack` as the last argument count as no request, and `--content-pack` followed
    by another option takes that option as the id.
- **A broken selection manifest does not fail clearly.** One that loads as another resource type throws a raw cast
  error when the resolver is created, without naming the manifest. One that fails to parse may load as nothing and
  silently declare no default pack.

## Key Decisions

- **Generic root, no domain paths.** The core exposes only identity, root and language. Lore, animation and other
  consumers derive their own relative paths, so the core never depends on a content domain.
- **Fail on an explicit request, fall back on a default.** Someone who names a pack wants that pack; silently starting
  other content would hide the mistake. A malformed request is still a request, so it fails rather than being
  ignored. A default pack that cannot start is an installation state the public build must survive.
- **Fail clearly on broken manifests.** A selection or pack manifest that exists but cannot be loaded is an authoring
  error, not missing content, so it fails resolution with a message naming the manifest instead of being treated as
  absent (see [Current Gaps](#current-gaps)).
- **Validate pack ids.** An id becomes a path segment, so an unchecked id could probe outside its pack's directory.
  Ids match exactly: no case policy is applied, and an id with surrounding whitespace is rejected rather than
  trimmed (see [Current Gaps](#current-gaps)).
- **Never run in the wrong language.** An unreadable pack manifest or unsupported language must fail resolution
  rather than default to English, because a pack heard and voiced in the wrong language is broken in a way that is
  easy to miss. The game does not yet stop the pack when the language check fails (see
  [Current Gaps](#current-gaps)).
- **Separate selection from pack metadata.** The selection manifest says which pack runs; each pack's own manifest
  describes the pack. Packs stay self-contained and the selection contract stays minimal.
- **Read the pack manifest before probing.** The declared start scene decides which path to probe, so a broken
  manifest must surface even when the default pack would otherwise fall back.
- **Check the language at startup, for the selected pack only.** Only the selected pack's language matters, and
  checking it before the start scene loads keeps a misdeclared pack from starting half-working (see
  [Current Gaps](#current-gaps)).
- **Resolve once and cache.** All inputs (command line, skip switch, selection manifest, integration-test flag) are
  fixed for the process, and consumers read the context every frame or per percept, so repeated resolution would be
  wasted work. Not caching failures keeps a transient failure from becoming permanent.
- **Bypass for tests.** Integration tests always run the built-in content so installed packs or arguments cannot
  change fixtures.
- **Language without infrastructure.** Packs declare a language only; speech models, endpoints and credentials stay
  in the game's configuration and deployment, so switching packs never requires backend changes.

## Constraints

- **Missing content is normal.** Check that each manifest exists before loading it, so a missing `res://content/`
  directory or manifest is an ordinary startup path, never an engine missing-resource error.
- **Fixed for the process.** Selection and language never change after startup; there is no in-process switching.
- **Thread safety.** First use of the context can race between gameplay threads, so its initialisation is guarded.
- **Supported languages are evidence-gated.** Add a language only once the deployed speech backends are shown to
  handle it.
- **Configuration surfaces.**
  - Game root: fallback start scene.
  - Selection manifest: default pack id.
  - Pack manifest: start scene, spoken language.
  - Command line: `--content-pack` and `--no-content-pack`, both after `--` (see [Current Gaps](#current-gaps) and
    [Launch Options](../../README.md#-launch-options)).

## External Dependencies

- **Godot resource system**: existence checks and loading of manifests, and probing of start scenes.

## Verification

### Selection

- With no content directory or selection manifest, the built-in content and fallback start scene are selected,
  without engine missing-resource errors.
- A selection manifest that exists but cannot be loaded as a `ContentManifest` fails resolution with a message naming
  it.
- A default pack with an existing start scene is selected; one whose start scene is missing falls back.
- A requested pack overrides the default; one whose start scene is missing fails resolution. Both argument forms,
  after `--`, request the same pack; before `--`, neither option has any effect.
- `--content-pack` without a value, or followed by another option, fails resolution.
- A requested id that is empty, or a requested or default id that contains `/` or `..` or has surrounding
  whitespace, fails resolution; an empty default id declares no default pack. Ids match directory names exactly.
- Integration-test runs and `--no-content-pack` select the built-in content, read no pack manifest and probe no start
  scene, whatever pack is requested or configured. The switch changes nothing when no pack is requested or
  configured, and logs exactly one skip notice per process.

### Start Scene

- A declared start scene is selected whenever its pack is, through a request or as the default, with or without a
  `start.tscn` present; a blank or missing declaration keeps the conventional scene.
- Pack-relative and `res://` declarations resolve as described above.
- A missing declared scene behaves like a missing `start.tscn`. An unloadable pack manifest fails resolution for the
  default pack even when its start scene is missing.

### Context and Language

- The context reports `default` at `res://` for the built-in content and the pack id at its root for a pack, and
  agrees with start-scene resolution, with or without a declared start scene.
- A declared `en` or `ko` resolves that language and follows a requested pack over the default; regional and case
  variants normalise. Missing manifests, missing declarations, the built-in content and both bypasses resolve
  English.
- An unloadable pack manifest or unsupported language fails resolution with a message naming the pack and manifest
  path, and for language the declared value and supported set.
- At startup, an unsupported language or unreadable pack manifest fails startup before the start scene loads.
- The context resolves once per resolver and is reused; a failed resolution is retried on the next call.
- End-to-end language behaviour in speech is verified by [Speech](speech.md#verification).
