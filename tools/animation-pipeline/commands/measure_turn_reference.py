"""Write a reviewed set's `turn-angular-reference.json` from its bound turn-role source samples."""
import argparse
import json
import os
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from kimodo_pipeline.turn_reference import build  # noqa: E402


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--set', type=Path, required=True, help='Published reviewed set.json')
    parser.add_argument('--output', type=Path, help='Defaults to turn-angular-reference.json beside the set')
    args = parser.parse_args()
    output = (args.output or args.set.parent / 'turn-angular-reference.json').resolve()
    data = build(args.set)
    fd, name = tempfile.mkstemp(dir=output.parent, prefix='.turn-reference-', suffix='.json')
    try:
        with os.fdopen(fd, 'w') as stream:
            json.dump(data, stream, indent=2)
            stream.write('\n')
        os.replace(name, output)
    finally:
        Path(name).unlink(missing_ok=True)
    print(f'Wrote {output}')


if __name__ == '__main__':
    main()
