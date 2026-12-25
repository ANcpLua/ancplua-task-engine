import { describe, expect, test } from "bun:test";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import Ajv2020 from "ajv/dist/2020";
import { parseImport } from "../../src/envelope";

const repoRoot = join(import.meta.dir, "../../..");
const golden = readFileSync(join(repoRoot, "fixtures/golden/task-export.json"), "utf8");
const schema = (name: string): object => JSON.parse(readFileSync(join(repoRoot, "schemas", name), "utf8")) as object;

function exportValidator() {
  const ajv = new Ajv2020({ strict: true, allErrors: true });
  ajv.addSchema(schema("task-envelope.schema.json"));
  return ajv.compile(schema("task-export.schema.json"));
}

describe("the engine's golden export", () => {
  test("is valid against schemas/task-export.schema.json", () => {
    const validate = exportValidator();
    const valid = validate(JSON.parse(golden));
    expect(validate.errors ?? []).toEqual([]);
    expect(valid).toBe(true);
  });

  test("imports with every envelope and its full prompt", () => {
    const result = parseImport(golden);
    if (!result.ok) throw new Error(result.error);
    expect(result.envelopes.map(e => e.task.readableKey).sort()).toEqual([
      "fixture-repo/FP0101",
      "fixture-repo/FP0302/unsafe-guard-acceptance",
      "fixture-repo/TEST-FAIL",
    ]);
    const fp0302 = result.envelopes.find(e => e.task.ruleId === "FP0302")!;
    expect(fp0302.task.findings).toHaveLength(3);
    expect(fp0302.task.promptMarkdown).toContain("src/Ränge/Größen.cs");
    expect(fp0302.task.promptMarkdown).toContain("日本語");
  });

  test("a single envelope imports too", () => {
    const one = (JSON.parse(golden) as { envelopes: unknown[] }).envelopes[0];
    const result = parseImport(JSON.stringify(one));
    expect(result.ok && result.envelopes.length).toBe(1);
  });
});

describe("validation agrees with the JSON Schema on broken input", () => {
  const cases: [string, (doc: any) => void, string][] = [
    ["unknown schema version", d => { d.envelopes[0].schemaVersion = 2; }, "schemaVersion"],
    ["missing prompt", d => { delete d.envelopes[0].task.promptMarkdown; }, "promptMarkdown is missing"],
    ["extra field", d => { d.envelopes[0].task.injected = "<img src=x onerror=alert(1)>"; }, "injected is not part"],
    ["bad task id", d => { d.envelopes[0].task.taskId = "XYZ"; }, "taskId"],
    ["short id from another task", d => { d.envelopes[0].task.shortId = "ffffffffffff"; }, "shortId"],
    ["no findings", d => { d.envelopes[0].task.findings = []; }, "findings needs at least 1"],
    ["bad severity", d => { d.envelopes[0].task.findings[0].severity = "fatal"; }, "severity"],
    ["foreign generator", d => { d.envelopes[0].generator.name = "someone-else"; }, "generator.name"],
    ["empty tool name", d => { d.envelopes[0].run.tool.name = ""; }, "tool.name"],
  ];
  for (const [name, mutate, message] of cases) {
    test(name, () => {
      const doc = JSON.parse(golden);
      mutate(doc);
      const result = parseImport(JSON.stringify(doc));
      expect(result.ok).toBe(false);
      if (!result.ok) expect(result.error).toContain(message);
      // The short id rule is ours alone; JSON Schema cannot relate two fields.
      if (name !== "short id from another task") expect(exportValidator()(doc)).toBe(false);
    });
  }

  test("text that is not JSON or not ours is refused", () => {
    expect(parseImport("not json").ok).toBe(false);
    expect(parseImport('{"kind":"something-else"}').ok).toBe(false);
  });
});
