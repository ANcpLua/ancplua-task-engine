/**
 * The TaskEnvelope contract (schemas/task-envelope.schema.json) and its validation. The engine writes
 * these files; everything in them is untrusted text, shown with textContent only.
 */

export type Severity = "error" | "warning" | "note";

export interface Location {
  readonly path: string;
  readonly startLine: number;
  readonly startColumn: number | null;
  readonly endLine: number | null;
  readonly endColumn: number | null;
}

export interface EnvelopeFinding {
  readonly findingId: string;
  readonly ruleId: string;
  readonly defectKind: string;
  readonly severity: Severity;
  readonly message: string;
  readonly location: Location;
  readonly anchor: string | null;
  readonly fingerprint: string | null;
}

export interface TaskEnvelope {
  readonly schemaVersion: 1;
  readonly kind: "ancplua.task-envelope";
  readonly generator: { readonly name: "ancplua-task-engine"; readonly version: string };
  readonly repository: { readonly host: string; readonly owner: string; readonly name: string; readonly id: number; readonly stableId: string };
  readonly baseCommit: string;
  readonly run: {
    readonly runKey: string;
    readonly complete: boolean;
    readonly tool: { readonly name: string; readonly version: string };
    readonly inputs: readonly { readonly name: string; readonly sha256: string }[];
  };
  readonly task: {
    readonly taskId: string;
    readonly shortId: string;
    readonly readableKey: string;
    readonly ruleId: string;
    readonly defectKind: string;
    readonly scopeKey: string;
    readonly title: string;
    readonly evidenceHash: string;
    readonly findings: readonly EnvelopeFinding[];
    readonly acceptanceCriteria: readonly string[];
    readonly promptMarkdown: string;
  };
}

export type ParseResult =
  | { readonly ok: true; readonly envelopes: readonly TaskEnvelope[] }
  | { readonly ok: false; readonly error: string };

const HASH = /^[0-9a-f]{64}$/;
const COMMIT = /^[0-9a-f]{40}$/;
const SHORT = /^[0-9a-f]{12}$/;

class Invalid extends Error {}

type Json = Record<string, unknown>;

function object(value: unknown, path: string, keys: readonly string[]): Json {
  if (typeof value !== "object" || value === null || Array.isArray(value)) throw new Invalid(`${path} must be an object`);
  const record = value as Json;
  for (const key of keys) if (!(key in record)) throw new Invalid(`${path}.${key} is missing`);
  for (const key of Object.keys(record)) if (!keys.includes(key)) throw new Invalid(`${path}.${key} is not part of schema version 1`);
  return record;
}

function text(value: unknown, path: string, pattern?: RegExp, allowEmpty = false): string {
  if (typeof value !== "string") throw new Invalid(`${path} must be a string`);
  if (!allowEmpty && value.length === 0) throw new Invalid(`${path} must not be empty`);
  if (pattern && !pattern.test(value)) throw new Invalid(`${path} has an unexpected format`);
  return value;
}

function nullableText(value: unknown, path: string): string | null {
  return value === null ? null : text(value, path, undefined, true);
}

function integer(value: unknown, path: string, minimum: number): number {
  if (typeof value !== "number" || !Number.isInteger(value) || value < minimum) throw new Invalid(`${path} must be an integer of at least ${minimum}`);
  return value;
}

function nullableInteger(value: unknown, path: string): number | null {
  return value === null ? null : integer(value, path, 1);
}

function list<T>(value: unknown, path: string, item: (value: unknown, path: string) => T, minimum = 0): T[] {
  if (!Array.isArray(value)) throw new Invalid(`${path} must be an array`);
  if (value.length < minimum) throw new Invalid(`${path} needs at least ${minimum} item(s)`);
  return value.map((entry, index) => item(entry, `${path}[${index}]`));
}

function constant<T extends string | number>(value: unknown, expected: T, path: string): T {
  if (value !== expected) throw new Invalid(`${path} must be ${JSON.stringify(expected)}, not ${JSON.stringify(value)}`);
  return expected;
}

function finding(value: unknown, path: string): EnvelopeFinding {
  const f = object(value, path, ["findingId", "ruleId", "defectKind", "severity", "message", "location", "anchor", "fingerprint"]);
  const severity = f.severity;
  if (severity !== "error" && severity !== "warning" && severity !== "note") throw new Invalid(`${path}.severity must be error, warning or note`);
  const l = object(f.location, `${path}.location`, ["path", "startLine", "startColumn", "endLine", "endColumn"]);
  return {
    findingId: text(f.findingId, `${path}.findingId`, HASH),
    ruleId: text(f.ruleId, `${path}.ruleId`),
    defectKind: text(f.defectKind, `${path}.defectKind`),
    severity,
    message: text(f.message, `${path}.message`),
    location: {
      path: text(l.path, `${path}.location.path`),
      startLine: integer(l.startLine, `${path}.location.startLine`, 1),
      startColumn: nullableInteger(l.startColumn, `${path}.location.startColumn`),
      endLine: nullableInteger(l.endLine, `${path}.location.endLine`),
      endColumn: nullableInteger(l.endColumn, `${path}.location.endColumn`),
    },
    anchor: nullableText(f.anchor, `${path}.anchor`),
    fingerprint: nullableText(f.fingerprint, `${path}.fingerprint`),
  };
}

