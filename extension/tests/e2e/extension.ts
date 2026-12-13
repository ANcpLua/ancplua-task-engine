import { chromium, type BrowserContext, type Page, type Route } from "@playwright/test";
import { existsSync, mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

/**
 * Launches Playwright's Chromium with the built extension in a new temporary profile, the pattern
 * save-media uses. Google Chrome dropped the switches that side-load an unpacked extension, so the
 * tests run on the `chromium` channel, headless unless TASK_ENGINE_HEADED=1.
 */

const here = dirname(fileURLToPath(import.meta.url));
export const extensionDist = resolve(here, "../../dist-chrome");
export const goldenExport = resolve(here, "../../../fixtures/golden/task-export.json");

export type ComposerFixture = "prosemirror" | "prefilled" | "textarea" | "plain" | "none" | "two";

export interface Session {
  readonly context: BrowserContext;
  readonly extensionId: string;
  /** Errors logged or thrown by the extension's pages and worker; a test expects none. */
  readonly errors: string[];
  /** Which local page answers for https://claude.ai/*. */
  composer: ComposerFixture;
  panel(): Promise<Page>;
  /** A claude.ai page (a local fixture) at this path, default a new chat. */
  claude(path?: string): Promise<Page>;
  close(): Promise<void>;
}

export async function launch(): Promise<Session> {
  if (!existsSync(join(extensionDist, "manifest.json"))) throw new Error("Build the extension first: bun run build.");
  const profile = mkdtempSync(join(tmpdir(), "task-engine-e2e-"));
  const context = await chromium.launchPersistentContext(profile, {
    channel: "chromium",
    headless: process.env.TASK_ENGINE_HEADED !== "1",
    args: [`--disable-extensions-except=${extensionDist}`, `--load-extension=${extensionDist}`],
  });
  const errors: string[] = [];
  const worker = context.serviceWorkers()[0] ?? await context.waitForEvent("serviceworker");
  const extensionId = new URL(worker.url()).host;
  const own = `chrome-extension://${extensionId}/`;
  worker.on("console", message => { if (message.type() === "error") errors.push(`worker: ${message.text()}`); });
  context.on("page", page => {
    page.on("pageerror", error => { if (page.url().startsWith(own)) errors.push(`${page.url()}: ${error.message}`); });
    page.on("console", message => { if (message.type() === "error" && page.url().startsWith(own)) errors.push(`${page.url()}: ${message.text()}`); });
  });

  const session: Session = {
    context,
    extensionId,
    errors,
    composer: "prosemirror",
    async panel() {
      const page = await context.newPage();
      await page.goto(`${own}sidepanel.html`);
      await page.waitForSelector('html[data-ready="true"]');
      return page;
    },
    async claude(path = "/new") {
      const page = await context.newPage();
      await page.goto(`https://claude.ai${path}`);
      return page;
    },
    async close() {
      await context.close();
      rmSync(profile, { recursive: true, force: true });
    },
  };
  // No test reaches the real claude.ai: every request there gets a local, claude-shaped page.
  await context.route("https://claude.ai/**", (route: Route) =>
    route.fulfill({ contentType: "text/html; charset=utf-8", body: readFileSync(join(here, "fixtures", `${session.composer}.html`), "utf8") }));
  return session;
}
