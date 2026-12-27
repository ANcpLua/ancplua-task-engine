# Store listing

The Chrome Web Store has no API for listing text, so this file is the reviewed source pasted into
the developer dashboard whenever it changes. `store-publish lint` checks description and summary
sections (plus `extension/manifest.json`, `extension/src/handoff.ts`, `extension/scripts/package.ts`,
and the store images): no forbidden words, no brand names, no dashes, no emoji, no comma chains.
Claim only what a test covers.

## Summary

Shows up to three open repository suggestions under the claude.ai composer using your local helper.

## Description

ANcpLua Task Engine reads open items from your own local helper and renders up to three suggestion
cards directly under the composer on a new claude.ai chat. Each card names the repository, the
title, the source line and a link with its timestamp, plus actions for Full context, Copy and
Insert.

Items are ranked cleanly: failing workflows on the default branch first, then open issues, then
grouped analyzer warnings already on disk. Archived repositories, cancelled runs, pull requests
and dependency dashboards are ignored. If the helper or GitHub cannot be reached, the extension
shows an error state rather than claiming nothing is open.

Insert puts the full quoted prompt into the composer and confirms the text arrived complete. If
the composer already has text, the extension asks before replacing it and never sends a message on
your behalf. If the page layout changes and no unique composer is found, claude.ai is left
untouched and Copy remains available from the fallback side panel.

All external repository text is rendered strictly as plain text and framed as quoted data inside
the prompt. The extension holds no API keys, reads no chats and only talks to your own local
helper on loopback.
