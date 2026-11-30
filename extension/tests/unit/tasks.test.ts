import { describe, expect, test } from "bun:test";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { parseImport, type TaskEnvelope } from "../../src/envelope";
import { adoptPending, emptyState, importEnvelopes, keepCurrent, promptFor, removeTask, resetDraft, setDraft } from "../../src/tasks";

const golden = readFileSync(join(import.meta.dir, "../../../fixtures/golden/task-export.json"), "utf8");
const parsed = parseImport(golden);
if (!parsed.ok) throw new Error(parsed.error);
const envelopes = parsed.envelopes;
const first = envelopes[0]!;
const id = first.task.taskId;
const now = new Date("2026-11-30T12:00:00Z");

function withNewEvidence(envelope: TaskEnvelope): TaskEnvelope {
  return { ...envelope, task: { ...envelope.task, evidenceHash: "f".repeat(64), promptMarkdown: `${envelope.task.promptMarkdown}\nNew evidence.` } };
}

describe("import rules", () => {
  test("new envelopes are stored", () => {
    const { state, report } = importEnvelopes(emptyState, envelopes, now);
    expect(report).toEqual({ added: 3, unchanged: 0, updatesPending: 0 });
    expect(Object.keys(state.tasks)).toHaveLength(3);
  });

  test("importing the same file again is a no-op", () => {
    const once = importEnvelopes(emptyState, envelopes, now).state;
    const { state, report } = importEnvelopes(once, envelopes, now);
    expect(report).toEqual({ added: 0, unchanged: 3, updatesPending: 0 });
    expect(state).toEqual(once);
  });

  test("different evidence for a known task waits for review and never replaces silently", () => {
    const once = importEnvelopes(emptyState, [first], now).state;
    const { state, report } = importEnvelopes(once, [withNewEvidence(first)], now);
    expect(report.updatesPending).toBe(1);
    expect(state.tasks[id]!.envelope).toEqual(first);
    expect(state.tasks[id]!.pending?.task.evidenceHash).toBe("f".repeat(64));
    expect(importEnvelopes(state, [withNewEvidence(first)], now).report.unchanged).toBe(1);
  });

  test("use new replaces the envelope and marks an existing draft stale; keep current drops the update", () => {
    let state = importEnvelopes(emptyState, [first], now).state;
    state = setDraft(state, id, "My edited prompt");
    state = importEnvelopes(state, [withNewEvidence(first)], now).state;

    const adopted = adoptPending(state, id).tasks[id]!;
    expect(adopted.envelope.task.evidenceHash).toBe("f".repeat(64));
    expect(adopted.draftStale).toBe(true);
    expect(promptFor(adopted)).toBe("My edited prompt");

    const kept = keepCurrent(state, id).tasks[id]!;
    expect(kept.envelope).toEqual(first);
    expect(kept.pending).toBeNull();
  });
});

test("a changed prompt with the same evidence and commit is an update, not a duplicate", () => {
  const once = importEnvelopes(emptyState, [first], now).state;
  const changed = { ...first, task: { ...first.task, promptMarkdown: `${first.task.promptMarkdown}\nOne more criterion.` } };
  const { report } = importEnvelopes(once, [changed], now);
  expect(report.updatesPending).toBe(1);
});

describe("drafts", () => {
  test("a draft never changes the envelope, and reset returns to the engine prompt", () => {
    let state = importEnvelopes(emptyState, [first], now).state;
    state = setDraft(state, id, "Shorter prompt");
    expect(state.tasks[id]!.envelope).toEqual(first);
    expect(promptFor(state.tasks[id]!)).toBe("Shorter prompt");
    state = resetDraft(state, id);
    expect(promptFor(state.tasks[id]!)).toBe(first.task.promptMarkdown);
  });

  test("editing back to the engine prompt clears the draft", () => {
    let state = importEnvelopes(emptyState, [first], now).state;
    state = setDraft(state, id, "x");
    state = setDraft(state, id, first.task.promptMarkdown);
    expect(state.tasks[id]!.draft).toBeNull();
  });

  test("removing a task removes envelope and draft", () => {
    let state = importEnvelopes(emptyState, [first], now).state;
    state = setDraft(state, id, "x");
    expect(removeTask(state, id).tasks[id]).toBeUndefined();
  });
});
