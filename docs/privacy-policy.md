# Privacy policy: ANcpLua Task Engine browser extension

Effective 2026-12-28.

The extension handles as little data as it can, only on your device, and sends nothing to its
developer.

- **Suggestions.** It reads suggestion data from your own local helper on `http://127.0.0.1:47831`.
  The helper is a separate program you start yourself; it asks GitHub about up to ten of your own
  repositories, or the ones you name, through your own signed-in `gh` command line client. It reads
  analyzer reports (`.sarif` files) on your disk only if you tell it which folder to look in.
- **The claude.ai message box.** On a new chat the extension locates the message box to place the
  cards under it. Only when you click **Insert**, there or in the side panel, does it read the text in that box, to avoid
  overwriting what you typed and to confirm the prompt arrived. It never reads your conversations.
- **Your clipboard.** **Copy**, or an Insert that cannot place or confirm the prompt, writes the selected prompt to your clipboard. The extension never reads the clipboard.
- **What it stores.** Nothing. Cards live in memory while the page or side panel is open.
- **What it sends.** Requests go only to your local helper. Insert places the prompt in the
  claude.ai page, where it is subject to that site's own terms and privacy policy. The extension
  never submits a message. It has no analytics, no ads, no remote code, no keys and no tokens.
- **Sharing.** No data is sold, shared or transferred to third parties, used for advertising, used
  to judge creditworthiness, or read by a human.

## Limited Use

The use of information received by this extension adheres to the
[Chrome Web Store User Data Policy](https://developer.chrome.com/docs/webstore/program-policies/policies),
including the Limited Use requirements.

## Changes

If data handling changes, this page and the store listing change first, and the extension tells you
before the new handling starts.

This is an independent project, not affiliated with, endorsed by or sponsored by Anthropic, GitHub
or Google. Their names appear here only to say which services are involved.

Questions: open an issue at https://github.com/ANcpLua/ancplua-task-engine/issues.
