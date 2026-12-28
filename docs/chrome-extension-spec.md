# Chrome extension specification

Specifies the Manifest V3 Chrome extension in `extension/` and its local loopback helper in
`helper/`. Target: `claude.ai` in Google Chrome only.

## Overview

When opening a new chat on `https://claude.ai/` or `https://claude.ai/new`, the content script
locates the unique composer container and mounts a single Shadow DOM host
(`#ancplua-task-engine-root`) directly beneath it displaying up to three suggestion cards:

- Header: `Repository suggestions` and a Refresh button (`?refresh=1`).
- Each card: repository name, title (`textContent`), provenance line with observed timestamp and
  clickable external source link, and actions **Full context**, **Copy**, and **Insert**.
- **Remove** (✕) on every card: the next card moves up at once, **Undo** brings the last one back. Removed
  cards are remembered in memory while the tab is open, also across chats and Refresh, and never stored.
- Footer: what Insert reads, and that the project is independent (`DISCLOSURE` in `cards-ui.ts`).

On non-new-chat routes (`/chat/*`, `/project/*`, `/settings/*`), the inline host is removed. A
`MutationObserver` re-mounts the single host if `claude.ai` redraws its DOM, never creating
duplicates.

## Data flow and ranking

The background service worker fetches `http://127.0.0.1:47831/suggestions` from the local Bun
helper (`helper/src/server.ts`, which also serves `GET /health` and caches `ok` responses for 60s
unless `?refresh=1` is passed), keeping all GitHub credentials inside the local `gh` CLI:

1. Latest completed non-PR run of an active workflow (`state === "active"`) on the default branch
   that failed (`failure`, `timed_out`, `action_required`). Recovered workflows, PR failures,
   cancelled runs, and deleted or disabled workflows produce no card.
2. Open GitHub issues on non-archived repositories, excluding pull requests and Renovate's
   `Dependency Dashboard`.
3. Existing local SARIF v2.1 warnings/errors on disk (never triggers a build), grouped by
   `(repo, ruleId)` (`N cases`). Unreadable or malformed `.sarif` files are skipped so GitHub
   results remain intact.

Candidates are ordered deterministically (category → newest `observedAt` → case count → repo → id)
into the first 3 (`cards`) and up to 27 behind them (`next`), so a removed card is replaced without a
request. The content script loads them once on any `claude.ai` page, and again when a new chat opens after
more than five minutes. Repo-list loading failures, GitHub fetch/rate-limit errors, or an
unreachable helper return `status: "error"` (HTTP 503 when served by the helper) and render
*"Could not check repositories"*, distinct from *"Nothing open right now"*.

## Safe handoff

- **Copy:** writes the full blockquoted prompt to the clipboard.
- **Insert:** locates the unique visible editable composer (`textarea` or `contenteditable`), checks
  for existing text, requests explicit inline consent bound to an FNV-1a fingerprint if non-empty,
  inserts via native setter or synthetic paste (`insertText` fallback), and verifies normalized
  readback. Never presses Enter, clicks Send, or submits a form.
- **Windows over the page:** text fields in dialogs, popovers and search are never the composer. While
  such a window is open, mounted cards stay under the composer.
- **Placement fallback:** if 0 or >1 composers are found, nothing is injected into `claude.ai`, and
  the toolbar side panel displays the same cards so **Copy** and **Full context** keep working.

## Permissions

| Permission | Reason |
| --- | --- |
| `sidePanel` | Fallback panel when inline placement is unavailable or clicked from another tab |
| Host `https://claude.ai/*` | Mount inline cards on new chats and run safe Insert into the composer |
| Host `http://127.0.0.1:47831/*` | Background worker fetches suggestion JSON from the local loopback helper |

No `storage`, no `scripting`, no `tabs`, no remote code, no analytics.
