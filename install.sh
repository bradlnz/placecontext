#!/usr/bin/env bash
set -euo pipefail

# A source checkout can verify and unpack the release directly, without fetching
# a second executable installer script before verification.
if [[ -n "${BASH_SOURCE[0]:-}" ]]; then
  ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
  if [[ -f "$ROOT/deploy/release/install.sh" ]]; then
    exec bash "$ROOT/deploy/release/install.sh" "$@"
  fi
fi

curl -fsSL --retry 3 --retry-delay 2 \
  https://github.com/bradlnz/placecontext/releases/latest/download/install.sh |
  bash -s -- "$@"
