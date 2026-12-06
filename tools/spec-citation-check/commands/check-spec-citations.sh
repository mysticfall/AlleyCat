#!/usr/bin/env bash
# Check every covered file in the repository for retired specification citations.
set -euo pipefail

COMMANDS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TOOL_ROOT="$(cd "$COMMANDS_DIR/.." && pwd)"

exec python3 "$TOOL_ROOT/implementation/spec_citation_check.py" --all
