#!/usr/bin/env python3
"""Generate several Kimodo takes of one prompt, preview them in a grid, and keep the one you pick.

``generate`` runs ``kimodo_gen`` once for N samples (nine by default), imports every sample into a calibrated
character setup through the Kimodo Bridge, renders a preview video of each, and tiles the previews into one grid
video. ``pick`` copies the chosen sample's authoring blend to its destination together with a recipe recording
the prompt, seed and sample that produced it.

    python3 tools/animation-pipeline/commands/role_roulette.py generate --character female \
        --prompt "A girl walks backwards." --output game/temp/roulette/female-backward
    python3 tools/animation-pipeline/commands/role_roulette.py pick \
        --run game/temp/roulette/female-backward --sample 4 \
        --destination game/assets/animations/locomotion/<id>/source/locomotion_<id>_backward.blend
"""
from __future__ import annotations

import argparse
import json
import math
import os
import secrets
import shutil
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from kimodo_pipeline.bootstrap_paths import repository_root
from kimodo_pipeline.temp_paths import resolve_temp_root

MODEL = "Kimodo-SOMA-RP-v1"
SAMPLE_SCRIPT = Path(__file__).resolve().with_name("roulette_sample.py")
RECIPE_SCHEMA = "kimodo_roulette_v1"
TILE = (320, 360)
MAX_COLUMNS = 3


class RouletteError(ValueError):
    """Raised for an invalid request or a failed generation step."""


def setup_path(character: str) -> Path:
    path = repository_root() / "game/assets/animations/authoring/reference" / character / "kimodo_retarget_setup.blend"
    if not path.is_file():
        raise RouletteError(f"No calibrated setup for character {character!r}: {path}")
    return path


def kimodo_command(executable: str, prompt: str, duration: float, seed: int, samples: int, steps: int,
                   output: Path, constraints: Path | None) -> list[str]:
    command = [executable, prompt, "--model", MODEL, "--duration", f"{duration:g}", "--seed", str(seed),
               "--num_samples", str(samples), "--diffusion_steps", str(steps),
               "--bvh", "--bvh_standard_tpose", "--output", str(output)]
    if constraints is not None:
        command += ["--constraints", str(constraints)]
    return command


def find_samples(output: Path, samples: int) -> list[Path]:
    """Return the BVH files ``kimodo_gen`` wrote for an ``--output`` stem, in sample order."""
    found = sorted(output.glob(f"{output.name}_*.bvh")) if output.is_dir() else []
    if not found and samples == 1 and output.with_suffix(".bvh").is_file():
        found = [output.with_suffix(".bvh")]
    if len(found) != samples:
        raise RouletteError(f"Expected {samples} generated BVH files under {output}; found {len(found)}.")
    return found


def grid_layout(count: int) -> tuple[int, int]:
    """Return (columns, rows) for a grid of ``count`` tiles, at most three columns wide."""
    if count < 1:
        raise RouletteError("A grid needs at least one tile.")
    columns = min(MAX_COLUMNS, math.ceil(math.sqrt(count)))
    return columns, math.ceil(count / columns)


def grid_command(videos: list[Path], output: Path) -> list[str]:
    """Return an ffmpeg command tiling ``videos`` into one grid, padding unused cells with black."""
    columns, rows = grid_layout(len(videos))
    width, height = TILE
    command = ["ffmpeg", "-v", "error", "-y"]
    for video in videos:
        command += ["-i", str(video)]
    cells = columns * rows
    filters = [f"[{i}:v]scale={width}:{height},setsar=1[t{i}]" for i in range(len(videos))]
    filters += [f"color=c=black:s={width}x{height}:r=30[t{i}]" for i in range(len(videos), cells)]
    if cells == 1:
        filters.append("[t0]null[grid]")
    else:
        layout = "|".join(f"{(i % columns) * width}_{(i // columns) * height}" for i in range(cells))
        inputs = "".join(f"[t{i}]" for i in range(cells))
        filters.append(f"{inputs}xstack=inputs={cells}:layout={layout}:shortest=1[grid]")
    command += ["-filter_complex", ";".join(filters), "-map", "[grid]", "-c:v", "libx264", "-crf", "23",
                "-pix_fmt", "yuv420p", str(output)]
    return command


def run(command: list[str], log: Path, env: dict[str, str] | None = None) -> None:
    log.parent.mkdir(parents=True, exist_ok=True)
    with log.open("w") as stream:
        result = subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT, env=env)
    if result.returncode != 0:
        raise RouletteError(f"{Path(command[0]).name} failed with exit code {result.returncode}; see {log}")


