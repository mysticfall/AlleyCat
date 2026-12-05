"""Validate animation project manifests without Blender.

Usage: python3 tools/animation-authoring/commands/validate_project.py [--game-root game] [--manifest PATH]

Without ``--manifest``, every discovered owner (the core game and each content pack) with a project is checked.
Prints a JSON report and exits non-zero when any manifest is invalid. Never writes.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from animation_authoring.core import manifest, projects  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--game-root", default="game", help="Godot project root (default: game)")
    parser.add_argument("--manifest", help="Validate this manifest only")
    args = parser.parse_args(argv)

    if args.manifest:
        try:
            manifest.load(args.manifest)
            report = {args.manifest: []}
        except manifest.ManifestError as error:
            report = {args.manifest: [str(issue) for issue in error.issues]}
    else:
        report = projects.validate_all(projects.discover(args.game_root))

    valid = all(not problems for problems in report.values())
    print(json.dumps({"valid": valid, "projects": report}, indent=2, ensure_ascii=False))
    return 0 if valid else 1


if __name__ == "__main__":
    sys.exit(main())
