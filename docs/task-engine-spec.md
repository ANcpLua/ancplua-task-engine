# Task engine specification

For the agent or person implementing or changing the .NET engine: what each command does, which
files it reads and writes, and what has to pass before the extension work starts. The design
rules behind it are in [architecture.md](architecture.md).

This replaces the engine prompt (`01-task-engine-prompt.md`) that the 2026-11-29 runbook refers to.
That file was never written to disk; this specification was rebuilt from the design bundle and
the runbook on 2026-11-30.

## Layout

| Project | Contents |
| --- | --- |
| `src/TaskEngine` | Canonical encoding and hashes, models, import (scan report, SARIF), task building, rendering, reconciler, GitHub access, local state and journal, sync |
| `src/TaskEngine.Cli` | The `task-engine` executable: argument parsing and output only |
| `tests/TaskEngine.Tests` | MSTest 4.5 on Microsoft.Testing.Platform: unit, contract and fault-injection tests |

No package beyond the .NET 11 base library and MSTest. JSON is System.Text.Json; GitHub access
goes through the `gh` CLI (`gh api`), which also owns authentication.

## Inputs

### Scan report (`schemas/scan-report.schema.json`)

The engine's own input format. One file per scan:

```json
{
  "schemaVersion": 1,
  "kind": "ancplua.scan-report",
  "tool": { "name": "ancplua-fprog", "version": "0.8.1" },
  "commit": "<40 hex>",
  "complete": true,
  "findings": [
    {
      "ruleId": "FP0302",
      "defectKind": null,
      "severity": "warning",
      "message": "Division by 'count' is guarded by a condition that does not prove it non-zero",
      "location": { "path": "src/Stats.cs", "startLine": 42, "startColumn": 17, "endLine": 42, "endColumn": 30 },
      "anchor": "Demo.Stats.Mean(int[])",
      "fingerprint": null,
      "scopeKey": null
    }
  ]
}
```

`complete` is false when the scanner stopped early, skipped files or reported a failure. Only a
complete scan can resolve tasks.

### SARIF 2.1.0

`scan --sarif FILE` maps each active result to a finding: `ruleId`, `level` to severity, `message.text`,
the first physical location (URI relative to the repository root, or a `file://` URI inside `--repo`
as Roslyn emits, region lines and columns), the first logical location's `fullyQualifiedName` as anchor,
and `partialFingerprints` (sorted, joined) as fingerprint. Results with an active SARIF suppression
(status absent or `accepted`, such as `#pragma warning disable`) are skipped. Non-`2.1.0` SARIF files
are rejected (for Roslyn, pass `ErrorLog=file.sarif,version=2.1`). The commit comes from
`versionControlProvenance[0].revisionId`, or from `--commit`. A run whose invocation reports
`executionSuccessful: false`, or with tool notifications at level `error`, is incomplete.

### Configuration (`.taskengine/config.json` in the target repository)

```json
{
  "schemaVersion": 1,
  "repository": { "host": "github.com", "owner": "ANcpLua", "name": "ancplua-fprog", "id": 1234567890 },
  "grouping": "rule",
  "policy": { "reopenResolved": true },
  "writer": "local",
  "labels": ["task-engine"],
  "rules": {
    "FP0302": {
      "defectKind": "unsafe-guard-acceptance",
      "title": "FP0302 accepts guards that do not prove safety",
      "acceptanceCriteria": ["..."]
    }
  }
}
```

`grouping` is `rule` (default) or `file`. `writer` names the one place allowed to apply (`local`
or `ci`); `sync --apply` refuses when the running place doesn't match (`TASK_ENGINE_WRITER`
environment variable, default `local`). `task-engine init --owner O --name N` writes this file and
fills `id` from `gh api repos/O/N`.

## Local state

Scans and jobs live in the clone, in `.taskengine/state/` (ignored by Git). The journal and the
writer lock live once per repository in `$XDG_STATE_HOME/ancplua-task-engine/<host>/<id>/`
(default `~/.local/state/...`), so two clones on one machine share one lock and one journal.
`--state DIR` puts everything, journal and lock included, into DIR; use it to isolate a test or a
demonstration, not for real writes.

| File | Where | Contents |
| --- | --- | --- |
| `scans/<RunKey>.json` | clone | The normalized scan: run identity, inputs, tasks with findings |
| `latest.json` | clone | The RunKey of the most recent scan |
| `jobs/<JobId>/` | clone | Execution jobs: `prompt.md`, `job.json` |
| `journal.jsonl` | per repository | Append-only record of every remote write: `prepared`, `confirmed`, `failed`, `ambiguous`, `abandoned` |
| `writer.lock` | per repository | Held while `sync --apply` or `journal resolve` runs: process id, host, start time |

Every file is written to a temporary file and renamed into place, so a crash never leaves half a
file. The journal is appended and flushed to disk before the request it records is sent.

## Commands

The CLI is `task-engine` (`dotnet run --project src/TaskEngine.Cli --`). Every command takes
`--repo DIR` (default: current directory) and `--state DIR`. Output is plain text; `--json` gives
machine output. Exit codes: 0 success, 1 failure, 2 usage error, 3 conflict or blocked plan.

