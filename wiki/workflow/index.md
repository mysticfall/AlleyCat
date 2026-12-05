# Workflow

The [specifications](../specs/index.md) define what AlleyCat must do.
The [shared workflow](../../.opencode/skills/openchamber-workflow/SKILL.md)
defines how work is authorised, delegated, reviewed and recovered.

## Choosing a Role

- [Brainstormer](agents/brainstormer/agent.md) explores an idea and hands an
  agreed brief to [Plan](agents/plan/agent.md). Plan owns planning and seeks
  the user's approval.
- [Build](agents/build/agent.md) owns authorised delivery, including the
  player-visible outcome. It delegates implementation to
  [Coder](agents/coder/agent.md), documentation to [Writer](agents/writer/agent.md)
  and independent acceptance checks to [Reviewer](agents/reviewer/agent.md).
- [Loremaster](agents/loremaster/agent.md) establishes the content context
  and asks the user to settle canon. Writer drafts authorised source changes;
  [Lore Compiler](agents/lore-compiler/agent.md) validates or compiles them.
- [Workflow](agents/workflow/agent.md) maintains the collaboration rules and
  commissions independent review of harness changes.

OpenCode loads these pages through the [project configuration](../../opencode.json).
Use the built-in `plan` and `build` IDs for planning and delivery respectively.