def generate(args: argparse.Namespace) -> int:
    output = resolve_temp_root(args.output)
    if output.exists():
        raise RouletteError(f"Output directory already exists: {output}")
    setup = setup_path(args.character)
    executable = args.kimodo_gen or os.environ.get("KIMODO_GEN") or shutil.which("kimodo_gen")
    if not executable:
        raise RouletteError("kimodo_gen not found; pass --kimodo-gen or set KIMODO_GEN.")
    constraints = args.constraints.resolve() if args.constraints else None
    if constraints is not None and not constraints.is_file():
        raise RouletteError(f"Constraints file not found: {constraints}")
    seed = args.seed if args.seed is not None else secrets.randbelow(2**31)

    output.mkdir(parents=True)
    env = dict(os.environ, TMPDIR=str(output))
    if not args.allow_download:
        env.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1")
    takes = output / "kimodo" / "take"
    print(f"Generating {args.samples} samples (seed {seed})...", flush=True)
    run(kimodo_command(executable, args.prompt, args.duration, seed, args.samples, args.diffusion_steps, takes,
                       constraints), output / "logs" / "kimodo.log", env)
    bvhs = find_samples(takes, args.samples)

    def preview(index: int, bvh: Path) -> Path:
        name = f"{index:02d}"
        video = output / "previews" / f"{name}.mp4"
        run([args.blender, "--background", "--factory-startup", str(setup), "--python-exit-code", "1",
             "--python", str(SAMPLE_SCRIPT), "--", "--bvh", str(bvh), "--action", args.action,
             "--source", str(output / "sources" / f"{name}.blend"), "--video", str(video),
             "--label", f"{name}", "--view", args.view], output / "logs" / f"sample_{name}.log")
        print(f"Rendered sample {name}", flush=True)
        return video

    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        videos = list(pool.map(preview, range(len(bvhs)), bvhs))
    grid = output / "grid.mp4"
    run(grid_command(videos, grid), output / "logs" / "grid.log")

    recipe = {
        "schema": RECIPE_SCHEMA,
        "character": args.character,
        "prompt": args.prompt,
        "duration_seconds": args.duration,
        "seed": seed,
        "samples": args.samples,
        "model": MODEL,
        "diffusion_steps": args.diffusion_steps,
        "constraints": None if constraints is None else str(constraints),
        "action": args.action,
    }
    (output / "roulette.json").write_text(json.dumps(recipe, indent=2) + "\n")
    print(f"Grid preview: {grid}")
    print(f"Pick a sample with: role_roulette.py pick --run {output} --sample N --destination PATH")
    return 0


def pick(args: argparse.Namespace) -> int:
    run_dir = args.run.resolve()
    recipe_path = run_dir / "roulette.json"
    if not recipe_path.is_file():
        raise RouletteError(f"Not a roulette run (no roulette.json): {run_dir}")
    recipe = json.loads(recipe_path.read_text())
    if recipe.get("schema") != RECIPE_SCHEMA:
        raise RouletteError(f"Unsupported roulette recipe in {recipe_path}")
    if not 0 <= args.sample < recipe["samples"]:
        raise RouletteError(f"Sample must be between 0 and {recipe['samples'] - 1}.")
    source = run_dir / "sources" / f"{args.sample:02d}.blend"
    destination = args.destination.resolve()
    if destination.suffix != ".blend":
        raise RouletteError("Destination must be a .blend file.")
    sidecar = destination.with_suffix(".roulette.json")
    if destination.exists() or sidecar.exists():
        raise RouletteError(f"Destination already exists: {destination}")
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, destination)
    constraints = recipe.get("constraints")
    if constraints is not None:
        # Store the constraints by content so the recipe does not point into scratch space.
        recipe["constraints"] = json.loads(Path(constraints).read_text())
    recipe["sample"] = args.sample
    sidecar.write_text(json.dumps(recipe, indent=2) + "\n")
    print(f"Copied sample {args.sample:02d} to {destination} with its recipe in {sidecar.name}")
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)

    gen = commands.add_parser("generate", help="Generate samples and render their grid preview")
    gen.add_argument("--character", required=True, help="Calibrated setup under authoring/reference (female, male)")
    gen.add_argument("--prompt", required=True)
    gen.add_argument("--output", type=Path, required=True, help="New run directory beneath game/temp")
    gen.add_argument("--samples", type=int, default=9)
    gen.add_argument("--duration", type=float, default=8.0, help="Seconds (default: 8)")
    gen.add_argument("--seed", type=int, help="Default: random, recorded in roulette.json")
    gen.add_argument("--constraints", type=Path, help="Optional kimodo_gen constraint list")
    gen.add_argument("--view", choices=("front", "side"), default="front")
    gen.add_argument("--action", default="source_take", help="Name of the imported Action (default: source_take)")
    gen.add_argument("--diffusion-steps", type=int, default=100)
    gen.add_argument("--jobs", type=int, default=3, help="Concurrent Blender preview renders (default: 3)")
    gen.add_argument("--kimodo-gen", help="kimodo_gen executable (default: $KIMODO_GEN or PATH)")
    gen.add_argument("--blender", default="blender")
    gen.add_argument("--allow-download", action="store_true",
                     help="Let Kimodo fetch models from Hugging Face instead of running offline")
    gen.set_defaults(handler=generate)

    keep = commands.add_parser("pick", help="Copy a chosen sample's authoring blend and its recipe")
    keep.add_argument("--run", type=Path, required=True)
    keep.add_argument("--sample", type=int, required=True)
    keep.add_argument("--destination", type=Path, required=True)
    keep.set_defaults(handler=pick)

    args = parser.parse_args(argv)
    if getattr(args, "samples", 1) < 1 or getattr(args, "jobs", 1) < 1:
        parser.error("--samples and --jobs must be positive")
    try:
        return args.handler(args)
    except (OSError, RouletteError, ValueError) as error:
        print(f"ROULETTE_ERROR: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
