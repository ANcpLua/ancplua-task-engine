import { existsSync, readFileSync } from "node:fs";

const REPO_NAME_RE = /^[A-Za-z0-9._-]+(?:\/[A-Za-z0-9._-]+)?$/;

export const DEFAULT_DISCOVERED_REPO_LIMIT = 10;

export const GH_NOT_INSTALLED_MESSAGE =
  "GitHub CLI (gh) is not installed. Install it from https://cli.github.com and run `gh auth login`.";

export const GH_NOT_SIGNED_IN_MESSAGE =
  "GitHub CLI is not signed in. Run `gh auth login` and try again.";

export interface GhExecResult {
  readonly exitCode: number;
  readonly stdout: string;
  readonly stderr: string;
  readonly notFound?: boolean;
}

export type GhExec = (args: readonly string[]) => Promise<GhExecResult>;

export function formatGhSpawnError(error: unknown): string | null {
  if (!error || typeof error !== "object") return null;
  const code = (error as { readonly code?: unknown }).code;
  const message = error instanceof Error ? error.message : String(error);
  if (code === "ENOENT" || /\bENOENT\b|Executable not found/i.test(message)) {
    return GH_NOT_INSTALLED_MESSAGE;
  }
  return null;
}

export async function defaultExecGh(args: readonly string[]): Promise<GhExecResult> {
  let proc: ReturnType<typeof Bun.spawn>;
  try {
    proc = Bun.spawn(["gh", ...args], {
      stdout: "pipe",
      stderr: "pipe",
    });
  } catch (error) {
    if (formatGhSpawnError(error)) {
      return { exitCode: -1, stdout: "", stderr: "", notFound: true };
    }
    throw error;
  }
  const [stdout, stderr, exitCode] = await Promise.all([
    new Response(proc.stdout as ReadableStream).text(),
    new Response(proc.stderr as ReadableStream).text(),
    proc.exited,
  ]);
  return { exitCode, stdout, stderr };
}

function normalizeRepoToken(token: string, defaultOwner?: string): string | null {
  const cleaned = token
    .replace(/[`'"()[\]]/g, "")
    .replace(/^the\s+/i, "")
    .replace(/[.,;:]+$/g, "")
    .trim();
  if (!cleaned || !REPO_NAME_RE.test(cleaned)) return null;
  if (cleaned.includes("/")) return cleaned;
  const owner = defaultOwner?.trim();
  if (!owner) {
    throw new Error(
      `Repository "${cleaned}" has no owner prefix. Use owner/repo or set TASK_ENGINE_OWNER.`,
    );
  }
  return `${owner}/${cleaned}`;
}

function splitListClause(clause: string, defaultOwner?: string): string[] {
  const withoutParens = clause.replace(/\([^)]*\)/g, " ");
  const parts = withoutParens
    .split(/\s*,\s*|\s+\band\b\s+/i)
    .map(part => part.trim())
    .filter(Boolean);
  const repos: string[] = [];
  for (const part of parts) {
    const normalized = normalizeRepoToken(part, defaultOwner);
    if (normalized) repos.push(normalized);
  }
  return repos;
}

/**
 * Extracts active repositories from the "## Working radius" section of an agents.md file.
 * Reads the active list after "leaving <N> active:" and any trailing "plus the <a> and <b>" clause.
 */
export function parseWorkingRadius(markdown: string, defaultOwner?: string): readonly string[] {
  const headingMatch = /^##\s+Working radius\s*$/im.exec(markdown);
  if (!headingMatch) return [];
  const afterHeading = markdown.slice(headingMatch.index + headingMatch[0].length);
  const nextHeading = /^##\s+/m.exec(afterHeading);
  const section = (nextHeading ? afterHeading.slice(0, nextHeading.index) : afterHeading).replace(/\s+/g, " ");

  const leavingMatches = Array.from(section.matchAll(/leaving\s+\d+\s+active:\s*(.+?)(?:\.(?:\s|$)|$)/gi));
  const lastMatch = leavingMatches.at(-1);
  if (!lastMatch?.[1]) return [];

  const sentence = lastMatch[1];
  const [mainClause, ...restClauses] = sentence.split(";");
  const seen = new Set<string>();
  const out: string[] = [];
  const pushAll = (items: readonly string[]): void => {
    for (const item of items) {
      const key = item.toLowerCase();
      if (!seen.has(key)) {
        seen.add(key);
        out.push(item);
      }
    }
  };

  if (mainClause) pushAll(splitListClause(mainClause, defaultOwner));

  for (const extra of restClauses) {
    const plusMatch = /\bplus\s+(?:the\s+)?([^,]+?)(?:,\s*which\b|$)/i.exec(extra);
    if (plusMatch?.[1]) {
      pushAll(splitListClause(plusMatch[1], defaultOwner));
    }
  }

  return out;
}

interface RawOwnedRepo {
  readonly full_name?: string;
  readonly archived?: boolean;
  readonly fork?: boolean;
}

export interface DiscoverReposOptions {
  readonly execGh?: GhExec;
  readonly limit?: number;
}

/**
 * Lists up to `limit` (default 10) recently pushed, non-archived, non-fork repositories
 * owned by the currently signed-in `gh` user.
 */
export async function discoverOwnedReposWithGh(options: DiscoverReposOptions = {}): Promise<readonly string[]> {
  const execGh = options.execGh ?? defaultExecGh;
  const limit = options.limit ?? DEFAULT_DISCOVERED_REPO_LIMIT;
  const endpoint = "user/repos?affiliation=owner&sort=pushed&direction=desc&per_page=100";
  const result = await execGh(["api", endpoint]);

  if (result.notFound) {
    throw new Error(GH_NOT_INSTALLED_MESSAGE);
  }
  if (result.exitCode !== 0) {
    const trimmed = result.stderr.trim() || `gh exited with status ${result.exitCode}`;
    if (/not logged in|authentication|gh auth login|401/i.test(trimmed)) {
      throw new Error(GH_NOT_SIGNED_IN_MESSAGE);
    }
    if (/rate limit/i.test(trimmed)) {
      throw new Error("GitHub API rate limit exceeded. Wait a few minutes or check `gh auth status`.");
    }
    throw new Error(
      `Could not list your GitHub repositories via \`gh\`: ${trimmed.split("\n")[0]}. Check \`gh auth status\` or set TASK_ENGINE_REPOS=owner/repo.`,
    );
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(result.stdout);
  } catch {
    throw new Error("Unexpected response from `gh api user/repos`. Check `gh auth status` and try again.");
  }
  if (!Array.isArray(parsed)) {
    throw new Error("Unexpected response from `gh api user/repos`. Check `gh auth status` and try again.");
  }

  const seen = new Set<string>();
  const repos: string[] = [];
  for (const entry of parsed as readonly RawOwnedRepo[]) {
    if (entry.archived || entry.fork) continue;
    const fullName = typeof entry.full_name === "string" ? entry.full_name.trim() : "";
    if (!fullName || !fullName.includes("/")) continue;
    const key = fullName.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    repos.push(fullName);
    if (repos.length >= limit) break;
  }

  if (repos.length === 0) {
    throw new Error(
      "No active owned GitHub repositories found (forks and archived repos are skipped). Create a repository or set TASK_ENGINE_REPOS=owner/repo.",
    );
  }

  return repos;
}