function generator(value: unknown, path: string): TaskEnvelope["generator"] {
  const g = object(value, path, ["name", "version"]);
  return { name: constant(g.name, "ancplua-task-engine", `${path}.name`), version: text(g.version, `${path}.version`) };
}

/** Validates one envelope against schema version 1, with a message naming the first wrong field. */
export function validateEnvelope(value: unknown, path = "envelope"): TaskEnvelope {
  const e = object(value, path, ["schemaVersion", "kind", "generator", "repository", "baseCommit", "run", "task"]);
  constant(e.schemaVersion, 1, `${path}.schemaVersion`);
  constant(e.kind, "ancplua.task-envelope", `${path}.kind`);
  const r = object(e.repository, `${path}.repository`, ["host", "owner", "name", "id", "stableId"]);
  const run = object(e.run, `${path}.run`, ["runKey", "complete", "tool", "inputs"]);
  if (typeof run.complete !== "boolean") throw new Invalid(`${path}.run.complete must be a boolean`);
  const tool = object(run.tool, `${path}.run.tool`, ["name", "version"]);
  const t = object(e.task, `${path}.task`, [
    "taskId", "shortId", "readableKey", "ruleId", "defectKind", "scopeKey", "title", "evidenceHash", "findings", "acceptanceCriteria", "promptMarkdown",
  ]);
  const taskId = text(t.taskId, `${path}.task.taskId`, HASH);
  const shortId = text(t.shortId, `${path}.task.shortId`, SHORT);
  if (!taskId.startsWith(shortId)) throw new Invalid(`${path}.task.shortId is not the start of the task id`);
  return {
    schemaVersion: 1,
    kind: "ancplua.task-envelope",
    generator: generator(e.generator, `${path}.generator`),
    repository: {
      host: text(r.host, `${path}.repository.host`),
      owner: text(r.owner, `${path}.repository.owner`),
      name: text(r.name, `${path}.repository.name`),
      id: integer(r.id, `${path}.repository.id`, 1),
      stableId: text(r.stableId, `${path}.repository.stableId`),
    },
    baseCommit: text(e.baseCommit, `${path}.baseCommit`, COMMIT),
    run: {
      runKey: text(run.runKey, `${path}.run.runKey`, HASH),
      complete: run.complete,
      tool: { name: text(tool.name, `${path}.run.tool.name`, undefined, true), version: text(tool.version, `${path}.run.tool.version`, undefined, true) },
      inputs: list(run.inputs, `${path}.run.inputs`, (input, at) => {
        const i = object(input, at, ["name", "sha256"]);
        return { name: text(i.name, `${at}.name`), sha256: text(i.sha256, `${at}.sha256`, HASH) };
      }),
    },
    task: {
      taskId,
      shortId,
      readableKey: text(t.readableKey, `${path}.task.readableKey`),
      ruleId: text(t.ruleId, `${path}.task.ruleId`),
      defectKind: text(t.defectKind, `${path}.task.defectKind`),
      scopeKey: text(t.scopeKey, `${path}.task.scopeKey`, undefined, true),
      title: text(t.title, `${path}.task.title`),
      evidenceHash: text(t.evidenceHash, `${path}.task.evidenceHash`, HASH),
      findings: list(t.findings, `${path}.task.findings`, finding, 1),
      acceptanceCriteria: list(t.acceptanceCriteria, `${path}.task.acceptanceCriteria`, (c, at) => text(c, at), 1),
      promptMarkdown: text(t.promptMarkdown, `${path}.task.promptMarkdown`),
    },
  };
}

/** Accepts what `task-engine export` writes (a TaskExport) or a single TaskEnvelope. */
export function parseImport(json: string): ParseResult {
  let value: unknown;
  try {
    value = JSON.parse(json);
  } catch (error) {
    return { ok: false, error: `Not JSON: ${error instanceof Error ? error.message : String(error)}` };
  }
  try {
    const kind = typeof value === "object" && value !== null ? (value as Json).kind : undefined;
    if (kind === "ancplua.task-export") {
      const x = object(value, "export", ["schemaVersion", "kind", "generator", "envelopes"]);
      constant(x.schemaVersion, 1, "export.schemaVersion");
      generator(x.generator, "export.generator");
      return { ok: true, envelopes: list(x.envelopes, "export.envelopes", validateEnvelope) };
    }
    if (kind === "ancplua.task-envelope") return { ok: true, envelopes: [validateEnvelope(value)] };
    return { ok: false, error: `Unknown kind ${JSON.stringify(kind)}: expected an ancplua task export or task envelope.` };
  } catch (error) {
    if (error instanceof Invalid) return { ok: false, error: error.message };
    throw error;
  }
}
