import { chromium, type BrowserContext, type Page, type Route } from "@playwright/test";
import { existsSync, mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import type { SuggestionsResponse } from "../../../helper/src/types";

/**
 * Launches Playwright's Chromium with the built MV3 extension in an isolated temporary profile.
 * Routes https://claude.ai/** to local fixtures and http://127.0.0.1:47831/** to test helper
 * responses so E2E tests never touch real claude.ai or a live local helper.
 */

const here = dirname(fileURLToPath(import.meta.url));
export const extensionDist = resolve(here, "../../dist-chrome");

export type ComposerFixture = "prosemirror" | "prefilled" | "textarea" | "plain" | "none" | "two";

export type HelperHandler =
  | { readonly mode: "json"; readonly status?: number; readonly body: SuggestionsResponse }
  | { readonly mode: "unreachable" };

export interface Session {
  readonly context: BrowserContext;
  readonly extensionId: string;
  readonly errors: string[];
  composer: ComposerFixture;
  helper: HelperHandler;
  readonly helperRequests: string[];
  panel(): Promise<Page>;
  claude(path?: string): Promise<Page>;
  close(): Promise<void>;
}

export async function launch(initialHelper?: HelperHandler): Promise<Session> {
  if (!existsSync(join(extensionDist, "manifest.json"))) {
    throw new Error("Build the extension first: bun run build.");
  }
  const profile = mkdtempSync(join(tmpdir(), "task-engine-e2e-"));
  const context = await chromium.launchPersistentContext(profile, {
    channel: "chromium",
    headless: process.env.TASK_ENGINE_HEADED !== "1",
    viewport: { width: 920, height: 860 },
    args: [`--disable-extensions-except=${extensionDist}`, `--load-extension=${extensionDist}`],
  });
  const errors: string[] = [];
  const worker = context.serviceWorkers()[0] ?? (await context.waitForEvent("serviceworker"));
  const extensionId = new URL(worker.url()).host;
  const own = `chrome-extension://${extensionId}/`;
  worker.on("console", message => {
    if (message.type() === "error") errors.push(`worker: ${message.text()}`);
  });
  context.on("page", page => {
    page.on("pageerror", error => {
      if (page.url().startsWith(own)) errors.push(`${page.url()}: ${error.message}`);
    });
    page.on("console", message => {
      if (message.type() === "error" && page.url().startsWith(own)) errors.push(`${page.url()}: ${message.text()}`);
    });
  });

  const helperRequests: string[] = [];
  const session: Session = {
    context,
    extensionId,
    errors,
    composer: "prosemirror",
    helper: initialHelper ?? {
      mode: "json",
      status: 200,
      body: {
        status: "ok",
        checkedAt: "2026-12-27T11:30:00Z",
        repoCount: 3,
        totalCandidates: 0,
        cards: [],
      },
    },
    helperRequests,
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

  await context.route("https://claude.ai/**", (route: Route) =>
    route.fulfill({
      contentType: "text/html; charset=utf-8",
      body: readFileSync(join(here, "fixtures", `${session.composer}.html`), "utf8"),
    }),
  );

  await context.route("http://127.0.0.1:47831/**", (route: Route) => {
    helperRequests.push(route.request().url());
    if (session.helper.mode === "unreachable") {
      return route.abort("connectionrefused");
    }
    return route.fulfill({
      status: session.helper.status ?? (session.helper.body.status === "ok" ? 200 : 503),
      contentType: "application/json; charset=utf-8",
      body: JSON.stringify(session.helper.body),
    });
  });

  return session;
}
