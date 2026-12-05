[![AlleyCat logo](game/assets/images/logo.svg)](https://github.com/mysticfall/alleycat)

# Alley Cat

**Alley Cat** is an experimental VR and AI game platform built for
the [Godot Engine](https://github.com/godotengine/godot).

---

### ⚠️ Project Status: Early Experimental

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
- [HumanShaders](https://github.com/matmadness/HumanShaders) — A set of shaders for Godot to create realistic humanoid characters.

## 🧩 Content Packs

Optional content packs supply the start scene and declare the spoken language (English or Korean) that player
speech recognition and NPC speech synthesis follow automatically. See [Content Packs](wiki/docs/content-packs.md) for
authoring and operation, and [Docker Services](docker/README.md) for the one-time multilingual backend setup.

## 🧹 C# Linting and Formatting

This repository uses Roslyn analysers, Microsoft.CodeAnalysis.NetAnalyzers, and `dotnet format`.

Enable the repository hook once after cloning:

```bash
git config core.hooksPath .githooks
```

Every commit then runs:

- `dotnet format --verify-no-changes AlleyCat.sln`
- `dotnet build AlleyCat.sln -warnaserror`

## 🧪 Integration Testing

See the [`godot-integration-testing` agent skill](.opencode/skills/godot-integration-testing/SKILL.md) for
integration-test quick start, filtering, diagnostics, recovery, and execution-mode requirements.

## 🎮 Game CLI Options

Custom game options are passed as user arguments after Godot's `--` separator, for example
`godot-mono --path game -- <options>`:

| Option | Description |
| ------ | ----------- |
| `-- --skip-splash` | Skips the splash screen at startup. |
| `-- --no-ai` | Suppresses all Mind agent sessions. NPCs keep perceiving and attending, but make no LLM requests. |
| `-- --no-content-pack` | Skips any configured or requested content pack and starts the built-in default content. |
| `-- --integration-test-session <args>` | Runs a persistent integration test session used by the test framework. |
| `-- --integration-probe <args>` | Integration test assembly/type discovery probe used by the test framework. |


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

`tools/` is the home for manually invoked developer tools. The three tool roots are character generation, Kimodo
animation authoring and validation, and GDScript API documentation. Each owns its commands, implementation,
configuration where required, tests, and operational README. Start at [Developer Tool Layout](wiki/specs/tooling/index.md)
for authoritative ownership and tool-specific links.

## 📜 Licence

This project is open-source and available under the terms of the [MIT Licence](LICENSE).
