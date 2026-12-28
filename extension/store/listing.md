# Store listing

The Chrome Web Store has no API for listing text, so this file is the reviewed source pasted into
the developer dashboard whenever it changes. `store-publish lint` checks description and summary
sections (plus `extension/manifest.json`, `extension/src/handoff.ts`, `extension/scripts/package.ts`,
and the store images): no forbidden words, none of the brand names in `store.config.json`, no dashes,
no emoji, no comma chains. The address claude.ai appears only to say where the extension works.
Claim only what a test covers.

## Summary

Shows up to three open repository suggestions under the claude.ai composer using your local helper.

## Description

ANcpLua Task Engine shows up to three open items from your own repositories directly under the
composer on a new claude.ai chat. Each card names the repository and the title, links to its source
with a timestamp and offers Full context, Copy and Insert.

Before you install: the extension needs a small free helper program that runs on your own computer.
Without it you only see a notice that repositories could not be checked. The setup steps and the
full source code are on the project page linked as the website of this item.

Failing workflows on the default branch come first, then open issues, then analyzer warnings that
are already on your disk. If the helper cannot be reached, the extension says so rather than
claiming nothing is open.

Insert puts the full prompt into the message box and checks that it arrived complete. To do that it
reads the text in that box when you click. If you already typed something, it asks before replacing
it. It never sends a message for you. If no single message box is found, the page is left untouched
and Copy still works from the side panel.

Privacy: the extension does not read your conversations, stores nothing and sends nothing to its
developer. It talks only to the helper on your own computer. No analytics and no ads.

This is an independent open source project. It is not affiliated with, endorsed by or sponsored by
the operator of claude.ai.
