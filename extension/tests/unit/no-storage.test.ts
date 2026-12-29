import { describe, expect, test } from "bun:test";
import { readdirSync, readFileSync } from "node:fs";
import { join, resolve } from "node:path";

/** CLAUDE.md, invariant 7: neither the extension nor the helper keeps anything after the tab is closed. */

const repo = resolve(import.meta.dir, "../../..");

const STORES =
  /\b(chrome\.storage|localStorage|sessionStorage|indexedDB|cookieStore|document\.cookie|navigator\.storage|caches\.(open|match)|writeFile\w*|appendFile\w*|createWriteStream|writeSync|openSync|copyFile\w*|mkdir\w*|Bun\.write|\.writer\(|bun:sqlite|node:sqlite)/;

function storeCalls(source: string): string[] {
  return source.split("\n").filter(line => STORES.test(line));
}

describe("nothing is stored", () => {
  test("the manifest asks for the side panel and nothing else", () => {
    const manifest = JSON.parse(readFileSync(join(repo, "extension/manifest.json"), "utf8")) as Record<string, unknown>;
    expect(manifest.permissions).toEqual(["sidePanel"]);
    expect(manifest.optional_permissions).toBeUndefined();
  });

  test("no code in the extension or the helper writes to a store or a file", () => {
    const found: string[] = [];
    for (const dir of ["extension/src", "helper/src"]) {
      const files = readdirSync(join(repo, dir), { recursive: true, encoding: "utf8" }).filter(name => /\.(ts|html)$/.test(name));
      expect(files.length).toBeGreaterThan(3);
      for (const file of files) {
        for (const line of storeCalls(readFileSync(join(repo, dir, file), "utf8"))) found.push(`${dir}/${file}: ${line.trim()}`);
      }
    }
    expect(found).toEqual([]);
  });

  test("the search finds the usual ways to store something", () => {
    for (const line of [
      "await chrome.storage.local.set({ removed })",
      "localStorage.setItem('removed', id)",
      "indexedDB.open('cards')",
      "writeFileSync(path, json)",
      "await Bun.write(path, json)",
    ]) {
      expect(storeCalls(line)).toEqual([line]);
    }
  });
});
