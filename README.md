# ancplua-task-engine

**Archived on 2026-12-27.** The engine works and its tests pass, but apart from trial runs it was not used. What it was
meant for, showing Claude what you mean and handing over the prompt, [Sketch in Vitals](https://github.com/ANcpLua/vitals#sketch)
does now, over every app on the Mac.

Turns a repository's findings into complete task documents with stable identities, keeps them in
GitHub Issues without duplicates, and hands their full prompt to Claude: in a Git worktree with
Claude Code, or on claude.ai through a Chrome side panel.

Local-first. Git-native. Idempotent. Claude only.

![System architecture](docs/assets/01-system-architecture.svg)

## Use the engine

Requires the .NET SDK from `global.json` (11.0.101 on 2026-12-13) and, for GitHub, an authenticated `gh`.

```sh
alias task-engine='dotnet run --project ~/RiderProjects/ancplua-task-engine/src/TaskEngine.Cli --'

cd ~/RiderProjects/some-repo
task-engine init --owner ANcpLua --name some-repo     # writes .taskengine/config.json
task-engine scan --sarif artifacts/analyzers.sarif     # or --input scan-report.json
task-engine suggest                                   # tasks of the latest scan
task-engine prompt FP0302                             # the full prompt for one task
task-engine export --out tasks.json                   # for the Chrome side panel
task-engine sync                                      # the plan against GitHub Issues, writes nothing
task-engine sync --apply                              # writes the plan, journaled, one writer
task-engine run FP0302 --launch                       # worktree at the commit, Claude Code with the prompt
```

Add `.taskengine/state/` to the target repository's `.gitignore`. The commands, inputs, outputs
and safety rules are in [docs/task-engine-spec.md](docs/task-engine-spec.md).

## Use the side panel

Install it from the Chrome Web Store once it is listed (see below), or load the unpacked build:
`bun install && bun run --filter @ancplua-task-engine/extension build`, then in
`chrome://extensions` turn on Developer mode, choose *Load unpacked* and pick `extension/dist-chrome`.
A released zip must be extracted first. Click the toolbar button to open the panel, then Import the
file from `task-engine export`.

## Develop

| Part | Gate |
| --- | --- |
| Engine | `dotnet build ancplua-task-engine.slnx -warnaserror`, `dotnet test --solution ancplua-task-engine.slnx`, and `dotnet tool restore` with `dotnet tool run ref warnings ancplua-task-engine.slnx --gate -c Debug` (the build's and Rider's warnings; [CLAUDE.md](CLAUDE.md), "Warnings") |
| Extension | `bun install --frozen-lockfile`, `bun run check`, `bun run test:e2e` |

`scripts/start-claude.sh` checks the toolchain and starts Claude Code on the next open item. The
agent rules are in [CLAUDE.md](CLAUDE.md); the state of each phase is in
[docs/implementation-status.md](docs/implementation-status.md).

## Release

A published GitHub release is the approval to ship: CI builds, tests and packages the extension and
submits it to the Chrome Web Store. See [docs/release.md](docs/release.md).

<!-- store-config:start -->
| Store | Listing | Dashboard | API docs | Credentials (GitHub Actions secrets) | Notes |
| --- | --- | --- | --- | --- | --- |
| Chrome Web Store | [dlfpgbenlijfjadhehphgjlhdhjgikpf](https://chromewebstore.google.com/detail/ancplua-task-engine/dlfpgbenlijfjadhehphgjlhdhjgikpf) | [dashboard](https://chrome.google.com/webstore/devconsole) | [docs](https://developer.chrome.com/docs/webstore/using-api) | `CWS_CLIENT_ID`, `CWS_CLIENT_SECRET`, `CWS_REFRESH_TOKEN`, `CWS_PUBLISHER_ID` | OAuth client and refresh token live in ~/.config/vitals (see keys.json); in CI they are secrets of the chrome-web-store environment |
<!-- store-config:end -->

The table is generated from `store.config.json` (`bunx --bun store-publish readme --write`). It is
empty until the Chrome Web Store item exists.

## License

Apache-2.0
