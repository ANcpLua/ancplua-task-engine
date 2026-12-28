# Daimonson

Shows up to three open repository suggestions **directly under the `claude.ai` new-chat composer**,
so you open `claude.ai`, click **Full context**, **Copy**, or **Insert**, and Claude immediately
has everything it needs to start.

No manual JSON imports. No issue manager. No LLM API keys. Claude on `claude.ai` in Chrome only.

## How it works

Two runtime Bun + TypeScript workspaces share one type contract (plus `tools/store-publish/` for
Chrome Web Store checks and uploads):

- **`helper/`** — a tiny read-only loopback server (`http://127.0.0.1:47831`) that uses your
  already-authenticated `gh` CLI (seeing your own repositories without storing any token in the
  browser) plus optional existing local `.sarif` files when `TASK_ENGINE_REPOS_DIR` is set (without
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

Install [Bun](https://bun.sh) `1.5.0+` and the [GitHub CLI](https://cli.github.com), then run:

```sh
gh auth login
git clone https://github.com/ANcpLua/ancplua-task-engine
cd ancplua-task-engine
bun install
bun run helper
```

Keep it running and open `https://claude.ai/new` with the [Chrome Web Store](https://chromewebstore.google.com/detail/ancplua-task-engine/dlfpgbenlijfjadhehphgjlhdhjgikpf)
extension installed. By default the helper inspects up to 10 active owned repositories from the 100
most recently pushed in your signed-in `gh` account (skipping forks and archived repositories). Name an
organization's repositories in `TASK_ENGINE_REPOS=owner/repo`. Run
`bun run live` to print what it sees once.

## Run the extension from source

```sh
bun run --filter @ancplua-task-engine/extension build
```

Then in Chrome (`chrome://extensions`), turn on **Developer mode**, choose **Load unpacked**, and
select `extension/dist-chrome`, then open `https://claude.ai/new`.

Optional environment variables for `helper`:
- `TASK_ENGINE_REPOS` — comma-separated `owner/repo` list (overrides automatic `gh` discovery)
- `TASK_ENGINE_OWNER` — default owner prepended to bare repo names in `TASK_ENGINE_REPOS` or `TASK_ENGINE_AGENTS_MD`
- `TASK_ENGINE_AGENTS_MD` — path to a Markdown file parsed by `parseWorkingRadius` (`helper/src/agents-radius.ts`: reads only the last `leaving <N> active: <comma/and-separated list>` sentence and optional `; plus ...` clauses inside `## Working radius`, not an arbitrary Markdown list; used only when set and `TASK_ENGINE_REPOS` is unset; bare names require `TASK_ENGINE_OWNER`)
- `TASK_ENGINE_REPOS_DIR` — directory holding local checkouts at `<TASK_ENGINE_REPOS_DIR>/<repo>` (short repo name without `owner/`), scanned read-only to depth 3 for existing `.sarif` files while skipping `.git`, `node_modules`, `bin`, `obj`, `.idea`, `.vs`, and `dist-chrome` (disabled when unset)
- `TASK_ENGINE_PORT` — server port (default `47831`; changing it also requires updating `HELPER_BASE_URL` in `extension/src/background.ts` and `host_permissions` in `extension/manifest.json`, then rebuilding the extension)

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

## Privacy

The extension works only on your device, stores nothing and sends nothing to its developer. Its use of
data follows the Chrome Web Store User Data Policy, including the Limited Use requirements. Details are
in the [privacy policy](docs/privacy-policy.md).

## Trademarks

An independent project, not affiliated with, endorsed by or sponsored by Anthropic, GitHub or Google.
Their names appear only to say what the extension works with.

## License

The source code is public, but this is not an open source license. You may use Daimonson for free,
privately and at work, and change it for yourself on your own devices. Publishing it, passing it on or
offering it as your own product needs a written yes from the author first. The full text is in
[LICENSE](LICENSE). Versions published earlier under Apache 2.0 stay under Apache 2.0.

## Who made it

Made by Alexander Nachtmann, who built it together with two AI agents: Claude, and one named Neon that
runs on Gemini. The companies behind these models have no part in this project.
