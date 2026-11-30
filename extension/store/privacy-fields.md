# Privacy practices (developer dashboard answers)

Kept here so the answers have a reviewed source. Paste them into the dashboard's Privacy tab when
the item is created and whenever permissions change.

## Single purpose

Show task documents exported by the user's own task engine and hand a task's full prompt to Claude
on claude.ai.

## Permission justifications

- **sidePanel**: the extension's only interface is its side panel.
- **storage**: imported task documents and the user's prompt drafts are kept in the browser's local
  extension storage.
- **scripting**: when the user clicks Insert into Claude, a function runs once in the claude.ai tab
  to put the prompt into the message box and read it back. It never sends the message.
- **Host permission https://claude.ai/\***: needed by scripting for that one site. No other site is
  accessed.

## Remote code

No. All code is in the package; nothing is downloaded or evaluated at run time.

## Data usage

The extension collects no user data. Task documents and drafts stay in the browser's local storage
and are never transmitted. No analytics, no tracking, no sale or transfer of data. Certify the
three Developer Program Policy statements.

## Privacy policy URL

https://github.com/ANcpLua/ancplua-task-engine/blob/main/docs/privacy-policy.md
