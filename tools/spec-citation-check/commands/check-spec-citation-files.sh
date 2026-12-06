#!/usr/bin/env bash
# Check the given files for retired specification citations; files outside coverage are skipped.
set -euo pipefail

COMMANDS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOL_ROOT="$(cd "$COMMANDS_DIR/.." && pwd)"

if [[ $# -eq 0 ]]; then
  echo "usage: $0 <file>..." >&2
  exit 2
fi

exec python3 "$TOOL_ROOT/implementation/spec_citation_check.py" "$@"
