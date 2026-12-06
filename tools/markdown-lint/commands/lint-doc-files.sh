#!/usr/bin/env bash
# Lint the given Markdown files; files outside the lint's coverage are skipped.
set -euo pipefail

COMMANDS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [[ $# -eq 0 ]]; then
  echo "Usage: $0 <file>..." >&2
  exit 2
fi

exec "$COMMANDS_DIR/../implementation/run-lint.sh" "$@"
