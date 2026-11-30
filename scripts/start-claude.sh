#!/bin/sh
# Checks the toolchain this repository needs, then starts Claude Code at the repository root with
# docs/claude-start-prompt.md as its first message. It changes nothing, so it is safe to run again.
#   scripts/start-claude.sh           check, then start Claude Code
#   scripts/start-claude.sh --check   check only
set -eu
cd "$(dirname "$0")/.."
missing=0

sdk=$(sed -n 's/.*"version": "\([0-9][0-9.]*\)".*/\1/p' global.json | head -n 1)
if ! dotnet --list-sdks 2>/dev/null | grep -q "^$sdk "; then
  echo "✘ .NET SDK $sdk (global.json) is not installed:"
  echo "  curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --install-dir /usr/local/share/dotnet --version $sdk --no-path"
  missing=1
fi

want=$(sed -n 's/.*"packageManager": "bun@\([0-9][0-9.]*\)".*/\1/p' package.json)
if command -v mise >/dev/null 2>&1; then have=$(mise x -- bun --version 2>/dev/null || true); else have=$(bun --version 2>/dev/null || true); fi
if [ "$have" != "$want" ]; then
  echo "✘ Bun $want (package.json, mise.toml) expected, found '${have:-none}': mise install"
  missing=1
fi

if ! command -v claude >/dev/null 2>&1; then
  echo "✘ Claude Code (claude) is not on PATH."
  missing=1
fi

gh auth status >/dev/null 2>&1 || echo "! gh is not signed in; init and sync need it: gh auth login"
[ -d node_modules ] || echo "! JavaScript dependencies are missing: bun install --frozen-lockfile"
if ! ls "$HOME/Library/Caches/ms-playwright" "$HOME/.cache/ms-playwright" 2>/dev/null | grep -q '^chromium-'; then
  echo "! Playwright's Chromium is missing for the end-to-end tests: (cd extension && bunx --bun playwright install chromium)"
fi

[ "$missing" -eq 0 ] || exit 1
if [ "${1:-}" = "--check" ]; then
  echo "✓ toolchain ready"
  exit 0
fi
exec claude "$(cat docs/claude-start-prompt.md)"
