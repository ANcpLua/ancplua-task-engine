# Privacy policy: ANcpLua Task Engine browser extension

Effective 2026-12-27.

The ANcpLua Task Engine extension collects no personal data and sends nothing to external servers.

- **What it reads.** Suggestion JSON from your own local helper running on `http://127.0.0.1:47831`.
  On a new `claude.ai` chat (`/` or `/new`), it locates the composer box to mount up to three
  suggestion cards below it. When you click **Insert** (inline or from the fallback side panel on
  `/`, `/new`, `/chat/*`, or `/project/*`), it reads only the composer box to verify whether text is
  already present and confirm the prompt arrived; it never reads your conversation messages.
  Clicking **Copy** (or an Insert fallback when no unique composer is found) writes the selected
  prompt to your clipboard.
- **What it stores.** Nothing persistent in extension storage; card state lives only in memory while
  the page or fallback panel is open.
- **What it sends.** Requests go only to your own local loopback helper (`127.0.0.1`). The extension
  holds no API keys or tokens, contains no remote code, has no analytics, and never submits a
  message to Claude on your behalf.
- **Third parties.** None. No data is sold, shared, or transferred.

Questions: open an issue at https://github.com/ANcpLua/ancplua-task-engine/issues.
