# Agent Guidelines

AlleyCat is a VR game made in Godot. It is an immersive sandbox where the player can interact with AI-driven
characters.

This project is developed using a spec-driven workflow. Feature and component work should be driven by each feature
area's game and engineering pages, which are the source of truth for planning and delivery:

- [Game](wiki/game/index.md) — vision and what each feature achieves for the player.
- [Engineering](wiki/engineering/index.md) — design, rationale and technical rules for each feature area.
- [Workflow](wiki/workflow/index.md) — role prompts, approval and delivery.

Open `wiki/` as the Obsidian vault. Search by domain:

- **Requirements, specifications and workflow rules:** use QMD; see
  [Knowledge Search](#knowledge-search). Cite the matching section from the current checkout.
- **Code (symbols, callers, implementations):** use Trail; see [Code Navigation and
  Worktrees](#code-navigation-and-worktrees).

Don't use Trail to find requirements or QMD to find code. If the right index is unavailable or stale, fall back to
the [Game](wiki/game/index.md) and [Engineering](wiki/engineering/index.md) indexes for requirements and direct file
inspection for code.

## Knowledge Search

Always scope QMD to a collection:

| Question                                | Collection(s)                 |
|-----------------------------------------|-------------------------------|
| Player-visible feature outcome          | `game`                        |
| Design, rationale or technical rule     | `engineering`                 |
| Role duties, approval, delivery, review | `workflow` + `workflow-build` |

`workflow-build` holds only the Build role prompt, which `workflow` cannot index. Search both for process questions.

- Start with keywords: MCP `query` with a typed `lex` search, `collections` and `rerank: false`, or CLI
  `qmd search "<terms>" -c <collection> -n 5` (BM25, well under a second).
- Add a `vec` search, or use `qmd vsearch`, only when keywords miss a paraphrased concept and `qmd status` shows a
  current vector index.
- Never run an untyped MCP `query` or a prefix-free `qmd query`: it expands the query with a local LLM and can take
  about 30 s on a cold start. If you must, pass `rerank: false` / `--no-rerank`.
- Read the hit with `qmd get <path>:<line>:<count>` or `read` on the matching `wiki/` file. Map
  `qmd://<collection>/...` to the collection's folder, such as `qmd://engineering/...` to `wiki/engineering/...`.
  More detail is in the [QMD skill](.opencode/skills/qmd/SKILL.md).

Use [Readable Writing](.opencode/skills/readable-writing/SKILL.md) for replies, plans, instructions and reports.

## Primary-Agent Workflow

The `plan`, `build` and `Workflow` agents load
[OpenChamber Workflow](.opencode/skills/openchamber-workflow/SKILL.md) for native plans, approval, plan-level progress,
delegation, recovery, and user-approved worktree/session handoffs. Role instructions retain specialist gates.

## Specification Authoring Standard

- Each feature area has an engineering page in `wiki/engineering/` (design and rationale) and, when it has anything
  player-visible, a game page in `wiki/game/` (what it achieves for the player). A tool's design goes on an
  engineering page; its usage manual stays in its README. Write and review these pages with the `writer-guide-specs`
  and `reviewer-checklist-specs` skills, which hold the rules.
- Never retain superseded code or documentation for "historical provenance": delete it or rewrite it to describe
  only the current contract — git history is the archive. This applies to specifications, code comments, tests,
  and asset metadata alike.

## Bug Work

For a reproducible defect, the reported user-visible symptom remains the parent acceptance outcome. The `plan`, `build`,
`coder`, and `reviewer` instructions own role-specific reproduction, implementation, evidence, and review enforcement.
Urgent safety or integrity containment may precede reproduction only when delaying containment would itself be unsafe;
containment is not symptom resolution, and the parent outcome remains open.

## Project Structure

```text
game/
├── src/                          # C# gameplay and systems code
├── assets/                       # Scenes, models, textures, and audio assets
├── data/                         # Gameplay data and content definitions
├── project.godot                 # Godot project configuration
└── AlleyCat.csproj               # Game C# project file
wiki/                             # Obsidian vault: project knowledge
├── game/                         # Vision and player-facing feature pages (start at game/index.md)
├── engineering/                  # Feature design pages and tool design (start at engineering/index.md)
└── workflow/                     # Agent role prompts, approval and delivery
tests/
├── src/                          # C# unit tests without Godot API dependencies
└── AlleyCat.Tests.csproj         # Unit test project file
integration-tests/
├── src/                          # Godot-running unit tests for game components
└── AlleyCat.IntegrationTests.csproj # Integration test project file
test-framework/
├── src/                          # Shared integration test framework implementation
├── test/                         # Unit tests for the test framework
├── AlleyCat.TestFramework.csproj
└── AlleyCat.TestFramework.Tests.csproj
tools/                            # Manually invoked developer tools, grouped by owner
AlleyCat.sln                      # Root .NET solution wiring game and test projects
AGENTS.md                         # Agent operating rules and project-specific instructions
README.md                         # Repository overview and developer onboarding
```

## Content Packs

Content packs under `game/content/` are authored by users and managed outside this repository. Nothing in the
repository may reference a specific content pack in any form: no pack IDs, paths, characters, scenes, assets, or lore
in code, tests, fixtures, specs, documentation, scenes, resources, or import settings. Tests that need a content pack
use repository-owned fixture packs. Generic `res://content/` handling and placeholder examples such as `my_pack` are
fine.

## Running The Game And Verification

- Run the game from the project root with `godot-mono --path game`.
- For pre-handoff verification, also run `dotnet format --verify-no-changes AlleyCat.sln` and
  `dotnet build AlleyCat.sln -warnaserror`.
- After changing documentation, run `tools/markdown-lint/commands/lint-doc-files.sh <changed files>` (or
  `lint-docs.sh` for all) and report the result in your handoff's validation section. See
  [Markdown Formatting](#markdown-formatting).

## Temporary Artefacts

- Write agent-created temporary project artefacts under a task-specific directory in the current checkout's
  `game/temp/` (`res://temp/`). This includes logs, captures, probes, review copies, test overlays, and scratch data.
- Do not use `/tmp`, `/tmp/opencode`, or other RAM-backed locations for these artefacts, even if a tool suggests them
  as scratch space. Set the tool's output or scratch directory to `game/temp/`; if it cannot be redirected, do not
  use it to create bulk artefacts there. Check the destination filesystem and free space before making large copies.

## Integration Testing

- Load the `godot-integration-testing` skill before authoring, running, triaging, or reporting integration tests.
- Keep execution and fixture-authoring rules in that dedicated skill so this global entrypoint stays lean.
- When `xvfb-run` is available, run windowed integration tests under a virtual framebuffer to avoid disruptive
  windows; see the `godot-integration-testing` skill for the exact wrapper and the software-rendering caveat.

## Language

Use British English, except when the instruction specifies otherwise.

## Markdown Formatting

Documentation lint enforces line length, Title Case headings and file names; its
[README](tools/markdown-lint/README.md) is the one authoritative copy of the rules, coverage and setup. Don't restate
those rules in other instructions.

## Tools

Always use **Context7** for API documentation, code generation, setup, or configuration tasks related to Godot and other
libraries/frameworks. For Godot API, use `/godotengine/godot-docs` as `libraryId`.

`tools/` is the home for every manually invoked developer tool. Each tool owns its commands, implementation,
configuration where required, tests, and scope-appropriate README. See [Tool
Layout](wiki/engineering/developer-tools/index.md#tool-layout) for the authoritative contract, and the
[Engineering index](wiki/engineering/index.md#tool-manuals) for each tool's README.

When you encounter an image that you need to analyse, use the `read` tool to load the image file. The tool returns image
contents for direct inspection.

## Code Navigation and Worktrees

Use the Trail MCP server or the checkout launcher (`sh .trail/run`) for code.
The launcher requires Bubblewrap and limits writes to the local graph cache. Trail matches lexically, not
semantically, so pick the tool by what you already know:

| Goal                                 | MCP tool            | CLI                                        |
|--------------------------------------|---------------------|--------------------------------------------|
| Find a class or member by name shape | `trail_find_all`    | `grep 'class \w*Gaze\w*' --in game/src`    |
| See a file's members and line spans  | `trail_file_api`    | `skeleton <file>`                          |
| Who calls a uniquely named symbol    | `trail_trace_calls` | `callers <Class.Member>`                   |
| Explore an unfamiliar concept        | `trail_find_code`   | `ask "<keywords>" --source --in game/src`  |

- Prefer exact patterns over questions. `find_code`/`ask` ranks tests and helpers first; always narrow it with
  `in: "game/src"` (or the relevant project) and confirm the definition with `file_api`. CLI commands run as
  `sh .trail/run <command>`.
- Patterns are JavaScript regexes: use `|` for alternation, and escape `(` or pass `fixed: true` / `--fixed`.
  Narrow to a file or folder with `in` / `--in`; the CLI's positional argument is the repository root, not a path.
- Caller lookup undercounts names shared by several symbols (for example `Build`). For those, and before any
  rename, also run `find_all` for `\bName\(` (escaped parenthesis; it also catches unqualified calls inside the
  class) and report every site.
- Ignore the `[trail] tokens saved` banner; don't relay it to the user.

Read the cited source when an excerpt is incomplete; inspect files directly if the index does not cover them.

Worktrunk's [project hooks](.config/wt.toml) refresh checkout-local indexes.
Inspect the destination, base, pending changes and hooks before an authorised
worktree operation. Approval to refresh an index does not authorise creating,
moving, merging or removing a worktree. Never reset a checkout to refresh it,
copy another checkout's index or change global hooks. If a refresh fails,
report which index is stale and preserve the checkout.
