# Privacy practices (developer dashboard answers)

Kept here so the answers have a reviewed source. Paste them into the dashboard Privacy tab
whenever permissions or data handling change.

## Single purpose

Display up to three open repository suggestions from the user's own local helper directly below
the claude.ai new-chat composer and place a selected prompt in that composer on user action.

## Permission justifications

- **sidePanel**: provides the fallback suggestion list so Copy and Full context keep working if
  claude.ai changes its page structure and inline placement is skipped.
- **Host permission https://claude.ai/\***: mounts the suggestion cards beneath the new-chat
  composer and, only when the user clicks Insert, reads that message box and places the prompt in
  it. Never reads conversations and never submits messages.
- **Host permission http://127.0.0.1:47831/\***: lets the background service worker read suggestion
  JSON from the user's own local helper on this one port, without storing any token in the extension.

## Remote code

No. All code is bundled in the extension package; nothing is downloaded or evaluated at run time.

## Data usage

Tick **Website content** and nothing else. When the user clicks Insert, the extension reads the text
of the claude.ai message box on the device to avoid overwriting it and to confirm the prompt
arrived. Google counts processing on the device as handling
([user data FAQ](https://developer.chrome.com/docs/webstore/program-policies/user-data-faq), read
2026-12-28). The text is not stored and not transmitted to the developer or anyone else.

Certify all three statements: no sale or transfer to third parties outside the approved use cases,
no use unrelated to the single purpose, no use for creditworthiness or lending.

## Privacy policy URL

https://github.com/ANcpLua/ancplua-task-engine/blob/main/docs/privacy-policy.md

## Website and support URL

- Website: https://github.com/ANcpLua/ancplua-task-engine
- Support: https://github.com/ANcpLua/ancplua-task-engine/issues

## Test instructions

1. Install Bun and the `gh` command line client, sign in with `gh auth login`, clone the project page's repository and
   run `bun install`.
2. Run `TASK_ENGINE_REPOS=ANcpLua/ancplua-task-engine bun run helper`. It listens on 127.0.0.1:47831.
3. Sign in to claude.ai and open https://claude.ai/new. The cards, or "Nothing open right now",
   appear under the message box. Without the helper the extension shows "Could not check
   repositories" with a link to the setup steps.
4. Click Insert on a card. The prompt appears in the message box and nothing is sent.
