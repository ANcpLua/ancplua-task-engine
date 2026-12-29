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

Go to claude.ai and look below your chatbox. There is a dolphin now. Under it you see what is
waiting in your own GitHub repositories.

You get up to three cards in this order: a failed build on your main branch, open issues and
code warnings nobody has fixed yet. Click Insert and the prompt is in your chatbox. You read it
and send it yourself. I am open to changes and your feedback is very welcome.

Before you start: the dolphin needs a helper. It is a small free program from the same project and
runs on your own computer. Without it you see a setup link instead of cards. You install it with a
few commands in a terminal and the project page shows you how.

No dolphin? Start a new chat and reload the page. In a chat you already started, open the side
panel. If it is still missing, look for an error in your dev tools and create an issue on the
project page.

The prompts come from your own work and not from a list someone posted online. An issue can still be
written by a stranger, so read the text before you send it.

When you click Insert, the extension reads your chatbox so that it does not overwrite what you typed
without asking. It does not read your chats. It stores nothing and sends nothing to me. There are no
ads and no tracking.

You may use it for free, privately and at work. Publishing it or offering it as your own product
needs my written permission first. The license is on the project page.

This is an independent project. It is not affiliated with or endorsed by the operator of claude.ai.
