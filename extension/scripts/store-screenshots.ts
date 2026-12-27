/**
 * Captures clean 1280x800 store screenshots of the rebuilt 3-card claude.ai integration
 * using strictly synthetic public-safe fixture data (no private repos, names, or chat titles).
 * Also writes an optional comparison screenshot when TASK_ENGINE_PREVIEW_OUT is set.
 */
import { mkdirSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { extractAnalyzerCandidates, extractCiFailures, extractOpenIssues, selectTopCards } from "../../helper/src/rank";
import type { GitHubRepoMeta, SuggestionsResponse } from "../../helper/src/types";
import { launch } from "../tests/e2e/extension";

const here = dirname(fileURLToPath(import.meta.url));
const imagesDir = resolve(here, "../store/images");
mkdirSync(imagesDir, { recursive: true });

function repo(name: string): GitHubRepoMeta {
  return {
    fullName: `acme/${name}`,
    name,
    defaultBranch: "main",
    archived: false,
    htmlUrl: `https://github.com/acme/${name}`,
  };
}

function demoResponse(): SuggestionsResponse {
  const analyzers = repo("alpha-analyzers");
  const ext = repo("beta-extension");
  const cli = repo("gamma-cli");

  const ci = extractCiFailures(analyzers, [
    {
      id: 901,
      workflowId: 11,
      name: "CI",
      headBranch: "main",
      event: "push",
      status: "completed",
      conclusion: "failure",
      htmlUrl: "https://github.com/acme/alpha-analyzers/actions/runs/901",
      updatedAt: new Date(Date.now() - 12 * 60_000).toISOString(),
      runNumber: 42,
      headSha: "abcdef1234567890",
    },
  ]);

  const issues = extractOpenIssues(ext, [
    {
      number: 18,
      title: "Review extension test coverage",
      body: "Verify fallback copy behavior and consent flow across all composer fixtures.",
      state: "open",
      htmlUrl: "https://github.com/acme/beta-extension/issues/18",
      updatedAt: new Date(Date.now() - 45 * 60_000).toISOString(),
      authorLogin: "maintainer",
      isPullRequest: false,
      labels: ["tests"],
    },
  ]);

  const sarif = extractAnalyzerCandidates(
    cli,
    Array.from({ length: 5 }, (_, i) => ({
      repoFullName: cli.fullName,
      ruleId: "WD5002",
      message: "Interpolated SQL string in query helper",
      filePath: `src/Query${i + 1}.cs`,
      line: 14 + i,
      level: "warning" as const,
      observedAt: new Date(Date.now() - 25 * 60_000).toISOString(),
      sourceUrl: "https://github.com/acme/gamma-cli#sarif:artifacts/ward.sarif",
    })),
  );

  return {
    status: "ok",
    checkedAt: new Date().toISOString(),
    repoCount: 3,
    totalCandidates: 3,
    cards: selectTopCards([...sarif, ...issues, ...ci], 3),
  };
}

const session = await launch({ mode: "json", body: demoResponse() });
try {
  const page = await session.claude("/new");
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.locator("#ancplua-task-engine-root .te-card").first().waitFor({ state: "visible" });

  await page.screenshot({ path: resolve(imagesDir, "screenshot-01-task.png") });

  const previewOut = process.env.TASK_ENGINE_PREVIEW_OUT;
  if (previewOut) {
    await page.setViewportSize({ width: 920, height: 860 });
    await page.screenshot({ path: previewOut });
    await page.setViewportSize({ width: 1280, height: 800 });
  }

  // Second store screenshot: Full context expanded on first card.
  await page.locator('#ancplua-task-engine-root .te-card').first().locator('[data-action="context"]').click();
  await page.locator("#ancplua-task-engine-root .te-context pre").waitFor({ state: "visible" });
  await page.screenshot({ path: resolve(imagesDir, "screenshot-02-tasks.png") });
  console.log("✓ captured updated 1280x800 store screenshots");
} finally {
  await session.close();
}
