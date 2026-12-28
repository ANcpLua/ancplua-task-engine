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

Open a new chat on claude.ai and see what is waiting in your own repositories.

Up to three cards appear under the message box. A failed build on your main branch comes first, then
open issues, then problems your analyzers already found, if you point the helper at them. Copy the
prompt or put it into the message box with one click. The side panel shows the same cards and also
works in a chat you already started. You read it and send it yourself.

The prompts come from your own work and not from a list someone posted online. An issue can still be
written by a stranger, so read the text before you send it.

You also need the Daimonson helper. It is a small program from the same project and runs on your own
computer. It finds what is open in your repositories and passes it to the cards. Without the helper
you see a message with a setup link instead of cards. You install it with a few commands in a
terminal, and the project page shows you how. It is free and its source code is public.

When you click Insert, the extension reads the text in the message box so that it does not overwrite
what you typed without asking. It does not read your chats. It stores nothing and sends nothing to
me. There are no ads and no tracking.

You may use it for free, privately and at work. Publishing it or offering it as your own product needs
my written permission first. The license is on the project page.

This is an independent project. It is not affiliated with or endorsed by the operator of
claude.ai.
