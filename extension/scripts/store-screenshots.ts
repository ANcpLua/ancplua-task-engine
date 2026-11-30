/**
 * The store screenshots, from the real built extension: the side panel page is captured at panel
 * width with the engine's golden export imported, then placed on a 1280x800 canvas with a caption.
 * Run `bun run build` first, then `bun scripts/store-screenshots.ts`.
 */
import { readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium, type Page } from "@playwright/test";
import { goldenExport, launch } from "../tests/e2e/extension";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const golden = JSON.parse(readFileSync(goldenExport, "utf8")) as { envelopes: { task: { ruleId: string; title: string } }[] };
const fp0302 = golden.envelopes.find(e => e.task.ruleId === "FP0302")!.task.title;

const escape = (text: string): string => text.replace(/[&<>"]/g, c => `&#${c.charCodeAt(0)};`);

async function compose(panelShot: Buffer, eyebrow: string, title: string, lines: string[], out: string): Promise<void> {
  const browser = await chromium.launch({ channel: "chromium" });
  try {
    const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, deviceScaleFactor: 1 });
    await page.setContent(`<!doctype html><html><body style="margin:0;width:1280px;height:800px;background:#111318;font-family:Helvetica,Arial,sans-serif;display:flex;align-items:center;gap:72px;padding:0 88px;box-sizing:border-box">
      <img src="data:image/png;base64,${panelShot.toString("base64")}" style="width:400px;height:720px;border:1px solid #39424E;border-radius:16px;box-shadow:0 24px 64px rgba(0,0,0,.5)">
      <div style="max-width:620px">
        <div style="color:#A3E635;font-size:15px;font-weight:700;letter-spacing:3px">${escape(eyebrow)}</div>
        <div style="color:#F1F4F8;font-size:46px;font-weight:700;line-height:1.15;margin:18px 0 26px">${escape(title)}</div>
        ${lines.map(l => `<p style="color:#A7B1C0;font-size:22px;line-height:1.5;margin:0 0 12px">${escape(l)}</p>`).join("")}
      </div></body></html>`);
    await page.screenshot({ path: join(root, out) });
    console.log(`✓ ${out}`);
  } finally {
    await browser.close();
  }
}

async function panelShot(panel: Page): Promise<Buffer> {
  return panel.screenshot({ clip: { x: 0, y: 0, width: 400, height: 720 } });
}

const session = await launch();
try {
  const panel = await session.panel();
  await panel.setViewportSize({ width: 400, height: 720 });
  await panel.emulateMedia({ colorScheme: "dark" });
  await panel.locator("#import").setInputFiles(goldenExport);
  await panel.locator("#status").filter({ hasText: "3 added" }).waitFor();
  const list = await panelShot(panel);

  await panel.getByRole("button", { name: fp0302 }).click();
  await panel.locator("#title").filter({ hasText: fp0302 }).waitFor();
  const detail = await panelShot(panel);

  await compose(detail, "THE WHOLE TASK", "Read every finding before anything runs.",
    ["Repository, commit, findings with their locations and the acceptance criteria, next to the page you work on.",
     "Copy the full prompt, open Claude, or insert it into your open Claude chat. Nothing is sent for you."],
    "store/images/screenshot-01-task.png");
  await compose(list, "YOUR OWN ENGINE", "Import the tasks your engine exported.",
    ["Importing the same file twice changes nothing.",
     "Newer evidence for a known task waits until you review it. Tasks stay in your browser."],
    "store/images/screenshot-02-tasks.png");
} finally {
  await session.close();
}
