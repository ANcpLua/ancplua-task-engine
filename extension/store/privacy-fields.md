# Privacy practices (developer dashboard answers)

Kept here so the answers have a reviewed source. Paste them into the dashboard Privacy tab
whenever permissions or data handling change.

## Single purpose

Shows up to three open repository suggestions from your own local helper under the claude.ai message
box and inserts the chosen prompt when you click Insert.

## Permission justifications

- **sidePanel**: shows the same cards in a side panel, also when they cannot be placed on the page.
  Insert there works in the claude.ai chat that is open in the current tab.
- **Host permissions** (one field for both):
  https://claude.ai/\*: shows the cards under the message box of a new chat. After a click on Insert, there
  or in the side panel, it reads the message box and puts the chosen prompt in it. http://127.0.0.1:47831/\*: reads the suggestions
  from the local helper that runs on the same computer. No other host is contacted.

The fields for storage and scripting disappear with the 0.3.0 package, which no longer asks for them.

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
2. Run `TASK_ENGINE_REPOS=cli/cli bun run helper`. It listens on 127.0.0.1:47831. Any public repository
   with open issues works in place of `cli/cli`.
3. Sign in to claude.ai and open https://claude.ai/new. The cards appear under the message box. Without the helper the extension shows "Could not check
   repositories" with a link to the setup steps.
4. Click Insert on a card. The prompt appears in the message box and nothing is sent.
