import { expect, test } from "bun:test";
import { execGh } from "../src/gh";

test("a gh that never answers is stopped and says so", async () => {
  const result = await execGh(["30"], { command: "sleep", timeoutMs: 200 });
  expect(result).toEqual({ exitCode: -1, stdout: "", stderr: "gh was stopped before it answered (the limit is 0.2 seconds)" });
});

test("a gh that answers in time keeps what it said", async () => {
  expect(await execGh(["-c", "echo out; echo err >&2; exit 3"], { command: "sh" })).toEqual({ exitCode: 3, stdout: "out\n", stderr: "err\n" });
});

test("a gh that is not installed is told from one that failed", async () => {
  expect(await execGh(["api"], { command: "no-such-gh" })).toEqual({ exitCode: -1, stdout: "", stderr: "", notFound: true });
});
