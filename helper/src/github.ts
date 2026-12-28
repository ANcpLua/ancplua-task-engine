import type { GitHubIssue, GitHubRepoMeta, GitHubWorkflowRun } from "./types";

export class GitHubFetchError extends Error {
  constructor(message: string) {
    super(message);
    this.name = "GitHubFetchError";
  }
}

export interface RepoSnapshot {
  readonly repo: GitHubRepoMeta;
  readonly runs: readonly GitHubWorkflowRun[];
  readonly issues: readonly GitHubIssue[];
  readonly activeWorkflowIds?: ReadonlySet<number>;
}

async function runGhApi<T>(endpoint: string): Promise<T> {
  const proc = Bun.spawn(["gh", "api", endpoint], {
    stdout: "pipe",
    stderr: "pipe",
  });
  const [stdout, stderr, exitCode] = await Promise.all([
    new Response(proc.stdout).text(),
    new Response(proc.stderr).text(),
    proc.exited,
  ]);
  if (exitCode !== 0) {
    const trimmed = stderr.trim() || `gh exited with status ${exitCode}`;
    if (/rate limit/i.test(trimmed)) {
      throw new GitHubFetchError("GitHub API rate limit exceeded");
    }
    if (/not logged in|authentication|401/i.test(trimmed)) {
      throw new GitHubFetchError("GitHub CLI is not authenticated (run `gh auth login`)");
    }
    throw new GitHubFetchError(`GitHub request failed for ${endpoint}: ${trimmed.split("\n")[0]}`);
  }
  try {
    return JSON.parse(stdout) as T;
  } catch {
    throw new GitHubFetchError(`Invalid JSON returned by gh for ${endpoint}`);
  }
}

interface RawRepoResponse {
  readonly full_name: string;
  readonly name: string;
  readonly default_branch?: string;
  readonly archived?: boolean;
  readonly has_issues?: boolean;
  readonly html_url: string;
}

interface RawRunsResponse {
  readonly workflow_runs?: readonly {
    readonly id: number;
    readonly workflow_id?: number;
    readonly name?: string;
    readonly head_branch?: string;
    readonly event?: string;
    readonly status?: string;
    readonly conclusion?: string | null;
    readonly html_url: string;
    readonly updated_at?: string;
    readonly created_at?: string;
    readonly run_number?: number;
    readonly head_sha?: string;
  }[];
}

interface RawIssueResponse {
  readonly number: number;
  readonly title?: string;
  readonly body?: string | null;
  readonly state?: string;
  readonly html_url: string;
  readonly updated_at?: string;
  readonly created_at?: string;
  readonly user?: { readonly login?: string } | null;
  readonly pull_request?: unknown;
  readonly labels?: readonly ({ readonly name?: string } | string)[];
}

export async function fetchRepoSnapshotWithGh(repoFullName: string): Promise<RepoSnapshot> {
  const rawRepo = await runGhApi<RawRepoResponse>(`repos/${repoFullName}`);
  const repo: GitHubRepoMeta = {
    fullName: rawRepo.full_name,
    name: rawRepo.name,
    defaultBranch: rawRepo.default_branch ?? "main",
    archived: Boolean(rawRepo.archived),
    htmlUrl: rawRepo.html_url,
  };

  if (repo.archived) {
    return { repo, runs: [], issues: [] };
  }

  const branchParam = encodeURIComponent(repo.defaultBranch);
  const [rawRuns, rawIssues] = await Promise.all([
    runGhApi<RawRunsResponse>(`repos/${repoFullName}/actions/runs?branch=${branchParam}&per_page=30`),
    // GitHub answers this with an error when a repository has issues turned off.
    rawRepo.has_issues === false
      ? []
      : runGhApi<readonly RawIssueResponse[]>(
          `repos/${repoFullName}/issues?state=open&sort=updated&direction=desc&per_page=30`,
        ),
  ]);

  const runs: GitHubWorkflowRun[] = (rawRuns.workflow_runs ?? []).map(run => ({
    id: run.id,
    workflowId: run.workflow_id ?? 0,
    name: run.name ?? "CI",
    headBranch: run.head_branch ?? "",
    event: run.event ?? "",
    status: run.status ?? "",
    conclusion: run.conclusion ?? null,
    htmlUrl: run.html_url,
    updatedAt: run.updated_at ?? run.created_at ?? "",
    runNumber: run.run_number ?? 0,
    headSha: run.head_sha,
  }));

  const issues: GitHubIssue[] = rawIssues.map(issue => ({
    number: issue.number,
    title: issue.title ?? "",
    body: issue.body ?? "",
    state: issue.state ?? "open",
    htmlUrl: issue.html_url,
    updatedAt: issue.updated_at ?? issue.created_at ?? "",
    authorLogin: issue.user?.login ?? "",
    isPullRequest: issue.pull_request !== undefined,
    labels: (issue.labels ?? [])
      .map(label => (typeof label === "string" ? label : label.name ?? ""))
      .filter(Boolean),
  }));

  const hasPotentialFailure = runs.some(
    r =>
      r.headBranch === repo.defaultBranch
      && r.status === "completed"
      && r.event !== "pull_request"
      && r.event !== "pull_request_target"
      && (r.conclusion === "failure" || r.conclusion === "timed_out" || r.conclusion === "action_required"),
  );
  let activeWorkflowIds: ReadonlySet<number> | undefined;
  if (hasPotentialFailure) {
    const rawWfs = await runGhApi<{ readonly workflows?: readonly { readonly id: number; readonly state?: string }[] }>(
      `repos/${repoFullName}/actions/workflows`,
    );
    activeWorkflowIds = new Set(
      (rawWfs.workflows ?? []).filter(w => w.state === "active").map(w => w.id),
    );
  }

  return { repo, runs, issues, activeWorkflowIds };
}
