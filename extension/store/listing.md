# Store listing

The Chrome Web Store has no API for listing text, so this file is the reviewed source that is pasted
into the developer dashboard once, and again whenever it changes. `store-publish lint` checks the
sections whose heading says description or summary, like the code: no forbidden words, no brand
names of browsers, no dashes, no emoji, no comma chains. Claim only what a test covers: each
capability sentence below maps to a test in `extension/tests/e2e/panel.spec.ts`.

## Summary

Reads task documents from your own task engine and hands their full prompt to Claude.

## Description

ANcpLua Task Engine shows the task documents that your own engine exported, in a side panel next
to the page you work on. A task document holds the repository and commit, every finding with its
location, the acceptance criteria and the complete prompt for Claude. Nothing is hidden behind a
preview.

Import the JSON file that the task engine writes. Importing the same file again changes nothing.
When a newer file brings different evidence for a known task, the panel asks before it replaces
anything.

Hand a task to Claude in three ways. Copy prompt puts the full prompt on your clipboard. Open Claude
opens a new chat. Insert into Claude puts the prompt into the message box of your open Claude tab
and reads it back to confirm it arrived complete. If the page has text in it already, the panel
asks first. If the message box cannot be found, the prompt is copied instead.

The extension never sends a message for you. It does not read your chats, it makes no network
requests and it keeps tasks only in your browser. You can edit a draft of any prompt without
changing the imported task.
