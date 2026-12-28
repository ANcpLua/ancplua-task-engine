import { describe, expect, test } from "bun:test";
import { mkdtempSync, mkdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import {
  discoverOwnedReposWithGh,
  parseWorkingRadius,
  resolveActiveRepos,
  type GhExecResult,
} from "../src/agents-radius";
import { collectSuggestions, resolveLocalRepoDir } from "../src/collect";

function okExec(payload: unknown): () => Promise<GhExecResult> {
  return async () => ({ exitCode: 0, stdout: JSON.stringify(payload), stderr: "" });
}

describe("portable repository discovery and defaults", () => {
  test("without TASK_ENGINE_REPOS or TASK_ENGINE_AGENTS_MD, discovers up to 10 own non-archived non-fork repos via gh", async () => {
    let calledArgs: readonly string[] = [];
    const rawRepos = [
      { full_name: "alice/archived-one", archived: true, fork: false },
      { full_name: "alice/forked-one", archived: false, fork: true },
      ...Array.from({ length: 12 }, (_, i) => ({
        full_name: `alice/repo-${i + 1}`,
        archived: false,
        fork: false,
      })),
    ];

    const repos = await resolveActiveRepos({
      env: {},
      execGh: async args => {
        calledArgs = args;
        return { exitCode: 0, stdout: JSON.stringify(rawRepos), stderr: "" };
      },
    });

    expect(calledArgs[0]).toBe("api");
    expect(calledArgs[1]).toContain("user/repos");
    expect(calledArgs[1]).toContain("affiliation=owner");
    expect(calledArgs[1]).toContain("sort=pushed");
    expect(repos).toHaveLength(10);
    expect(repos).toEqual([
      "alice/repo-1",
      "alice/repo-2",
      "alice/repo-3",
      "alice/repo-4",
      "alice/repo-5",
      "alice/repo-6",
      "alice/repo-7",
      "alice/repo-8",
      "alice/repo-9",
      "alice/repo-10",
    ]);
  });

  test("no active owned repos (empty or only forks/archived) -> actionable message", async () => {
    await expect(
      discoverOwnedReposWithGh({
        execGh: okExec([
          { full_name: "alice/old", archived: true, fork: false },
          { full_name: "alice/fork", archived: false, fork: true },
        ]),
      }),
    ).rejects.toThrow(/TASK_ENGINE_REPOS/);

    await expect(
      discoverOwnedReposWithGh({ execGh: okExec([]) }),
    ).rejects.toThrow(/TASK_ENGINE_REPOS/);
  });

  test("gh not signed in -> actionable message telling user to run gh auth login", async () => {
    await expect(
      resolveActiveRepos({
        env: {},
        execGh: async () => ({
          exitCode: 1,
          stdout: "",
          stderr: "To get started with GitHub CLI, please run:  gh auth login",
        }),
      }),
    ).rejects.toThrow(/gh auth login/);
  });

  test("gh binary missing (not installed) -> actionable message telling user to install gh", async () => {
    await expect(
      resolveActiveRepos({
        env: {},
        execGh: async () => ({
          exitCode: -1,
          stdout: "",
          stderr: "",
          notFound: true,
        }),
      }),
    ).rejects.toThrow(/install.*gh|cli\.github\.com/i);
  });

  test("collectSuggestions surfaces actionable error when gh is missing even with TASK_ENGINE_REPOS", async () => {
    const res = await collectSuggestions({
      loadRepos: () => ["alice/app"],
      fetchRepo: async () => {
        const err = new Error("Executable not found in $PATH: \"gh\"") as Error & { code?: string };
        err.code = "ENOENT";
        throw err;
      },
      now: () => new Date("2026-12-28T13:00:00Z"),
    });
    expect(res.status).toBe("error");
    if (res.status === "error") {
      expect(res.reason).toMatch(/cli\.github\.com|install/i);
      expect(res.reason).toContain("gh auth login");
    }
  });

  test("does not fall back to private agents.md or hardcoded ANcpLua owner", async () => {
    // Bare repo name without TASK_ENGINE_OWNER must not silently prepend ANcpLua.
    await expect(
      resolveActiveRepos({
        env: { TASK_ENGINE_REPOS: "my-repo" },
      }),
    ).rejects.toThrow(/owner\/repo|TASK_ENGINE_OWNER/i);

    // Explicit owner/repo works without TASK_ENGINE_OWNER.
    expect(
      await resolveActiveRepos({
        env: { TASK_ENGINE_REPOS: "alice/alpha, bob/beta" },
      }),
    ).toEqual(["alice/alpha", "bob/beta"]);

    // parseWorkingRadius does not default to ANcpLua when no owner is passed.
    const md = "## Working radius\nleaving 2 active: alpha and beta.\n";
    expect(() => parseWorkingRadius(md)).toThrow(/TASK_ENGINE_OWNER|owner/i);
  });

  test("reads agents.md only when TASK_ENGINE_AGENTS_MD is explicitly set", async () => {
    const dir = mkdtempSync(join(tmpdir(), "task-engine-agents-"));
    try {
      const agentsFile = join(dir, "agents.md");
      writeFileSync(
        agentsFile,
        "## Working radius\nOn 2026-12-28 leaving 2 active: Alpha.Sdk and beta; plus the dotfiles, which hold config.\n",
      );

      const repos = await resolveActiveRepos({
        env: { TASK_ENGINE_AGENTS_MD: agentsFile, TASK_ENGINE_OWNER: "acme" },
      });
      expect(repos).toEqual(["acme/Alpha.Sdk", "acme/beta", "acme/dotfiles"]);

      await expect(
        resolveActiveRepos({
          env: { TASK_ENGINE_AGENTS_MD: join(dir, "missing.md"), TASK_ENGINE_OWNER: "acme" },
        }),
      ).rejects.toThrow(/TASK_ENGINE_AGENTS_MD/);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  test("does not scan local SARIF directories unless TASK_ENGINE_REPOS_DIR is set", async () => {
    const dir = mkdtempSync(join(tmpdir(), "task-engine-sarif-"));
    try {
      const repoDir = join(dir, "alpha");
      mkdirSync(repoDir, { recursive: true });
      writeFileSync(
        join(repoDir, "ward.sarif"),
        JSON.stringify({
          version: "2.1.0",
          runs: [
            {
              results: [
                {
                  ruleId: "WD1001",
                  level: "warning",
                  message: { text: "Swallowed exception" },
                  locations: [{ physicalLocation: { artifactLocation: { uri: "src/App.cs" }, region: { startLine: 7 } } }],
                },
              ],
            },
          ],
        }),
      );

      const snap = {
        repo: {
          fullName: "alice/alpha",
          name: "alpha",
          defaultBranch: "main",
          archived: false,
          htmlUrl: "https://github.com/alice/alpha",
        },
        runs: [],
        issues: [],
      };

      // Without TASK_ENGINE_REPOS_DIR, no local disk scan occurs (no RiderProjects or chezmoi special case).
      expect(resolveLocalRepoDir("alpha", {})).toBeNull();
      expect(resolveLocalRepoDir("dotfiles", {})).toBeNull();
      expect(resolveLocalRepoDir("dotfiles", { TASK_ENGINE_REPOS_DIR: dir })).toBe(join(dir, "dotfiles"));

      const withoutDir = await collectSuggestions({
        env: {},
        loadRepos: () => ["alice/alpha"],
        fetchRepo: async () => snap,
        now: () => new Date("2026-12-28T13:00:00Z"),
      });
      expect(withoutDir.status).toBe("ok");
      if (withoutDir.status === "ok") {
        expect(withoutDir.cards).toHaveLength(0);
      }

      // With TASK_ENGINE_REPOS_DIR set, SARIF files under <dir>/<repo> are scanned.
      const withDir = await collectSuggestions({
        env: { TASK_ENGINE_REPOS_DIR: dir },
        loadRepos: () => ["alice/alpha"],
        fetchRepo: async () => snap,
        now: () => new Date("2026-12-28T13:00:00Z"),
      });
      expect(withDir.status).toBe("ok");
      if (withDir.status === "ok") {
        expect(withDir.cards).toHaveLength(1);
        expect(withDir.cards[0]!.kind).toBe("analyzer-finding");
      }
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });
});
