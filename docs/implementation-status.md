# Implementation status

What is built and verified, with the commands that verified it. Update this file with every phase;
write what was not verified as plainly as what was.

Last updated: 2026-12-11, engine 0.1.0, extension 0.1.0.

## Phases

| Phase | State | Evidence |
| --- | --- | --- |
| 1. Engine and reconciliation | Done, Gate A met | 61 MSTest tests (`dotnet build -warnaserror`, 0 warnings); offline CLI run on `fixtures/`; live read-only sync against a public repository |
| 2. Discovery sources | Partly: SARIF 2.1.0 (incl. Roslyn `<ErrorLog>...,version=2.1</ErrorLog>`) and the engine's scan report import | Import tests (`file://` URI relativization, active suppressions skipped, SARIF 1.0 rejected); live Roslyn 5.12.0 + `ANcpLua.Analyzers` 3.0.0 SARIF 2.1.0 roundtrip on 2026-12-04 (3 raw results -> 2 active tasks `AL1000`/`AL1309`, `#pragma`-suppressed `AL1000` skipped) |
| 3. Claude Code execution | Built: `run` prepares a worktree job; `--launch` starts `claude` | Job identity, worktree and `--launch` (cwd, prompt argument, exit-code forwarding, duplicate refusal) tested with a real Git repository and a stand-in POSIX executable (`CommandLineTests`) |
| 4. Chrome side panel | Built and tested against local claude.ai-shaped pages | 20 unit and 13 Playwright tests in Chromium; package built and checked |
| Release to the Chrome Web Store | 0.1.0 released on GitHub and submitted to the store on 2026-11-30; pending review | Release run 46350092139; store API status `PENDING_REVIEW` for 0.1.0; `docs/release.md` |

## Gate A (docs/task-engine-spec.md)

| Requirement | Result, 2026-11-30 |
| --- | --- |
| Clean build and tests | `dotnet build ancplua-task-engine.slnx -warnaserror`: succeeded, 0 warnings. `dotnet test --solution ancplua-task-engine.slnx`: 57 passed, 0 failed |
| Offline CLI on fixtures, schema-valid export with `promptMarkdown` | `scan`, `suggest`, `show`, `prompt`, `export` and `sync --remote-snapshot` ran offline on `fixtures/`. The export validates against `schemas/task-export.schema.json` (ajv, strict mode, in `extension/tests/unit/envelope.test.ts`) |
| Same inputs, same identities and bytes; second sync a no-op | Tests `Replaying_the_same_input_gives_the_same_identities_and_bytes` and `After_a_successful_sync_the_next_plan_is_all_no_ops` |
| Conflicts, incomplete scans, dismissals, ambiguous creates | `ReconcilerTests` and `SyncApplierTests` (duplicate markers, several markers in one body, removed marker line, edited section, edit or dismissal between plan and write, incomplete and complete scans, issues closed by a person or by the engine, timeout before and after a create, rejected create, writer lock, torn journal line followed by more writes) |
| Golden export with Unicode, multi-line Markdown, code fences, long URLs | `fixtures/golden/task-export.json`, produced by `scripts/update-golden.sh`; `The_committed_golden_export_is_what_the_engine_exports_now` fails when it is stale |
| Canonical encoding vectors | Two reference vectors whose SHA-256 was computed independently with Python's hashlib |

Deliberate faults were injected on 2026-11-30 to check that the tests catch them: a stale golden
file failed the golden test; disabling the pending-create guard failed 3 tests; reopening issues a
person closed failed `An_issue_a_person_closed_is_never_reopened_whatever_its_close_reason`;
dropping the journal's fresh-line guard failed `A_torn_journal_line_loses_nothing_that_is_appended_after_it`.
All were reverted.

## Independent review, 2026-11-30

A separate reviewer read the whole tree before the first commit and reported 17 defects plus
nitpicks. Fixed, each with a test:

- A body with several task markers, or with its marker line removed, no longer leads to a duplicate
  issue; it is a conflict.
- Only issues the engine resolved are reopened; an issue a person closed, for any reason, is not.
- The check before each write covers state, state reason and labels, and a dismissal made after the
  plan wins.
- A torn journal line can no longer swallow the next entry.
- The scanner's name is part of the TaskId, so two scanners with the same rule id cannot touch each
  other's issues.
- The issue section is refreshed when anything it shows changes (a new commit, criteria), not only
  the evidence.
- Findings get the same identities whatever order the scanner emits them in.
- Issue pages are read oldest first and deduplicated; every `gh` call names the configured host;
  apply checks the repository id on GitHub; the timeout covers sending the request body.
- Journal and lock live once per repository, shared by all clones; `journal resolve` takes the lock.
- The prompt quotes the scanner's title instead of using it as the heading.
- Extension: Replace goes only to the tab and the text the person agreed to; Insert goes only to the
  active Claude chat tab of the panel's window; two panels no longer overwrite each other; a changed
  prompt with the same evidence is offered as an update.
- Release workflow: builds `refs/tags/<tag>` and checks it; store credentials are in the
  `chrome-web-store` environment, limited to `v*` tags; `released`/`prereleased` events replace
  `published`, so a normal release runs once and a promoted pre-release ships.
- SARIF results without a file are reported instead of crashing; a lone carriage return no longer
  looks like a person's edit.