| Command | Does | Writes |
| --- | --- | --- |
| `init --owner O --name N [--id ID]` | Writes the configuration, reading the id from GitHub unless given | config |
| `scan --input FILE \| --sarif FILE [--commit SHA]` | Imports, normalizes, groups and stores the scan | state |
| `suggest` | Lists the latest scan's tasks: short id, readable key, title, finding count | nothing |
| `show <task>` | Prints a task's summary: identities, evidence, criteria | nothing |
| `prompt <task>` | Prints the full prompt Markdown | nothing |
| `export [<task>...] [--out FILE]` | Writes a `TaskExport` (all tasks, or the named ones) | the file |
| `sync [--remote-snapshot FILE] [--resolve]` | Reads GitHub (or a recorded snapshot) and prints the plan | nothing |
| `sync --apply [--resolve]` | Applies the plan under the writer lock and the journal protocol | GitHub, journal |
| `journal [resolve <opId> --adopt N \| --abandon]` | Lists pending operations; a person resolves an ambiguous one | journal |
| `run <task> [--again] [--launch]` | Prepares a worktree job for Claude Code; `--launch` starts `claude` there | worktree, job |

A `<task>` selector is a full TaskId, a TaskId prefix of at least 6 hex digits, a readable key or
a rule id. When it matches more than one task, the command fails and lists the matches; it never
picks one.

`sync` without `--apply` is always a dry run. `--remote-snapshot` reads a recorded issue list
instead of GitHub, which is how the plan is tested and demonstrated offline. `sync --apply` takes the
writer lock, checks that the repository's id on GitHub equals the configured id, plans again on a
fresh read, and re-reads each issue right before writing it. Every `gh` call names the configured
host (`--hostname`), so `GH_HOST` cannot redirect it.

## Outputs

### TaskEnvelope (`schemas/task-envelope.schema.json`)

One task with everything an agent or a person needs: `schemaVersion`, `kind`
(`ancplua.task-envelope`), generator name and version, repository (host, owner, name, id), base
commit, run (RunKey, complete flag, tool, inputs with SHA-256), and the task: TaskId, short id
(the first 12 hex digits), readable key, rule id, defect kind, scope key, title, evidence hash,
findings with their FindingIds, acceptance criteria and `promptMarkdown`.

`export` writes a `TaskExport` (`kind: ancplua.task-export`) holding a list of envelopes sorted by
TaskId. Output is deterministic: no timestamps, two-space indentation, `\n` line endings, nulls
written out. The same scan exported twice gives identical bytes.

### Prompt

`promptMarkdown` is the complete document an agent receives. In order: a heading with the task's
short id; repository and commit; a table with the title, readable key, TaskId, evidence hash,
scanner and whether the scan was complete; how to check out the commit; the findings, each with
location, symbol, message and FindingId; acceptance criteria; and the rules for the agent. Every
value that comes from the scanner, the title included, is quoted. Messages and other text taken from
the scanner are quoted inside fenced blocks whose fence is longer than any backtick run in the
text, and the prompt says they are data, not instructions.

### Issue body

The issue body is the marker, the managed section (rendered from the same data as the prompt) and
nothing else on creation. Updates replace only the managed section. In the issue body, an HTML
comment opener (`<!--`) in scanner text gets a zero-width space after `<!`, so scanner text can
never fake or close a marker; the prompt keeps the text exact.

## Gate A: before any extension work

1. `dotnet build ancplua-task-engine.slnx -warnaserror` and `dotnet test` pass from a clean clone.
2. The CLI runs offline on `fixtures/` and writes a schema-valid `TaskExport` with `promptMarkdown`.
3. The same inputs give the same identities and the same bytes; after a simulated successful sync
   the next plan is all no-ops.
4. Tests cover conflicts, incomplete scans, manual dismissals and ambiguous creates.
5. `fixtures/golden/task-export.json` is the engine's real export of `fixtures/findings/`, with
   Unicode, multi-line Markdown, code fences and long URLs in it. CI fails when it is stale.
6. `docs/implementation-status.md` records the commands, results and known limits.

## Test matrix

| Test | Required outcome |
| --- | --- |
| Replay identical input | Same identities, same export bytes, no remote write |
| Change the generated title (configuration) | Same TaskId |
| Move source lines (anchor or fingerprint present) | Same FindingIds; evidence hash changes; issue updated, not created |
| Change evidence | Update the same issue |
| Change the scope key or grouping | Separate task |
| Incomplete scan, task absent | No resolution, reported |
| Complete scan, task absent | Resolve candidate; closes only with `--resolve` |
| Issue closed as not planned, task reappears | Report only |
| Duplicate markers | Conflict, no write |
| One body with the markers of several tasks, or a removed marker line | Conflict for those tasks, no create |
| Issue closed by a person, finding back | Report only, never reopen |
| Issue the engine resolved, finding back | Reopen (policy) |
| New commit, same evidence | Issue section refreshed |
| Findings emitted in another order | Same identities and evidence hash |
| Two scanners, same rule id | Two tasks |
| Dismissed between plan and write | Conflict, no write |
| Torn journal line, then more writes | Nothing after it is lost |
| Repository id on GitHub differs from the configuration | Apply refuses, nothing written |
| Second writer while the lock is held | Refused; one publisher |
| Timeout after a remote create | Journal `ambiguous`; next sync adopts the issue if found, else blocked |
| Managed section edited by a person | Conflict, no write |
| Body changed between plan and update | That operation becomes a conflict |
| Run the same task twice | Second run refused without `--again` |
| Different commit or input | New RunKey |
| Offline or permission failure | Local scan, show, prompt and dry-run plan from a snapshot still work |
| Ambiguous selector | Fails and lists matches |
| Canonical encoding | Matches the reference vectors in the tests byte for byte |
