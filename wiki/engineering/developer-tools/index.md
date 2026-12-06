# Developer Tools

## Overview

Developer tools are the commands developers and technical artists run by hand to produce or check project content:
generated characters, animation sources and clips, API references, documentation lint and citation checks. They
must be easy to find, safe to run against protected inputs, and honest about what their checks prove. This is an
engineering-only area: nothing in it is player-visible, so it has no game page.

Each tool's usage manual is its README; this area holds the design those manuals follow.

## Design

### Parts

| Tool                           | Role                                                                                    |
|--------------------------------|-----------------------------------------------------------------------------------------|
| `character-generator`          | Builds rigged MPFB/MakeHuman characters and their colliders, and keeps import sidecars.  |
| `animation-pipeline`           | Kimodo source protection, idle clip export, reviewed locomotion ingestion and exports.  |
| `gdscript-api-doc-generator`   | Writes a structural Markdown reference for GDScript sources.                            |
| `markdown-lint`                | Checks documentation deterministically before commit.                                   |
| `spec-citation-check`          | Rejects citations of the retired numbered specifications before commit.                 |

### Pages

- [Character Generator](character-generator.md): configuration, the generation pipeline, subdivision baking, the
  forearm-twist weights, the authored rest, colliders and the Godot import contract.
- [Animation Pipeline](animation-pipeline.md): protected sources, calibrated setups, native idle clips, reviewed
  locomotion sources, set publication and the MotionBricks exports.

### Tool Layout

Every manually invoked developer tool lives under its own root in `tools/`, so a developer finds a tool, its commands
and its environment without searching the game tree.

- **Ownership.** A tool root owns its commands, implementation, configuration where needed, tests, fixtures and
  README. Nothing of a tool lives elsewhere, except the game-side assets it reads or writes.
- **Commands are the interface.** The commands a tool's README names are its supported entry points; other files
  are implementation and are never invoked directly.
- **Repository-root invocation.** Every command works from the repository root with real paths and arguments, as
  its README shows.
- **README as manual.** Each README states the supported commands, prerequisites, inputs, outputs and what its
  verification does and does not prove. It does not restate design; it links this area.
- **External GDScript.** A tool's GDScript runs outside the game project with
  `godot-mono --path game --script <absolute-script-path>`, so `game` stays the `res://` root. Such scripts stay
  under the tool root and carry no `.gd.uid` sidecars.
- **Retired names.** File, test, configuration and asset names drop the retired `anim002` token. Persisted schema,
  property, provenance and identity strings that use it keep it, because changing them would break existing data.

### GDScript API Documentation Generator

One command parses GDScript sources structurally and writes concise Markdown, to standard output or a file. The
default source root is `game/scripts`, which produces the generated
[GDScript API](../../../.opencode/skills/godot-visual-verification/references/gdscript-api.md) reference for the
photobooth helpers that visual verification uses.

- **Content.** Per class: name, inheritance, constants, signals, exported variables, functions and `##`
  documentation comments.
- **Controls.** Options include private members and non-exported variables, and cap summary length.
- **Failure.** A missing or non-directory source root fails rather than producing an empty reference.
- **Boundary.** It reads source text only: it does not run GDScript, document Godot built-ins or cover other
  languages.

### Markdown Lint

Documentation rules that agents and people get wrong by eye, such as line length, Title Case headings, file names
and page length, are checked by a deterministic lint built on markdownlint-cli2 with project rules.

- **One coverage list.** A single module decides which files are covered; both commands and the hook use it, so
  every entry point lints the same set.
- **Project rules.** Heading case, file names and page length are custom rules beside the stock markdownlint rules,
  configured in one place.
- **Commit gate.** The pre-commit hook lints staged Markdown before the .NET checks and rejects the commit on a
  failure.

The [Markdown Lint README](../../../tools/markdown-lint/README.md) is the one authoritative copy of the rules and
their coverage.

### Spec Citation Check

The numbered specifications, their IDs and their folder are retired; the game and engineering pages replaced them.
Code, tests, tools and documentation state each rule in plain words instead of pointing to documentation, so a rule
stays readable where it applies and no reference can dangle. A deterministic check enforces this.

- **What it finds.** Retired spec IDs, standalone acceptance IDs, requirement clause tags and paths into the retired
  specifications folder. Patterns are anchored on the retired area prefixes and clause letters, so version strings,
  hashes and ordinary identifiers do not match.
- **Scope.** Tracked files plus untracked files Git does not ignore, except generated engine state, third-party
  addons, dependency folders and Git's own data. Binary and non-UTF-8 files are skipped.
- **Where it runs.** The pre-commit hook checks staged files after the Markdown lint and before the .NET checks, and
  rejects the commit on a finding. A whole-repository command serves audits.

The [Spec Citation Check README](../../../tools/spec-citation-check/README.md) is the manual and the authoritative
list of patterns and coverage.

## Key Decisions

- **One root per tool.** Grouping everything a tool owns under one root keeps tools discoverable and stops their
  helpers from leaking into the game project, where Godot would import them.
- **Design here, manual there.** Usage changes with every flag; design changes rarely. Keeping them apart stops the
  README from becoming a second specification and this area from going stale with each command change.
- **Run external GDScript against the game project.** Pointing Godot at `game` keeps `res://` paths identical to
  runtime, so tool scripts load game resources exactly as the game does, without being part of it.
- **Keep persisted identifiers.** Renaming a retired token in stored schemas would invalidate published data and its
  provenance hashes; renaming only physical names gains clarity without that cost.

## Constraints

- Tools never write to protected inputs; each tool page names what it protects.
- Generated output is tool-owned and never hand-edited to hide a mismatch.
- Temporary output goes under `game/temp/`, as `AGENTS.md` requires.

## External Dependencies

- **Blender** with MPFB: character generation and Blender-hosted animation commands (see each tool page).
- **Godot (`godot-mono`)**: external GDScript, import and validation.
- **Python 3**: command implementations and their tests.
- **Node.js with markdownlint-cli2**: documentation lint.
- **Git**: the citation check's file coverage and the pre-commit hook.

## Verification

- Each tool has its own tests under its root, runnable from the repository root.
- The documentation generator produces structured Markdown for a valid root and fails for a missing or non-directory
  one.
- The lint's rules pass well-formed fixtures and report each seeded violation at its location.
- The citation check reports each seeded citation, passes clean look-alikes, and its commands exit with the documented
  codes.
- Tool-specific behaviours are listed on each tool page.
