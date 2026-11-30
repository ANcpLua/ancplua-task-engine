# Chrome extension specification

For the agent or person building or changing the extension in `extension/`: what it shows, how it
hands a prompt to Claude, which permissions it may hold, and how it is tested. It replaces the
extension prompt (`02-chrome-extension-prompt.md`) the 2026-11-29 runbook refers to, which was
never written to disk. The owner limited the targets to claude.ai in Google Chrome on 2026-11-30.

## What it is

A Manifest V3 extension with one side panel. The panel shows task documents that our own engine
exported (`TaskExport` or a single `TaskEnvelope`, see `schemas/`) and helps a person hand a
task's full prompt to Claude on claude.ai. It never reads suggestions, conversations or anything
else from claude.ai.

The toolbar button opens the side panel on any tab, so a task can be read next to claude.ai or
next to the repository on GitHub.

## Behavior

**Import.** The person picks one or more JSON files. Each file is validated against the schema
version the extension knows (`schemaVersion` 1). An unknown kind or version is rejected with a
message naming the field. Valid envelopes are stored in `chrome.storage.local`, keyed by TaskId:

| Already stored | Incoming | Result |
| --- | --- | --- |
| Nothing | Envelope | Stored |
| Same TaskId, same evidence hash, commit and prompt | Envelope | No-op, reported as already imported |
| Same TaskId, anything of those different | Envelope | Kept as a pending update; the person reviews and chooses "Use new" or "Keep current" |

The imported envelope is never edited. Removing a task removes its envelope and draft. Every change
is applied to the stored state as it is at that moment, and every open panel (one per window)
follows changes through `chrome.storage.onChanged`, so two panels never overwrite each other.

**Show.** The list shows each task's repository, title, short id, finding count and whether an
update is pending. The detail view shows repository and commit, the readable key, findings with
locations, acceptance criteria and the full prompt. All text is set with `textContent`; nothing
from an envelope is parsed as HTML.

**Draft.** The person can edit a copy of the prompt. The draft is stored next to the envelope and
can be reset to the engine's prompt. Adopting an update marks an existing draft as based on the
older prompt.

**Handoff.** Three actions, each started by the person:

1. *Copy prompt* writes the draft (or the engine prompt) to the clipboard.
2. *Open Claude* opens `https://claude.ai/new` in a new tab.
3. *Insert into Claude* inserts the text into the composer of the Claude chat the person is looking
   at:
   - It runs only on the active tab of the panel's window, and only when that tab is a Claude chat
     (`https://claude.ai/new`, `/chat/…` or `/project/…`). A background tab or a settings page is
     never written to.
   - It finds the composer by role, not by layout: exactly one visible, enabled editable element
     (`contenteditable` or `textarea`) inside the page's main input area. Zero or several
     candidates means "not supported here", and the text is copied instead.
   - If the composer already holds text, it asks before replacing it. The consent covers that tab
     and that text only: Replace goes to the same tab and asks again if the text changed meanwhile.
   - It inserts with a paste event (falling back to `insertText`), then reads the composer back
     and compares the text with whitespace normalized. Only a matching readback counts as
     inserted; otherwise it reports the mismatch and copies the text.
   - It never presses Enter, clicks send or submits a form. A successful insert means the text is
     in the composer, not that Claude received it.

Copy and Open work no matter how claude.ai changes its page. Insert is the part that can break,
and it fails toward copy.

## Permissions

| Permission | Why |
| --- | --- |
| `sidePanel` | The panel itself |
| `storage` | Imported envelopes and drafts, local to the browser profile |
| `scripting` | Running the insert function in the claude.ai tab when the person clicks Insert |
| Host `https://claude.ai/*` | Required by `scripting` for that tab; no other site |

No `tabs`, no `activeTab`, no other hosts, no remote code, no analytics, no network requests by the
extension. The Content Security Policy is the Manifest V3 default.

## Build and package

Bun builds the TypeScript sources into `extension/dist-chrome/` and copies the static files.
`bun run package` writes `ancplua-task-engine-chrome-<version>.zip` and its `.sha256` from that
folder, then checks that `manifest.json` is at the zip root, that every file the manifest names
is in the zip, and that nothing else is: no tests, source maps of tests, profiles or credentials.
The version lives in `extension/manifest.json` and `extension/package.json`; they must agree.

## Tests

| Layer | Runner | Covers |
| --- | --- | --- |
| Unit | `bun test` | Validation (golden export against the JSON Schema with ajv, unknown versions, missing and extra fields), import rules (new, duplicate, changed prompt, update, adopt), draft handling |
| End to end | Playwright with the built extension in Chromium | Import of the golden export through the real file input, duplicate and update flows, reload persistence, two panels in sync, long multi-line prompt fidelity on copy and insert, composer selection and readback against local claude.ai-shaped pages (rich editor, textarea, plain editor, none, two, prefilled), consent bound to tab and text, active chat tab only, no submit ever; extension page and worker errors fail the test |

The end-to-end tests follow save-media's pattern: a new temporary profile per run,
`chromium.launchPersistentContext` with the unpacked build, Playwright's own Chromium (`channel:
"chromium"`) in headless mode, failure artifacts uploaded in CI. `https://claude.ai/*` is routed
to local fixture pages, so no test contacts claude.ai and no credentials exist in CI.

A check on the real claude.ai is a manual step (`docs/implementation-status.md` records whether it
was done, with date and Chrome version): load the unpacked build, open a new chat, insert a
synthetic prompt, confirm it appears unsent in the composer.

## Store

The extension is published to the Chrome Web Store from a GitHub release; see
[release.md](release.md). The listing text is in `extension/store/listing.md` and the privacy
policy in `docs/privacy-policy.md`.
