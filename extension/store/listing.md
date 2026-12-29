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

Go to claude.ai and look below your chatbox. There is a dolphin now. The first time it points you to
"Set up the local helper". Click it and you get to the manual. Copy the commands into your terminal.
They start a small free program on your own computer that connects your GitHub repositories to the
dolphin. Leave it running.

Then go back to claude.ai and refresh the page. Now you get up to three cards in this order: a
failed build on your main branch, open issues and code warnings nobody has fixed yet. Click Insert
and the prompt is in your chatbox. You read it and send it yourself.

I am open to changes and your feedback is very welcome.

No suggestions? The helper uses the GitHub account you are signed in to in your terminal and not the
one linked to claude.ai. The cards only show up in a new chat while the helper is running, so start
both and reload the page. In the middle of a chat, click the dolphin at the top right of Chrome and
the same cards open on the side. If they are still missing, look for an error in your dev tools and
create an issue on the project page.

The prompts come from the repositories of that GitHub account and not from a list someone posted
online. An issue can still be written by a stranger, so read the text before you send it.

When you click Insert, the extension reads your chatbox so that it does not overwrite what you typed
without asking. It does not read your chats. It stores nothing and sends nothing to me. There are no
ads and no tracking.

You may use it for free, privately and at work. Publishing it or offering it as your own product
needs my written permission first. The license is on the project page.

This is an independent project. It is not affiliated with or endorsed by the operator of claude.ai.
