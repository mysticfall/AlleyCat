[![AlleyCat logo](game/assets/images/logo.svg)](https://github.com/mysticfall/alleycat)

# Alley Cat

**Alley Cat** is an experimental VR and AI game platform built for
the [Godot Engine](https://github.com/godotengine/godot).

---

## ⚠️ Project Status: Early Experimental

This project is in a very early stage of development. It is currently intended for exploration and inspiration rather
than practical use in production projects.

## 🛠️ Development Requirements

- [Godot Engine .NET 4.6](https://github.com/godotengine/godot)
- [OpenCode](https://opencode.ai)
- [Godot LSP Bridge](https://github.com/MasuRii/opencode-godot-lsp) — set the `GODOT_PATH` environment variable to
  the path of your Godot executable.

Follow the [project workflow](wiki/workflow/index.md): the built-in `plan` agent saves and shows the plan in
OpenChamber for your approval. Once you explicitly authorise implementation, the built-in `build` agent tracks
delivery in the approved plan’s `## Steps` checklist.

## 🧩 Godot Addons

This project uses assets from the following Godot addons:

- [Mirror3D](https://godotengine.org/asset-library/asset/3983) — A customisable 3D mirror addon using a SubViewport.
- [HumanShaders](https://github.com/matmadness/HumanShaders) — A set of shaders for Godot to create realistic humanoid
  characters.

## 🧩 Content Packs

Optional content packs supply the start scene and declare the spoken language (English or Korean) that player
speech recognition and NPC speech synthesis follow automatically. See [Content Packs](wiki/game/content-packs.md) for
authoring, and [Docker Services](docker/README.md#one-time-multilingual-migration) for the one-time multilingual
backend setup and live checks.

## 🧹 Linting and Formatting

C# code uses Roslyn analysers, Microsoft.CodeAnalysis.NetAnalyzers, and `dotnet format`. Markdown documentation uses
the [documentation lint](tools/markdown-lint/README.md).

Enable the repository hook and install the documentation lint once after cloning:

```bash
git config core.hooksPath .githooks
npm ci --prefix tools/markdown-lint
```

Every commit then runs:

- the documentation lint on staged Markdown files it covers
- `dotnet format --verify-no-changes AlleyCat.sln`
- `dotnet build AlleyCat.sln -warnaserror`

## 🧪 Integration Testing

See the [`godot-integration-testing` agent skill](.opencode/skills/godot-integration-testing/SKILL.md) for
integration-test quick start, filtering, diagnostics, recovery, and execution-mode requirements.

## 🎮 Launch Options

This is the one reference for the game's own command-line options. Godot passes arguments placed after its `--`
separator to the game as user arguments, for example `godot-mono --path game -- --skip-splash --no-ai`. Arguments
before `--` go to the engine. An option only takes effect on the side listed below.

| Option                        | Side             | What it does                                                    |
|-------------------------------|------------------|-----------------------------------------------------------------|
| `--skip-splash`               | After `--`       | Skips the logo splash and goes straight on to loading.          |
| `--no-ai`                     | After `--`       | Suppresses every character mind session; makes no LLM requests. |
| `--content-pack <id>`         | Before `--` (\*) | Starts the named content pack instead of the default pack.      |
| `--no-content-pack`           | After `--`       | Ignores default and requested packs; starts built-in content.   |
| `--integration-test-session`  | After `--`       | Internal: persistent integration-test session.                  |
| `--integration-probe`         | After `--`       | Internal: integration-test assembly and type probe.             |

(\*) `--content-pack` is currently read only before `--`, unlike the other options; the intended rule is after `--`.
See [Content Packs: Current Gaps](wiki/engineering/content-packs.md#current-gaps).

### Choosing an Option

- **`--skip-splash`**: faster iteration when you start the game repeatedly.
- **`--no-ai`**: run scenes without an AI backend or without spending tokens. Characters still perceive and turn
  their attention, but never speak or decide; the game shows one notice.
- **`--content-pack <id>`** or **`--content-pack=<id>`**: try a pack other than the default set in the selection
  manifest. If the named pack's start scene is missing, startup fails rather than falling back. See
  [Content Packs](wiki/game/content-packs.md) for authoring and selection.
- **`--no-content-pack`**: isolate a problem from pack content, or start the built-in content when a configured pack
  is broken. It wins over `--content-pack` and the default pack, and logs a notice that packs are skipped.
- **`--integration-test-session`** and **`--integration-probe`**: launched by the integration-test framework, with
  `--probe-assembly <path>` (and `--probe-type <type>` for the probe). Do not pass them by hand; see the
  [`godot-integration-testing` agent skill](.opencode/skills/godot-integration-testing/SKILL.md).

## 🤖 Per-User Model Overrides

Overriding models is optional, but contributors who want to optimise their token usage can run
individual OpenCode agents on cheaper or faster models from the providers they use. Create
`.opencode/opencode.json` and set per-agent models in `provider/model` format using a model available to you:

```json
{
  "$schema": "https://opencode.ai/config.json",
  "agents": {
    "plan": {
      "model": "openai/gpt-6.2-astra"
    },
    "build": {
      "model": "openai/gpt-6.2-astra"
    }
  }
}
```

Use the agent names found in the [project configuration](opencode.json); only the agents you list are overridden.

---

## 🛠️ Developer Tools

`tools/` is the home for manually invoked developer tools. The five tool roots are character generation, Kimodo
animation authoring and validation, GDScript API documentation, documentation lint and the spec citation check. Each
owns its commands, implementation, configuration where required, tests, and operational README. Start at [Tool
Layout](wiki/engineering/developer-tools/index.md#tool-layout) for authoritative ownership and tool-specific links.

## 📜 Licence

This project is open-source and available under the terms of the [MIT Licence](LICENSE).