export interface ResolveReposOptions {
  readonly env?: Readonly<Record<string, string | undefined>>;
  readonly envRepos?: string;
  readonly agentsMdPath?: string;
  readonly defaultOwner?: string;
  readonly execGh?: GhExec;
  readonly limit?: number;
}

/**
 * Resolves the repositories to inspect:
 * 1. TASK_ENGINE_REPOS (comma-separated list) when set
 * 2. TASK_ENGINE_AGENTS_MD (`## Working radius` parser) when set
 * 3. Otherwise, up to 10 recently pushed owned non-archived non-fork repos of the signed-in `gh` user
 */
export async function resolveActiveRepos(options: ResolveReposOptions = {}): Promise<readonly string[]> {
  const env = options.env ?? process.env;
  const owner = (options.defaultOwner ?? env.TASK_ENGINE_OWNER ?? "").trim() || undefined;
  const envRepos = (options.envRepos ?? env.TASK_ENGINE_REPOS ?? "").trim();

  if (envRepos.length > 0) {
    const repos = splitListClause(envRepos, owner);
    if (repos.length === 0) {
      throw new Error(
        "TASK_ENGINE_REPOS did not contain any valid repository names. Example: TASK_ENGINE_REPOS=owner/repo-a,owner/repo-b.",
      );
    }
    return repos;
  }

  const agentsPath = (options.agentsMdPath ?? env.TASK_ENGINE_AGENTS_MD ?? "").trim();
  if (agentsPath.length > 0) {
    if (!existsSync(agentsPath)) {
      throw new Error(
        `File named in TASK_ENGINE_AGENTS_MD was not found: ${agentsPath}. Fix the path or unset TASK_ENGINE_AGENTS_MD to use your signed-in GitHub repositories.`,
      );
    }
    const repos = parseWorkingRadius(readFileSync(agentsPath, "utf8"), owner);
    if (repos.length === 0) {
      throw new Error(
        `No active repositories found in ${agentsPath}. Check the file or set TASK_ENGINE_REPOS=owner/repo.`,
      );
    }
    return repos;
  }

  return discoverOwnedReposWithGh({ execGh: options.execGh, limit: options.limit });
}
