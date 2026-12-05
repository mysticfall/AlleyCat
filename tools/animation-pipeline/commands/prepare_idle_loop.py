#!/usr/bin/env python3
"""Create a looped SOMA Action in a separate Blender preview copy."""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import sys
from tempfile import mkstemp

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from kimodo_pipeline.calibrated_setup import SetupError
from kimodo_pipeline.idle_loop import prepare_idle_loop
from kimodo_pipeline.temp_paths import resolve_temp_root


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--action", required=True, help="Generated SOMA Action in the opened blend")
    parser.add_argument("--name", required=True, help="New loop Action name")
    parser.add_argument("--frame-start", type=int, required=True)
    parser.add_argument("--frame-end", type=int, required=True, help="Inclusive closing key, equal to the opening pose")
    parser.add_argument("--window-frames", type=int, default=30,
                        help="Crossfade frames on each side of the seam (default: 30)")
    parser.add_argument("--search-frames", type=int, default=0,
                        help="Let each end move up to this many frames to the best-matching seam (default: 0)")
    parser.add_argument("--output", type=Path, required=True, help="New preview .blend beneath game/temp")
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
    try:
        output = args.output.expanduser().resolve()
        resolve_temp_root(output.parent)
        if output.suffix != ".blend" or output.exists():
            raise ValueError("Output must be a new .blend file.")
        if not bpy.data.filepath:
            raise ValueError("Open a generated SOMA authoring blend before running this command.")
        summary = prepare_idle_loop(args.action, args.name, args.frame_start, args.frame_end, args.window_frames,
                                    args.search_frames)
        output.parent.mkdir(parents=True, exist_ok=True)
        # Stage beside the destination so Blender remaps relative assets for the
        # correct directory and an incomplete save cannot become the output.
        fd, filename = mkstemp(dir=output.parent, suffix=".blend")
        os.close(fd)
        staged = Path(filename)
        try:
            bpy.context.preferences.filepaths.save_version = 0
            result = bpy.ops.wm.save_as_mainfile(filepath=str(staged), copy=True)
            if result != {"FINISHED"}:
                raise ValueError("Blender could not save the preview.")
            os.link(staged, output)
        finally:
            staged.unlink(missing_ok=True)
    except (OSError, SetupError, ValueError) as error:
        print(f"IDLE_LOOP_ERROR: {error}", file=sys.stderr)
        return 1
    print(f"IDLE_LOOP_JSON={json.dumps(summary, sort_keys=True)}")
    print(f'Prepared "{summary["action"]}" in {output}; export frames '
          f'{summary["frame_start"]}..{summary["frame_end"]}.')
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
