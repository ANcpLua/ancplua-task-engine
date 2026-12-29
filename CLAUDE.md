# ancplua-task-engine

Chrome Manifest V3 extension + small local Bun helper that renders up to three open repository
suggestion cards directly beneath the `claude.ai` new-chat composer (`/` and `/new`), with
**Full context**, **Copy**, **Insert**, and **Refresh**.

## Scope: Claude and Chrome only

Supports `claude.ai` in Google Chrome only. No other AI providers, no other browsers, no LLM API
keys, no issue-reconciliation engine, and no settings dashboard.

## Layout

| Path | What |
| --- | --- |
| `helper/src/types.ts` | Shared contract (`SuggestionCard`, `SuggestionsResponse`, raw inputs) |
| `helper/src/agents-radius.ts` | Resolves the repositories: `TASK_ENGINE_REPOS`, else `## Working radius` in the file named by `TASK_ENGINE_AGENTS_MD`, else the signed-in `gh` user's ten most recently pushed ones |
| `helper/src/sarif.ts` | Pure SARIF v2.1 parser + read-only local `.sarif` scanner (never runs a build) |
| `helper/src/rank.ts` | Pure filtering, `(repo, ruleId)` grouping, deterministic top-3 ranking, and blockquoted prompt builder |
| `helper/src/github.ts` | Thin `gh api` reader (default-branch active-workflow CI runs + open non-PR non-dashboard issues) |
| `helper/src/collect.ts`, `server.ts`, `cli.ts` | Collection pipeline, loopback HTTP server (`127.0.0.1:47831`), and one-shot CLI |
| `extension/src/composer.ts` | Unique composer lookup, anchor finder, and safe readback insert (FNV-1a consent, never submits) |
| `extension/src/handoff.ts` | URL classifiers (`isNewChatUrl`, `isChatUrl`, `isSafeHttpUrl`), clipboard copy fallback, and user status strings |
| `extension/src/cards-ui.ts` | Pure DOM renderer (`createElement` + `textContent`, zero `innerHTML`) shared by inline Shadow DOM and fallback side panel |
| `extension/src/content.ts` | Mounts/re-mounts single `#ancplua-task-engine-root` on `claude.ai` new chats (`/` and `/new`), removes on any non-new-chat route, and handles `insert-prompt` messages from the side panel |
| `extension/src/background.ts` | MV3 service worker bridging `http://127.0.0.1:47831/suggestions` + tab URL updates |
| `extension/src/sidepanel.*` | Fallback toolbar side panel so Copy works even when inline placement is skipped |
| `extension/tests/e2e/` | Playwright Chromium E2E tests routing `claude.ai` and `127.0.0.1:47831` to isolated test fixtures |
| `tools/store-publish/` | Chrome Web Store listing lint, version check, README table sync, and release upload CLI |

## Invariants

1. **Never auto-submits.** Existing text in the composer requires explicit confirmation bound to an
   FNV-1a fingerprint before replacing.
2. **Every card has a real source link and observed timestamp.** Zero filler cards.
3. **Empty vs. error are distinct.** Unreachable helper, network errors, or GitHub rate limits render
   *"Could not check repositories"*, never *"Nothing open"*.
4. **Graceful fallback.** When 0 or >1 composers match, `claude.ai` stays completely untouched and
   Copy remains available in the side panel.
5. **Untrusted external text.** Render strictly via `textContent`; frame verbatim in prompts as
   Markdown blockquotes (`> ...`) labelled as untrusted data.
6. **Zero secrets in repo or extension.** GitHub auth stays in the local `gh` CLI. Public repo: keep
   test data, fixtures, and screenshots free of private repo names, personal paths, or chat titles.
7. **Nothing is stored (Alexander, 2026-12-28).** Removed cards and the cards behind them live in the memory
   of the open tab, never in browser storage, a file, or the helper. The helper only keeps its last answer in
   memory for 60 seconds. A stored list would reveal which repositories and issues someone has, stored issue
   text could keep something harmful, and a changed list could hide an important issue. No `storage`
   permission. `extension/tests/unit/no-storage.test.ts` checks it.

## Gates

Run before pushing to `main` (`.github/workflows/ci.yml` runs the same checks on Linux):

```sh
bun install --frozen-lockfile
bun run check
bunx --bun store-publish version
bunx --bun store-publish lint
bunx --bun store-publish readme --check
bun run test:e2e
```

First-time Playwright Chromium install: `cd extension && bunx --bun playwright install chromium`.
CI puts a failing `node` shim first on `PATH` (`.github/workflows/ci.yml`, `.github/workflows/release.yml`), so invoke tools with `bun` / `bunx --bun` and keep the Bun version pin synced between `package.json` (`packageManager`) and `mise.toml`.

## Live `claude.ai` check

Automated tests use local claude-shaped fixtures (`extension/tests/e2e/fixtures/`). Any change to
composer discovery, anchor placement or Insert (`extension/src/composer.ts`, `extension/src/content.ts`) is
labelled *"unverified on real claude.ai"* until loaded unpacked in Chrome against `https://claude.ai/new`.

A red Insert notice on 2026-12-27 was fixed from a screenshot and passed every fixture, but its other
cause, the page drawing pasted text only after the event, stayed until it was measured on the real page
a day later. So call a bug seen on `claude.ai` fixed only after repeating the same click there.
