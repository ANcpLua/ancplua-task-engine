# Privacy practices (developer dashboard answers)

Kept here so the answers have a reviewed source. Paste them into the dashboard Privacy tab
whenever permissions change.

## Single purpose

Display up to three open repository suggestions from the user's own local helper directly below
the claude.ai new-chat composer and hand a selected prompt to Claude on user action.

## Permission justifications

- **sidePanel**: provides the fallback suggestion list so Copy and Full context keep working if
  claude.ai changes its page structure and inline placement is skipped.
- **Host permission https://claude.ai/\***: mounts the suggestion cards beneath the new-chat
  composer and inserts a prompt into the composer when the user clicks Insert. Never reads chats
  and never submits messages.
- **Host permission http://127.0.0.1/\***: lets the background service worker read suggestion JSON
  from the user's own local loopback helper without storing any GitHub token in the extension.

## Remote code

No. All code is bundled in the extension package; nothing is downloaded or evaluated at run time.

## Data usage

The extension collects no user data. Suggestion cards come from the user's own local helper on
127.0.0.1 and are never sent to third parties. No analytics, no tracking, no sale or transfer of
data.

## Privacy policy URL

https://github.com/ANcpLua/ancplua-task-engine/blob/main/docs/privacy-policy.md
