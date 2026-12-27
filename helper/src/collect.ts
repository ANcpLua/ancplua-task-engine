import { homedir } from "node:os";
import { join } from "node:path";
import { loadActiveRepos } from "./agents-radius";
import { fetchRepoSnapshotWithGh, type RepoSnapshot } from "./github";
import {
  extractAnalyzerCandidates,
  extractCiFailures,
  extractOpenIssues,
  selectTopCards,
} from "./rank";
import { scanLocalSarifFiles } from "./sarif";
import type { Candidate, RawAnalyzerFinding, SuggestionsResponse } from "./types";

export interface CollectDeps {
  readonly loadRepos?: () => readonly string[];
  readonly fetchRepo?: (repoFullName: string) => Promise<RepoSnapshot>;
  readonly scanSarif?: (repoName: string, repoFullName: string, repoHtmlUrl: string) => readonly RawAnalyzerFinding[];
  readonly now?: () => Date;
  readonly limit?: number;
  readonly concurrency?: number;
}

export interface DetailedCollection {
  readonly response: SuggestionsResponse;
  readonly allCandidates: readonly Candidate[];
  readonly reposChecked: readonly string[];
}

function defaultRepoDir(repoName: string): string {
  if (repoName === "dotfiles") {
    return join(homedir(), ".local", "share", "chezmoi");
  }
  const base = process.env.TASK_ENGINE_REPOS_DIR ?? join(homedir(), "RiderProjects");
  return join(base, repoName);
}

async function mapBounded<T, R>(
  items: readonly T[],
  concurrency: number,
  fn: (item: T) => Promise<R>,
): Promise<R[]> {
  const results: R[] = new Array(items.length);
  let next = 0;
  const worker = async (): Promise<void> => {
    while (next < items.length) {
      const idx = next++;
      results[idx] = await fn(items[idx]!);
    }
  };
  await Promise.all(Array.from({ length: Math.min(concurrency, Math.max(1, items.length)) }, worker));
  return results;
}

export async function collectDetailed(deps: CollectDeps = {}): Promise<DetailedCollection> {
  const now = deps.now ?? (() => new Date());
  const checkedAt = now().toISOString();
  const loadRepos = deps.loadRepos ?? (() => loadActiveRepos());
  const fetchRepo = deps.fetchRepo ?? fetchRepoSnapshotWithGh;
  const scanSarif =
    deps.scanSarif ??
    ((repoName, repoFullName, repoHtmlUrl) => scanLocalSarifFiles(defaultRepoDir(repoName), repoFullName, repoHtmlUrl));

  let repos: readonly string[];
  try {
    repos = loadRepos();
  } catch (error) {
    const reason = error instanceof Error ? error.message : String(error);
    return {
      response: { status: "error", checkedAt, reason },
      allCandidates: [],
      reposChecked: [],
    };
  }

  try {
    const snapshots = await mapBounded(repos, deps.concurrency ?? 4, fetchRepo);
    const allCandidates: Candidate[] = [];
    for (const snapshot of snapshots) {
      if (snapshot.repo.archived) continue;
      allCandidates.push(...extractCiFailures(snapshot.repo, snapshot.runs, snapshot.activeWorkflowIds));
      allCandidates.push(...extractOpenIssues(snapshot.repo, snapshot.issues));
      const findings = scanSarif(snapshot.repo.name, snapshot.repo.fullName, snapshot.repo.htmlUrl);
      allCandidates.push(...extractAnalyzerCandidates(snapshot.repo, findings));
    }

    const cards = selectTopCards(allCandidates, deps.limit ?? 3);
    const activeCount = snapshots.filter(s => !s.repo.archived).length;
    return {
      response: {
        status: "ok",
        checkedAt,
        repoCount: activeCount,
        totalCandidates: allCandidates.length,
        cards,
      },
      allCandidates,
      reposChecked: repos,
    };
  } catch (error) {
    const reason = error instanceof Error ? error.message : String(error);
    return {
      response: { status: "error", checkedAt, reason },
      allCandidates: [],
      reposChecked: repos,
    };
  }
}

export async function collectSuggestions(deps: CollectDeps = {}): Promise<SuggestionsResponse> {
  return (await collectDetailed(deps)).response;
}
