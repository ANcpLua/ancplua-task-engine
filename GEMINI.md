# ancplua-task-engine (for agy)

Same source of truth as [CLAUDE.md](CLAUDE.md).

- **Architecture:** Bun `1.5.0` + TypeScript `7.1.2` workspace with two runtime packages (`helper/`
  loopback server on `127.0.0.1:47831` using `gh` + existing local `.sarif` files; `extension/`
  Chrome MV3 content script + Shadow DOM 3-card widget beneath the `claude.ai` new-chat composer +
  fallback side panel) plus `tools/store-publish/` for Chrome Web Store checks and uploads.
- **Invariants:** Never auto-submits; asks FNV-1a-bound consent before replacing non-empty composer
  text; strictly `textContent` (zero `innerHTML`) and blockquoted untrusted data in prompts;
  distinct error vs. empty states; zero secrets or private repo names in repo/tests/screenshots.
- **Verification gate before pushing to `main`:**
  ```sh
  bun install --frozen-lockfile
  bun run check
  bunx --bun store-publish version
  bunx --bun store-publish lint
  bunx --bun store-publish readme --check
  bun run test:e2e
  ```
- **Docs changes:** run `crew docs-review` (Helium XHigh) before pushing.
- **Real `claude.ai`:** `agy` has no browser on this Mac; label changes touching `composer.ts` or
  `content.ts` *"unverified on real claude.ai"* until Alexander loads `extension/dist-chrome` in
  Chrome against `https://claude.ai/new`.
