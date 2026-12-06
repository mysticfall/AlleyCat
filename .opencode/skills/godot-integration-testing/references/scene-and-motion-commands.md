# Scene and Motion Test Commands

Run every command from the repository root after a normal Godot import and game build.

## Minimap Demo

Renders four minimap requests, saves each SVG and PNG pair under `game/temp/minimap-redesign/`, prints one
`MINIMAP_DEMO_RENDER` line per request and quits. It also runs headless with `--headless --xr-mode off`.

```bash
godot-mono --path game res://tests/spatial_minimap/demo.tscn
```

## Minimap Editor Screenshots

Set `MINIMAP_EDITOR_EVIDENCE` to an output tag when launching the editor. The Spatial Minimap addon opens the demo
scene, captures editor screenshots of the open, pan, zoom-in and zoom-out states under `game/temp/<tag>/`, and quits.

```bash
MINIMAP_EDITOR_EVIDENCE=<tag> godot-mono --editor --path game
```

## Agent Navigation Navmesh Rebake

Rebake after changing `game/tests/agent_navigation/arena.tscn`. It snaps the walkable surface to the floor top so
waypoint and arrival distances match the character.

```bash
godot-mono --headless --path game --xr-mode off -s res://tests/agent_navigation/bake_navmesh.gd
```

## Focused MotionBricks Runs

```bash
dotnet test tests/AlleyCat.Tests.csproj \
  --filter 'FullyQualifiedName~AlleyCat.Tests.Motion|FullyQualifiedName~AlleyCat.Tests.Navigation'

MOTIONBRICKS_MODEL="$PWD/game/models/motionbricks/onnx/mmm_v6_soma_fp32.onnx" \
MOTIONBRICKS_FRAMES="$PWD/game/assets/animations/motionbricks/model-frames.json" \
xvfb-run -a dotnet run --project integration-tests/AlleyCat.IntegrationTests.csproj -- \
  --test-class AlleyCat.IntegrationTests.Motion.MotionBricksIntegrationTests,AlleyCat.IntegrationTests.Motion.MotionBricksDeliveryIntegrationTests
```

- `MOTIONBRICKS_MODEL` and `MOTIONBRICKS_FRAMES` give the inference fixture explicit paths to the model and the
  model-frames file. Both are optional; unset, the fixture uses the project defaults shown above.
- These classes are headless-compatible. Tests that load the real model carry `[IsolatedProcess]`.
