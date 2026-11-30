# Sources

What this project's documents rely on, with where and when it was observed. Recheck an entry before
relying on it after its date.

## Observed facts

| Fact | Source | Observed |
| --- | --- | --- |
| The Chrome Web Store API updates existing items only; item creation, listing and privacy tabs are dashboard work | `store-publish` `src/chrome.mjs` header comment (v1.6.2) | 2026-11-30 |
| `store.config.json` may list only the stores an extension uses | `store-publish` v1.7.0 (`src/config.mjs`), tagged for this project | 2026-11-30 |
| Google Chrome dropped the switches that side-load an unpacked extension; Playwright's `chromium` channel runs extensions headless | save-media `AGENTS.md`, citing Playwright's Chrome extensions guide | 2026-11-28 |
| `gh api --paginate` over `repos/OWNER/NAME/issues?state=all` returns pull requests too; the engine drops them | Live read of `ANcpLua/ancplua-fprog`: 23 entries, all pull requests | 2026-11-30 |
| The publisher's Chrome Web Store credentials (`CWS_*`) are shared by the owner's extensions | Vitals key registry (`vitals keys`), entries for the OAuth client and refresh token | 2026-11-30 |
| The design bundle `ancplua-task-engine-assets.zip` (v0.1) and `03-claude-code-build-runbook.md` are the predecessors of these docs; the `01-task-engine-prompt.md` and `02-chrome-extension-prompt.md` they cite were never written | The owner's `~/Downloads`; no copy of the two prompts exists on the Mac | 2026-11-30 |

## References

- [GitHub REST API: issues](https://docs.github.com/en/rest/issues/issues) and
  [pagination](https://docs.github.com/en/rest/using-the-rest-api/using-pagination-in-the-rest-api)
- [GitHub CLI manual: gh api](https://cli.github.com/manual/gh_api)
- [git worktree](https://git-scm.com/docs/git-worktree)
- [SARIF 2.1.0](https://docs.oasis-open.org/sarif/sarif/v2.1.0/sarif-v2.1.0.html)
- [JSON Schema 2020-12](https://json-schema.org/draft/2020-12)
- [Chrome extensions: sidePanel](https://developer.chrome.com/docs/extensions/reference/api/sidePanel),
  [scripting](https://developer.chrome.com/docs/extensions/reference/api/scripting),
  [storage](https://developer.chrome.com/docs/extensions/reference/api/storage)
- [Chrome Web Store API](https://developer.chrome.com/docs/webstore/using-api) and
  [program policies](https://developer.chrome.com/docs/webstore/program-policies)
- [Playwright: Chrome extensions](https://playwright.dev/docs/chrome-extensions)
- [ANcpLua/store-publish](https://github.com/ANcpLua/store-publish),
  [ANcpLua/save-media](https://github.com/ANcpLua/save-media),
  [ANcpLua/yt-transcript](https://github.com/ANcpLua/yt-transcript): the workflow and publishing
  patterns this repository follows
