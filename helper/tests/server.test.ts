import { expect, onTestFinished, test } from "bun:test";
import { startHelperServer } from "../src/server";

test("a page at another address gets no answer and starts no check, the extension and curl do", async () => {
  let checks = 0;
  const server = startHelperServer({
    port: 0,
    cacheTtlMs: 0,
    collect: async () => {
      checks++;
      return { status: "ok", checkedAt: "2027-01-01T12:00:00Z", repoCount: 1, totalCandidates: 0, cards: [] };
    },
  });
  onTestFinished(() => server.stop());
  const ask = async (headers: Record<string, string>): Promise<number> =>
    (await fetch(`${server.url}/suggestions?refresh=1`, { headers })).status;

  // What Chromium sent for an <img> and a fetch of a page on another address, and for one on another port of this host.
  expect(await ask({ "Sec-Fetch-Site": "cross-site" })).toBe(403);
  expect(await ask({ "Sec-Fetch-Site": "same-site" })).toBe(403);
  expect(checks).toBe(0);

  expect(await ask({ "Sec-Fetch-Site": "none" })).toBe(200);
  expect(await ask({})).toBe(200);
  expect(checks).toBe(2);
});
