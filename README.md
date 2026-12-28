# ancplua-task-engine

Shows up to three open repository suggestions **directly under the `claude.ai` new-chat composer**,
so you open `claude.ai`, click **Full context**, **Copy**, or **Insert**, and Claude immediately
has everything it needs to start.

No manual JSON imports. No issue manager. No LLM API keys. Claude on `claude.ai` in Chrome only.

## How it works

Two runtime Bun + TypeScript workspaces share one type contract (plus `tools/store-publish/` for
Chrome Web Store checks and uploads):

- **`helper/`** — a tiny read-only loopback server (`http://127.0.0.1:47831`) that uses your
  already-authenticated `gh` CLI (seeing private repos and getting 5,000 req/hr instead of 60/hr
  without storing any token in the browser) plus existing local `.sarif` files on disk (without
  running builds).
- **`extension/`** — a Chrome Manifest V3 extension that mounts up to three cards inside a Shadow
  DOM directly beneath the `claude.ai` new-chat composer (`/` and `/new`), with a toolbar side panel
  fallback if `claude.ai` changes its DOM.

### Ranking and safety invariants

1. **Priority order (capped at 3, deterministic):** failing latest run of an active workflow on the
   default branch → open GitHub issues (excluding PRs and Renovate's Dependency Dashboard) →
   existing local SARIF analyzer warnings/errors grouped by `(repo, ruleId)` (`N cases`). Archived
   repositories, PR-only failures, and cancelled runs are ignored.
2. **Never auto-submits:** Insert populates the composer and reads it back; if text is already in
   the composer, it asks inline confirmation (bound to an FNV-1a fingerprint of that text) before
   replacing.
3. **Untrusted text stays data:** GitHub titles/bodies render via `textContent` (zero `innerHTML`)
   and are blockquoted (`> ...`) with source link and timestamp inside the generated prompt.
4. **Error vs. empty:** unreachable helper or GitHub errors show *"Could not check repositories"*,
   never *"Nothing open"*.
5. **Graceful fallback:** if no unique composer is found, `claude.ai` stays untouched and Copy still
   works in the side panel.

## Set up the local helper

The extension shows suggestions only while this helper runs on your computer. You need
[Bun](https://bun.sh) `1.5.0` or newer and the [GitHub CLI](https://cli.github.com).

```sh
gh auth login
git clone https://github.com/ANcpLua/ancplua-task-engine
cd ancplua-task-engine
bun install
TASK_ENGINE_REPOS=your-name/repo-a,your-name/repo-b bun run helper
```

Leave it running and open `https://claude.ai/new` with the extension installed from the
[Chrome Web Store](https://chromewebstore.google.com/detail/ancplua-task-engine/dlfpgbenlijfjadhehphgjlhdhjgikpf).
`TASK_ENGINE_REPOS=... bun run live` prints once what the helper sees. In PowerShell, set the
variable first: `$env:TASK_ENGINE_REPOS = "your-name/repo-a"`.

## Run the extension from source

```sh
bun run --filter @ancplua-task-engine/extension build
```

Then in Chrome (`chrome://extensions`), turn on **Developer mode**, choose **Load unpacked**, and
select `extension/dist-chrome`, then open `https://claude.ai/new`.

Configuration environment variables for `helper`:
- `TASK_ENGINE_PORT` (default `47831`; `extension/src/background.ts` hardcodes `http://127.0.0.1:47831`
  with no runtime port setting, so changing `TASK_ENGINE_PORT` requires editing `extension/src/background.ts`
  and rebuilding the extension, or the extension reports *"Could not check repositories"*)
- `TASK_ENGINE_REPOS` (comma-separated override, e.g. `owner/repo-a,owner/repo-b`; required on
  machines without `~/.local/share/chezmoi/docs/mac/agents.md`)
- `TASK_ENGINE_OWNER` (default `ANcpLua`, prepended to repo names without `owner/`)
- `TASK_ENGINE_AGENTS_MD` (default `~/.local/share/chezmoi/docs/mac/agents.md`; `parseWorkingRadius`
  in `helper/src/agents-radius.ts` reads the `leaving <N> active: <comma/and-separated list>` sentence
  and optional `; plus ...` clause inside `## Working radius`, not an arbitrary Markdown list)
- `TASK_ENGINE_REPOS_DIR` (default `~/RiderProjects`, scanned read-only to depth 3 for existing
  `.sarif` files while skipping `.git`, `node_modules`, `bin`, `obj`, `.idea`, `.vs`, and
  `dist-chrome`; `dotfiles` always scans `~/.local/share/chezmoi`)

## Develop and verify

```sh
bun install --frozen-lockfile
bun run check           # helper + extension typecheck, unit tests, build, deterministic zip
bunx --bun store-publish version
bunx --bun store-publish lint
bunx --bun store-publish readme --check
(cd extension && bunx --bun playwright install chromium)   # once per machine
bun run test:e2e        # Playwright Chromium E2E tests against local claude-shaped fixtures
```

## Release

Publishing a GitHub release builds, tests, packages, attaches the zip, and submits it to the Chrome
Web Store via `.github/workflows/release.yml` (see [docs/release.md](docs/release.md)).

<!-- store-config:start -->
| Store | Listing | Dashboard | API docs | Credentials (GitHub Actions secrets) | Notes |
| --- | --- | --- | --- | --- | --- |
| Chrome Web Store | [dlfpgbenlijfjadhehphgjlhdhjgikpf](https://chromewebstore.google.com/detail/ancplua-task-engine/dlfpgbenlijfjadhehphgjlhdhjgikpf) | [dashboard](https://chrome.google.com/webstore/devconsole) | [docs](https://developer.chrome.com/docs/webstore/using-api) | `CWS_CLIENT_ID`, `CWS_CLIENT_SECRET`, `CWS_REFRESH_TOKEN`, `CWS_PUBLISHER_ID` | OAuth client and refresh token live in ~/.config/vitals (see keys.json); in CI they are secrets of the chrome-web-store environment |
<!-- store-config:end -->

The table is generated from `store.config.json` (`bunx --bun store-publish readme --write`).

## Trademarks

An independent project, not affiliated with, endorsed by or sponsored by Anthropic, GitHub or Google.
Their names appear only to say what the extension works with.

## License

Apache-2.0
