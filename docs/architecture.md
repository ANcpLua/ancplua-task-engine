# Architecture

For anyone changing the engine or the extension: what the parts are, which rules keep task
identities stable and GitHub free of duplicates, and why. The commands and gates are in
[task-engine-spec.md](task-engine-spec.md); the extension is in
[chrome-extension-spec.md](chrome-extension-spec.md).

Status: design v0.2, 2026-11-30. It consolidates the design bundle of 2026-11-29 (v0.1) and the
build runbook of the same day, minus everything that targeted vendors other than Anthropic. The
owner limited the project to Claude and Chrome on 2026-11-30.

## 1. The problem it solves

A short task suggestion with a hover preview shows a title and a little context, but not the full
input an agent receives. That input can't be inspected, reviewed or reproduced. This project
replaces that with a task document that a person can read in full before anything runs. It is built
from versioned inputs at a pinned commit. It is published as Markdown (the prompt) and JSON (the
`TaskEnvelope`), and GitHub Issues keep it as a record.

Non-goals: no private web endpoints, no reading or scraping of claude.ai, no dependency on a page's
DOM for the core workflow, no automatic submission of prompts.

![Context contract](assets/05-context-contract.svg)

## 2. Parts and boundaries

![System architecture](assets/01-system-architecture.svg)

| Part | Responsibility |
| --- | --- |
| Collect | Read a scan report (normalized JSON or SARIF 2.1.0) for a pinned commit. Record the tool, its version, the input files' hashes and whether the scan completed. |
| Discover | Normalize findings and group them into tasks by rule. Proposals are untrusted and carry evidence references. |
| Reconcile | Compare the desired tasks with the observed GitHub Issues and the local journal. Produce an explicit, reviewable plan. Pure and deterministic. |
| Publish | Apply the plan from one writer per repository, journal every remote write first, re-read before each update, verify after. |
| Render | Produce the full prompt Markdown and the `TaskEnvelope` JSON without any UI. |
| Execute | Optional: prepare a Git worktree at the pinned commit and start Claude Code there with the full prompt, after a person asks for it. |
| Side panel | The Chrome extension imports exported `TaskEnvelope` files and helps a person hand the full prompt to claude.ai. |

Repository content, analyzer output, issue text and model output are untrusted. The engine never
executes instructions found in them, and the prompt marks them as quoted data. Collecting needs
read access only; publishing and execution need separately granted access. A Git worktree
separates working copies but is not a sandbox.

## 3. Identity

A task is not its title or a commit. Identities are SHA-256 hashes, written as 64 lowercase hex
digits, over a canonical encoding of a JSON array whose first element names the kind and version:

```text
TaskId       = sha256(["task:v1", repositoryStableId, scanner, ruleId, defectKind, scopeKey])
FindingId    = sha256(["finding:v1", ruleId, defectKind, path, anchor, fingerprint, message,
                       position, occurrence])
EvidenceHash = sha256(["evidence:v1", [[FindingId, severity, message, path, startLine,
                       startColumn, endLine, endColumn, anchor, fingerprint], ...]])
RunKey       = sha256(["run:v1", repositoryStableId, commit, inputManifestHash,
                       "<tool>@<version>", configurationHash])
```

