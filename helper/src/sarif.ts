import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative, sep } from "node:path";
import type { RawAnalyzerFinding } from "./types";

interface SarifSuppression {
  readonly status?: string;
}

interface SarifResult {
  readonly ruleId?: string;
  readonly level?: string;
  readonly message?: { readonly text?: string };
  readonly suppressions?: readonly SarifSuppression[];
  readonly locations?: readonly {
    readonly physicalLocation?: {
      readonly artifactLocation?: { readonly uri?: string };
      readonly region?: { readonly startLine?: number };
    };
  }[];
}

interface SarifRun {
  readonly tool?: {
    readonly driver?: {
      readonly rules?: readonly {
        readonly id?: string;
        readonly defaultConfiguration?: { readonly level?: string };
      }[];
    };
  };
  readonly results?: readonly SarifResult[];
}

interface SarifLog {
  readonly runs?: readonly SarifRun[];
}

const SKIP_DIRS = new Set([".git", "node_modules", "bin", "obj", ".idea", ".vs", "dist-chrome"]);

function normalizeUri(uri: string | undefined): string {
  if (!uri) return "(unknown file)";
  return uri.replace(/^file:\/\/\/?/, "").replace(/\\/g, "/");
}

function resolveLevel(result: SarifResult, ruleLevels: ReadonlyMap<string, string>): "error" | "warning" | null {
  const raw = (result.level ?? (result.ruleId ? ruleLevels.get(result.ruleId) : undefined) ?? "warning").toLowerCase();
  if (raw === "error") return "error";
  if (raw === "warning") return "warning";
  return null;
}

/**
 * Pure SARIF v2.1 parser. Ignores suppressed results and note/none findings.
 */
export function parseSarifDocument(
  jsonText: string,
  repoFullName: string,
  observedAt: string,
  sourceUrl: string,
): readonly RawAnalyzerFinding[] {
  let parsed: SarifLog;
  try {
    parsed = JSON.parse(jsonText) as SarifLog;
  } catch {
    return [];
  }
  if (!Array.isArray(parsed.runs)) return [];

  const findings: RawAnalyzerFinding[] = [];
  for (const run of parsed.runs) {
    const ruleLevels = new Map<string, string>();
    for (const rule of run.tool?.driver?.rules ?? []) {
      if (rule.id && rule.defaultConfiguration?.level) {
        ruleLevels.set(rule.id, rule.defaultConfiguration.level);
      }
    }
    for (const result of run.results ?? []) {
      if (!result.ruleId) continue;
      if (Array.isArray(result.suppressions) && result.suppressions.length > 0) continue;
      const level = resolveLevel(result, ruleLevels);
      if (!level) continue;
      const physical = result.locations?.[0]?.physicalLocation;
      const filePath = normalizeUri(physical?.artifactLocation?.uri);
      const line = typeof physical?.region?.startLine === "number" ? physical.region.startLine : undefined;
      findings.push({
        repoFullName,
        ruleId: result.ruleId,
        message: (result.message?.text ?? result.ruleId).trim(),
        filePath,
        line,
        level,
        observedAt,
        sourceUrl,
      });
    }
  }
  return findings;
}

function findSarifFiles(dir: string, depth: number, maxDepth: number, out: string[]): void {
  if (depth > maxDepth) return;
  let entries;
  try {
    entries = readdirSync(dir, { withFileTypes: true });
  } catch {
    return;
  }
  for (const entry of entries) {
    if (entry.isDirectory()) {
      if (SKIP_DIRS.has(entry.name)) continue;
      findSarifFiles(join(dir, entry.name), depth + 1, maxDepth, out);
    } else if (entry.isFile() && entry.name.endsWith(".sarif")) {
      out.push(join(dir, entry.name));
    }
  }
}

/**
 * Reads existing .sarif files already on disk in a local repo checkout without running any build.
 */
export function scanLocalSarifFiles(
  repoDir: string,
  repoFullName: string,
  repoHtmlUrl: string,
): readonly RawAnalyzerFinding[] {
  if (!existsSync(repoDir)) return [];
  const files: string[] = [];
  findSarifFiles(repoDir, 0, 3, files);
  files.sort();

  const findings: RawAnalyzerFinding[] = [];
  for (const file of files) {
    try {
      const stat = statSync(file);
      const rel = relative(repoDir, file).split(sep).join("/");
      const text = readFileSync(file, "utf8");
      const observedAt = stat.mtime.toISOString();
      const sourceUrl = `${repoHtmlUrl}#sarif:${encodeURIComponent(rel)}`;
      findings.push(...parseSarifDocument(text, repoFullName, observedAt, sourceUrl));
    } catch {
      // Unreadable SARIF file is skipped; GitHub sources remain intact.
    }
  }
  return findings;
}
