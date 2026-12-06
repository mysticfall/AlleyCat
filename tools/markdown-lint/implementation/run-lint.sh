#!/usr/bin/env bash
# Shared implementation for the lint commands. Usage: run-lint.sh --all | run-lint.sh <file>...
set -euo pipefail

IMPLEMENTATION_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOL_ROOT="$(cd "$IMPLEMENTATION_DIR/.." && pwd)"
REPO_ROOT="$(cd "$TOOL_ROOT/../.." && pwd)"
LINTER="$TOOL_ROOT/node_modules/.bin/markdownlint-cli2"

if ! command -v node >/dev/null 2>&1 || [[ ! -x "$LINTER" ]]; then
  echo "markdown-lint is not installed; run: npm ci --prefix tools/markdown-lint" >&2
  exit 2
fi

mapfile -t files < <(node "$IMPLEMENTATION_DIR/coverage.cjs" "$@")

if [[ ${#files[@]} -eq 0 ]]; then
  echo "markdown-lint: no covered Markdown files to lint."
  exit 0
fi

# A leading ':' makes markdownlint-cli2 treat each argument as a literal path rather than a glob.
cd "$REPO_ROOT"
status=0
"$LINTER" --config "$TOOL_ROOT/.markdownlint-cli2.jsonc" "${files[@]/#/:}" || status=$?

if [[ $status -eq 0 ]]; then
  echo "markdown-lint: ${#files[@]} file(s) passed."
else
  echo "markdown-lint: failed; fix the issues above (see tools/markdown-lint/README.md)." >&2
fi
exit "$status"