Accepted as is: `ReplaceSection` turns CRLF outside the section into LF (GitHub renders both the
same); the composer search is generic and refuses rather than guesses when it finds two fields.

Live check, read-only: `task-engine init --owner ANcpLua --name ancplua-fprog` read the repository
id (1439069675) through `gh`; `task-engine sync` read all pages of its issue list (23 entries, all
pull requests), dropped the pull requests and planned three creates without writing anything.

## Warnings gate

Since 2026-12-11 the engine's gate also runs `dotnet tool run ref warnings ancplua-task-engine.slnx --gate
-c Debug` (CLAUDE.md, "Warnings"), which fails on every warning or error of the build and of Rider's
inspections under the shared rule set of ANcpLua.NET.Sdk 5.1.19. Measured on this Mac on 2026-12-11 with
RefTrace 0.19.0, jb 2026.3.1 and SDK 11.0.101, in Debug, the gate's configuration:

| Run | Build warnings | Rider warnings |
| --- | --- | --- |
| The repository's own rules, before | 0 | 22 (`InconsistentNaming` 13, `InvalidXmlDocComment` 3, `RedundantExplicitArrayCreation` 3, `RedundantNameQualifier` 2, `AccessToDisposedClosure` 1) |
| With the set | 4 (`CA2016`, all four also reported by Rider) | 4 |
| With the set, after the four fixes | 0 | 0 |

The step failed on a scratch file with an unused private method and a block-scoped namespace (exit 1,
IDE0051 and CA1822 from build and Rider, `ArrangeNamespaceBody` from Rider alone); the file was not committed.

## GitHub Actions

The first CI run on `main` (commit `37832d9`, 2026-11-30) passed both jobs, Engine (.NET) and
Extension (Bun, Chromium), and uploaded the artifact `ancplua-task-engine-chrome`:
https://github.com/ANcpLua/ancplua-task-engine/actions/runs/46334331274.

The release workflow ran for `v0.1.0` (tag on `919761d`, 2026-11-30): the build job built and
tested at the tag and attached `ancplua-task-engine-chrome-0.1.0.zip` (SHA-256 `02f3dc38…356f`) and
its `.sha256`; the store job skipped with its notice because `store.config.json` named no item yet:
https://github.com/ANcpLua/ancplua-task-engine/actions/runs/46350092139. The store item
`dlfpgbenlijfjadhehphgjlhdhjgikpf` was then created in the dashboard, given that zip, and submitted
for review; `store-publish chrome status` read `PENDING_REVIEW` for version 0.1.0 with the same
credentials CI uses. The upload path of the release workflow (`store-publish chrome release`) runs
for the first time with `v0.1.1`.

## The extension, per target

There is one target, claude.ai in Google Chrome.

| Handoff | Status |
| --- | --- |
| Copy prompt | Verified in Chromium E2E: the clipboard holds the exact prompt |
| Open Claude | Verified in Chromium E2E: opens `https://claude.ai/new` (served by a local fixture) |
| Insert, rich editor with its own paste handling | Verified against a local fixture: full multi-line prompt, nothing sent |
| Insert, textarea | Verified against a local fixture: exact text, input event fired |
| Insert, plain contenteditable | Verified against a local fixture through the insertText fallback |
| Insert, existing text | Verified: asks first; Cancel keeps the text; Replace inserts, only into the agreed tab and only while the text is unchanged |
| Insert, background tab or non-chat page | Verified: refuses and copies |
| Two panels | Verified: an import in one shows in the other; edits do not overwrite each other |
| Insert, no composer or two editors | Verified: reports it and copies instead |
| Insert on the real claude.ai | **Not verified.** Needs a signed-in browser with the unpacked build; see "Next" |

Package: `extension/ancplua-task-engine-chrome-0.1.0.zip` (16.7 KB, 9 files) with its `.sha256`.
The package script sorts the entries and dates each 1980-01-01 00:00. The first release showed that
the date depended on the time zone: fflate writes the local time, so the fixed UTC instant gave 01:00
on this Mac and 00:00 on CI, and the zips differed in that field only (same file contents). Since
2026-11-30 the date is local midnight; packaging the release's sources under Europe/Vienna, UTC,
America/Los_Angeles and Asia/Tokyo gave the release's SHA-256 `02f3dc38…356f` every time.

## Known limits

- The journal is a JSON Lines file, not SQLite. It is enough for one writer per repository, which
  is the design; a shared lease across machines does not exist (`writer` in the configuration names
  the one place allowed to apply).
- `sync --apply` has been tested against an in-memory GitHub with fault injection, not against a
  real repository, because that would create real issues.
- The extension's composer detection is generic (one visible editable element). If claude.ai shows
  two editors at once, Insert copies instead.
- Store screenshots show the side panel with the fixture tasks; they contain no claude.ai page.

## Next

1. Check Insert on the real claude.ai: load `extension/dist-chrome` unpacked, open a new chat,
   import `fixtures/golden/task-export.json`, Insert, confirm the prompt is in the composer and
   unsent. Record the date and Chrome version here.
2. When the store has reviewed 0.1.0, record the result here; `store-publish chrome status` shows it.
3. Import SARIF from a full `ANcpLua` repository build (for example `ancplua-fprog`) once ready; minimal Roslyn 5.12.0 + `ANcpLua.Analyzers` 3.0.0 probe verified on 2026-12-04.
