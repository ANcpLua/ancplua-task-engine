import { existsSync, readFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";

const REPO_NAME_RE = /^[A-Za-z0-9._-]+(?:\/[A-Za-z0-9._-]+)?$/;

function normalizeRepoToken(token: string, defaultOwner: string): string | null {
  const cleaned = token
    .replace(/[`'"()[\]]/g, "")
    .replace(/^the\s+/i, "")
    .replace(/[.,;:]+$/g, "")
    .trim();
  if (!cleaned || !REPO_NAME_RE.test(cleaned)) return null;
  if (cleaned.includes("/")) return cleaned;
  return `${defaultOwner}/${cleaned}`;
}

function splitListClause(clause: string, defaultOwner: string): string[] {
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
 * Extracts active repositories from the "## Working radius" section of agents.md.
 * Reads the active list after "leaving <N> active:" and any trailing "plus the <a> and <b>" clause.
 */
export function parseWorkingRadius(markdown: string, defaultOwner = "ANcpLua"): readonly string[] {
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

export interface LoadReposOptions {
  readonly envRepos?: string;
  readonly agentsMdPath?: string;
  readonly defaultOwner?: string;
}

export function defaultAgentsMdPath(): string {
  return join(homedir(), ".local", "share", "chezmoi", "docs", "mac", "agents.md");
}

export function loadActiveRepos(options: LoadReposOptions = {}): readonly string[] {
  const owner = options.defaultOwner ?? process.env.TASK_ENGINE_OWNER ?? "ANcpLua";
  const envRepos = options.envRepos ?? process.env.TASK_ENGINE_REPOS;
  if (envRepos && envRepos.trim().length > 0) {
    return splitListClause(envRepos, owner);
  }
  const path = options.agentsMdPath ?? process.env.TASK_ENGINE_AGENTS_MD ?? defaultAgentsMdPath();
  if (!existsSync(path)) {
    throw new Error(`Active repository list not found at ${path}. Set TASK_ENGINE_REPOS or TASK_ENGINE_AGENTS_MD.`);
  }
  const repos = parseWorkingRadius(readFileSync(path, "utf8"), owner);
  if (repos.length === 0) {
    throw new Error(`Could not parse any active repositories from ${path}.`);
  }
  return repos;
}