Canonical encoding: UTF-8 JSON without insignificant whitespace; object keys sorted by ordinal
UTF-16 code unit order; strings escaped only where JSON requires it (`"`, `\`, and control
characters below U+0020 as lowercase `\u00xx`); integers only, no floating point; `null` for a
missing value. A change to any of this, or to the fields of an identity, gets a new version prefix
(`task:v2`) and a migration. It never changes silently.

- `repositoryStableId` is `github.com/<numeric repository id>`, so a rename keeps every task.
- `scanner` is the scan's tool name (without its version): two scanners that report the same rule
  id own two tasks, so neither can update or resolve the other's issue.
  `task-engine init` reads the id from GitHub once and writes it to `.taskengine/config.json`.
- `defectKind` defaults to the rule id; the configuration can name it per rule.
- `scopeKey` separates unrelated defects under one rule. The default policy groups everything a
  rule reports in one repository into one task (scope key empty). The configuration can group by
  file instead, and a finding may carry its own scope key.
- `anchor` is the scanner's symbol (a fully qualified name) and `fingerprint` its stable
  fingerprint, each `null` when the scanner has none. With either present, `position` is `null`,
  so moving code keeps the finding's identity; without both, `position` is `[startLine,
  startColumn]`, the only way left to tell two findings apart. `occurrence` counts otherwise
  identical findings in location order (0 for the first). Line numbers always change the evidence
  hash, because the issue shows them.
- The evidence entries are sorted by FindingId. `inputManifestHash` is
  `sha256(["inputs:v1", [[file name, file SHA-256], ...]])` sorted by name, and `configurationHash`
  is `sha256(["config:v1", <the configuration file in canonical form>])`.
- The evidence hash covers the findings. The issue is refreshed whenever its rendered section
  would change (new evidence, a new commit, a scan that became incomplete, other criteria), which the
  section's content hash in the begin marker detects.
- The readable key `<repository name>/<rule id>/<defect kind>` (plus `/<scope key>` when set)
  is for people. It is not an identity.

## 4. Reconciliation

![Reconciliation](assets/02-idempotent-reconciliation.svg)

A managed issue carries a machine marker and a bounded generated section. Everything outside the
section, and the labels, assignees and milestone, belong to people and are never changed:

```html
<!-- task-engine:v1 task-id: <TaskId> tool: <scanner name> -->
<!-- task-engine:managed:begin evidence: <EvidenceHash> content: <sha256 of the section> -->
... generated evidence and task contract ...
<!-- task-engine:managed:end -->
```

Read all open and closed issues, oldest first, with pagination; drop pull requests (the REST issue
list returns both) and keep an issue that shifted onto two pages once. Index issues by exact marker,
never by title. A body with the markers of several tasks, or with a task's "Task id" row but no
marker line (a person removed it), blocks those tasks: a conflict, never a new create. Then decide
per task:

| Observed | Desired | Plan |
| --- | --- | --- |
| No issue, no pending create | Active | Create, once, under the writer lock |
| No issue, pending create in the journal | Any | Blocked: reconcile the pending create first |
| Open, section current | Active | No-op |
| Open, section would change | Active | Update the managed section |
| Open, managed section edited by a person (content hash differs) | Any | Conflict, no write |
| Two or more issues with the same marker | Any | Conflict, no write, never delete |
| Open, same scanner | Absent from a complete scan | Resolve candidate; closes only with `--resolve` |
| Open, same scanner | Absent from a failed, partial or ambiguous scan | No-op, reported |
| Any, other scanner | Absent | Not this scan's business: nothing planned |
| Closed by the engine (the journal records the resolve) | Active again | Reopen when the policy allows (default: yes) |
| Closed by a person, any reason | Active again | Report only, never reopen |
| Closed as not planned, or labeled `task-engine:dismissed` | Active again | Report only, never reopen or recreate |

The GitHub Issues API has no idempotency key for creation, and a local journal cannot make a
remote create exactly-once across machines. So:

- One authorized writer per repository: the journal and the lock file live once per repository in
  the user's state directory (`~/.local/state/ancplua-task-engine/<host>/<id>/`), so every clone on
  a machine shares them; across machines, the configuration names the one writer (a person's Mac or
  one CI job). Before applying, the engine checks that the repository's numeric id on GitHub is the
  configured one.
- Every write is journaled as `prepared` before the request. The journal then records `confirmed`
  with the issue number, `failed` for a definite rejection, or `ambiguous` for a timeout, a lost
  connection or a server error.
- A `prepared` or `ambiguous` create is reconciled at the next sync by looking for its marker. If
  the issue exists, the journal adopts it. Otherwise the create stays pending until a person
  retries or abandons it (`task-engine journal resolve`). A blind second create is never sent.
- Before each write the issue is read again. If its body, state, state reason or labels changed
  since the plan, or a person dismissed it meanwhile, that operation becomes a conflict. The journal
  and the remote write are not one transaction; the protocol above covers the gap. A crash can tear
  the journal's last line; the next append starts on a fresh line and readers skip a torn line,
  which never describes a sent request.

## 5. Execution with Claude Code

`task-engine run <task>` prepares one execution job. The job's identity is
`sha256(["job:v1", TaskId, EvidenceHash, commit])`, so running the same task again on the same
evidence refuses unless the person passes `--again`. The job gets a Git worktree at the pinned
commit and the full prompt as a file. With `--launch` the engine starts `claude` in that worktree
with the prompt. Claude Code works there; a person reviews the result before any pull request.

## 6. The extension

![Extension architecture](assets/07-extension-architecture.svg)

The extension is a Chrome side panel. It imports exported `TaskEnvelope` JSON files, keeps them in
`chrome.storage.local` and shows the repository, title, evidence, acceptance criteria and the full
prompt. A person can edit a draft of the prompt without touching the imported envelope. Handoff
always works through copy and "open claude.ai"; inserting into the claude.ai composer is a
separate, user-triggered step with a readback check. Details in
[chrome-extension-spec.md](chrome-extension-spec.md).

## 7. Delivery

![Delivery roadmap](assets/04-delivery-roadmap.svg)

1. Engine: fixtures, import, identity, pure reconciler, read-only GitHub listing, guarded apply,
   prompt and export (Gate A).
2. Discovery sources beyond fixtures: SARIF from the owner's analyzers and test runs.
3. Claude Code execution in worktrees.
4. Chrome side panel for claude.ai, released to the Chrome Web Store from a GitHub release.

![Release pipeline](assets/08-release-pipeline.svg)

## Diagrams

The SVGs in `assets/` are generated from `scripts/render-diagrams.ts` (`bun run diagrams`); the
Mermaid files in `diagrams/` are their editable text form. Change the script, not the SVG.

![GitHub boundaries](assets/06-github-adapters.svg)
![CLI](assets/03-cli-preview.svg)
