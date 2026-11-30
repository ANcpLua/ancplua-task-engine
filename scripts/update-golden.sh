#!/bin/sh
# Regenerates fixtures/golden/task-export.json from fixtures/findings with the engine itself.
# The test GoldenExportTests fails when the committed file differs from what the engine exports,
# so run this after a change that is meant to change the export, and review the diff.
set -eu
cd "$(dirname "$0")/.."
state=$(mktemp -d)
trap 'rm -rf "$state"' EXIT
dotnet build src/TaskEngine.Cli/TaskEngine.Cli.csproj -warnaserror --nologo -v quiet >/dev/null
engine() { dotnet src/TaskEngine.Cli/bin/Debug/net11.0/task-engine.dll "$@" --repo fixtures/repo --state "$state"; }
engine scan --input fixtures/findings/fixture.scan.json >/dev/null
engine export --out fixtures/golden/task-export.json
