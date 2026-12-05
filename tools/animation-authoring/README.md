# Animation Authoring Tool

Authors every animation in AlleyCat: generating Kimodo takes, picking and approving them, and organising them into
animation projects. The contract is [TOOL-ANIM](../../specs/tooling/animation-authoring/index.md); the project file
format is [Animation Project Format](../../specs/tooling/animation-authoring/project-format.md).

## Layout

| Path | Purpose |
| --- | --- |
| `animation_authoring/` | The Blender extension package. Importing it never imports Blender. |
| `animation_authoring/core/` | UI-free core: manifest model, categories, project discovery and paired saves. |
| `commands/` | Thin command-line wrappers over the core, for automation and checks. |
| `tests/` | Tests for the core that run without Blender. |

## Animation Projects

Each owner has at most one project, found by location only:

| Owner | Project |
| --- | --- |
| The core game | `game/assets/animations/animations.blend` and `animations.json` |
| A content pack | `game/content/<pack>/animations/animations.blend` and `animations.json` |

The `.blend` holds one `Kimodo_Source` armature and one Action per take, named `take.<take id>`. The manifest
(`animation_project_v1`) holds the variants and takes. The two files are always written together: the core stages
both beside the project, validates them, then replaces the `.blend` first and the manifest last, so a failure keeps
the previous pair.

### Manifest Shape

```json
{
  "schema": "animation_project_v1",
  "variants": [
    {
      "category": "idle",
      "id": "default",
      "tags": ["calm"],
      "description": "stands calmly, breathing slowly",
      "roles": {"loop": {"female": "idle_default_female", "male": "idle_default_male"}}
    }
  ],
  "takes": [
    {
      "id": "idle_default_female",
      "category": "idle",
      "role": "loop",
      "body": "female",
      "provenance": {"kind": "generated", "prompt": "...", "seed": 1, "durations": [10.0],
                     "model": "Kimodo-SOMA-RP-v1", "diffusion_steps": 100, "sample": 3},
      "frames": {"count": 300, "rate": 30},
      "range": [0, 240],
      "approval": "approved",
      "measurements": {"idle_loop": {}}
    }
  ]
}
```

- A role's body map uses `female` and `male` keys, or a single `both` key.
- `range` is a half-open range of sample indices into the take's Action; it may be `null` until the take is approved.
- `provenance.kind` is `generated`, `imported` (`file`, `action`), `derived` (`take`, `range`, `operation`) or
  `authored` (`range`, optional `take`). `constraints` is optional for generated takes.
- `measurements` holds the record of the role's category: `idle_loop`, `gait_cycle` or `turn_reference`.

Unknown, missing or repeated fields are errors.

## Categories

| Category | Roles |
| --- | --- |
| `idle` | `loop` |
| `locomotion` | `forward`, `backward`, `left_noncross`, `right_noncross`, `left_cross`, `right_cross`, `left_turn`, `right_turn` |

## Commands

Validate every discovered project, or one manifest:

```bash
python3 tools/animation-authoring/commands/validate_project.py --game-root game
python3 tools/animation-authoring/commands/validate_project.py --manifest path/to/animations.json
```

## Tests

```bash
cd tools/animation-authoring/tests && python3 -m unittest discover -s .
```
