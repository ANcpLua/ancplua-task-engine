# Releasing the extension

Publishing a GitHub release ships the extension version to the Chrome Web Store via
`.github/workflows/release.yml`.

## Preparing a release

Every build Alexander is asked to load gets its own version, so `chrome://extensions` shows whether it is
the new one.

1. Raise the version in `extension/manifest.json` and `extension/package.json` together
   (`bunx --bun store-publish version` fails when they disagree; keep `helper/package.json` in sync
   as well).
2. Run the gates in `CLAUDE.md` and confirm CI on `main` is green.
3. Alexander publishes the GitHub release (e.g. `gh release create v0.3.5 --generate-notes`). The
   tag must be `v` plus the version. A manual `workflow_dispatch` from the tag supports `chrome:
   release` (upload and submit) or `chrome: update` (upload only).

### When permissions, listing or privacy answers changed

The dashboard asks for reasons for the permissions of the uploaded package, so upload before filling
it in. A normal release submits at once; a prerelease only builds and attaches the package.

1. Publish the GitHub release as a prerelease and wait for the `build` job.
2. Run the workflow from the tag with `chrome: update`. It uploads the draft and submits nothing.
3. In the dashboard paste `extension/store/listing.md` and `extension/store/privacy-fields.md`, replace
   the images with those in `extension/store/images/` and add the test instructions. Save the draft.
4. Read it once more, then press **Submit for review**.

## Workflow steps (`.github/workflows/release.yml`)

1. Checks out `refs/tags/<tag>` and verifies `store-publish version --tag "$TAG"`.
2. Runs `bun install --frozen-lockfile`, `bun run check`, `store-publish lint`,
   `store-publish readme --check`, installs Playwright Chromium, and runs `bun run test:e2e`.
3. Attaches `ancplua-task-engine-chrome-<version>.zip` and its `.sha256` to the GitHub release.
4. On `released` (or manual `workflow_dispatch`, not `prereleased`), downloads the attached zip,
   verifies its SHA-256 checksum, and runs `bunx --bun store-publish chrome "$MODE"` using the
   `chrome-web-store` environment secrets. Check post-release status with
   `bunx --bun store-publish chrome status`.
