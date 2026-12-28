export type SourceKind = "ci-failure" | "open-issue" | "analyzer-finding";

export interface SuggestionCard {
  readonly id: string;
  readonly kind: SourceKind;
  readonly repo: string;
  readonly repoFullName: string;
  readonly title: string;
  readonly provenance: string;
  readonly sourceUrl: string;
  readonly observedAt: string;
  readonly caseCount?: number;
  readonly promptMarkdown: string;
}

export type SuggestionsResponse =
  | {
      readonly status: "ok";
      readonly checkedAt: string;
      readonly repoCount: number;
      readonly totalCandidates: number;
      readonly cards: readonly SuggestionCard[];
      /** The cards behind the first ones, best first, so a removed card can be replaced without a request. */
      readonly next?: readonly SuggestionCard[];
    }
  | {
      readonly status: "error";
      readonly checkedAt: string;
      readonly reason: string;
    };

export interface GitHubRepoMeta {
  readonly fullName: string;
  readonly name: string;
  readonly defaultBranch: string;
  readonly archived: boolean;
  readonly htmlUrl: string;
}

export interface GitHubWorkflowRun {
  readonly id: number;
  readonly workflowId: number;
  readonly name: string;
  readonly headBranch: string;
  readonly event: string;
  readonly status: string;
  readonly conclusion: string | null;
  readonly htmlUrl: string;
  readonly updatedAt: string;
  readonly runNumber: number;
  readonly headSha?: string;
}

export interface GitHubIssue {
  readonly number: number;
  readonly title: string;
  readonly body: string;
  readonly state: string;
  readonly htmlUrl: string;
  readonly updatedAt: string;
  readonly authorLogin: string;
  readonly isPullRequest: boolean;
  readonly labels: readonly string[];
}

export interface RawAnalyzerFinding {
  readonly repoFullName: string;
  readonly ruleId: string;
  readonly message: string;
  readonly filePath: string;
  readonly line?: number;
  readonly level: "error" | "warning";
  readonly observedAt: string;
  readonly sourceUrl: string;
}

export interface Candidate {
  readonly id: string;
  readonly kind: SourceKind;
  readonly repo: string;
  readonly repoFullName: string;
  readonly title: string;
  readonly provenance: string;
  readonly sourceUrl: string;
  readonly observedAt: string;
  readonly caseCount?: number;
  readonly quoteLines: readonly string[];
}
