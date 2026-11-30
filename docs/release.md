# Releasing the extension

For the owner and for agents preparing a release: how a version gets from `main` to the Chrome Web
Store, what is automatic, and the one step that is the owner's.

## The rule

Publishing a GitHub release is the owner's approval. Everything after it is automatic: the release
workflow builds, tests and packages the extension at the release's tag, attaches the zip and its
checksum to the release, then submits exactly that zip to the Chrome Web Store for review. No one
clicks through the store dashboard for a normal release.

A pre-release is built, tested and attached, but not sent to the store. Turning it into a release
later ships it.

## Preparing a release (agents may do this)

1. Raise the version in `extension/manifest.json` and `extension/package.json` together.
   `bunx --bun store-publish version` fails when they disagree.
2. Run the gates in `AGENTS.md`; CI on `main` must be green for the commit.
3. Tell the owner the version and what changed. The owner publishes the release, for example with
   `gh release create v0.2.0 --generate-notes` or in the GitHub UI. The tag must be `v` plus the
   version; the workflow fails before attaching or uploading anything when they disagree.

## What the workflow does (`.github/workflows/release.yml`)

On `release: released` (a release was published, or a pre-release became one) and
`release: prereleased`:

1. Build job: check out `refs/tags/<tag>` (never a branch of the same name) and confirm the checkout
   is the tag's commit; check that the tag, `manifest.json` and `package.json` carry one version.
2. Build and test the engine; the golden export must be current.
3. Install with the frozen lockfile, typecheck, unit tests, build, package, end-to-end tests in
   Chromium.
4. Attach `ancplua-task-engine-chrome-<version>.zip` and its `.sha256` to the release.
5. Store job, for `released` only: download the attached zip, verify its checksum, and run
   `store-publish chrome release` (upload and submit). It skips with a notice while
   `store.config.json` names no Chrome item.

A manual run (`workflow_dispatch`) must be started from the release tag ("Use workflow from"). It
repeats the whole run, gates included, and its `chrome` input chooses `release` (upload and submit)
or `update` (upload only), for example after the store refused an upload because an earlier review
was still open.

The store step uses [`store-publish`](https://github.com/ANcpLua/store-publish) (v1.7.0, which lets
a configuration list the Chrome Web Store alone), the CLI the owner's other extensions publish
with, and the Chrome Web Store API v2. Its credentials `CWS_CLIENT_ID`, `CWS_CLIENT_SECRET`,
`CWS_REFRESH_TOKEN` and `CWS_PUBLISHER_ID` are secrets of the `chrome-web-store` environment, which
only `v*` tags may use, so a workflow run from a branch never sees them. They are the same publisher
credentials as in save-media and yt-transcript; the local copies are registered in Vitals
(`vitals keys`). As of 2026-11-30 they refresh an access token and read the save-media item's
status, checked read-only from this Mac.

## The first release: one-time store setup

The Chrome Web Store API updates existing items only. Creating the item, the listing text, the
screenshots, the privacy answers and the permission justifications are dashboard work (store-publish
`src/chrome.mjs`, read 2026-11-30). This is needed once:

1. Take the zip from the first GitHub release (or `bun run package`), then in the developer
   dashboard choose *New item* and upload it.
2. Fill the listing from `extension/store/listing.md`, the images from `extension/store/images/`,
   the privacy fields from `extension/store/privacy-fields.md`, and the privacy policy URL
   (`docs/privacy-policy.md` on GitHub).
3. Write the new item id into `store.config.json` (`stores.chrome` with `id`, `url`, `dashboard`,
   `apiDocs` and `env`, as in save-media), run `bunx --bun store-publish readme --write`, commit.

From then on every published GitHub release reaches the store by itself. An agent can do steps
1 and 2 with Claude in Chrome when the owner allows it for that session; submitting the first
review is the owner's decision.

## Checking the result

- The workflow run shows the store's response for the upload and the publish request.
- `bunx --bun store-publish chrome status` (with the four variables set) prints the item's review
  and publish state.
- The store reviews each submission; the new version is live only after review.
