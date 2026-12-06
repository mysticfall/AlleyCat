#!/usr/bin/env bash
# Lint every covered Markdown file in the repository.
set -euo pipefail

COMMANDS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

exec "$COMMANDS_DIR/../implementation/run-lint.sh" --all
