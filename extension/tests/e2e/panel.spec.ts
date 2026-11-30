import { expect, test, type Page } from "@playwright/test";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { goldenExport, launch, type Session } from "./extension";

/**
 * The side panel with the built extension, against local claude-shaped pages
 * (docs/chrome-extension-spec.md, "Tests"). Each test gets a new browser and profile.
 */

interface Envelope { task: { taskId: string; ruleId: string; title: string; evidenceHash: string; promptMarkdown: string } }
const golden = JSON.parse(readFileSync(goldenExport, "utf8")) as { envelopes: Envelope[] };
const fp0302 = golden.envelopes.find(e => e.task.ruleId === "FP0302")!;
const normalize = (text: string): string => text.replace(/\s+/g, " ").trim();

let session: Session;
let files: string;

test.beforeEach(async () => {
  session = await launch();
  files = mkdtempSync(join(tmpdir(), "task-engine-files-"));
});

test.afterEach(async () => {
  const errors = [...session.errors];
  await session.close();
  rmSync(files, { recursive: true, force: true });
  expect(errors, "extension pages and worker logged errors").toEqual([]);
});

function file(name: string, content: unknown): string {
  const path = join(files, name);
  writeFileSync(path, typeof content === "string" ? content : JSON.stringify(content));
  return path;
}

async function importGolden(panel: Page): Promise<void> {
  await panel.locator("#import").setInputFiles(goldenExport);
  await expect(panel.locator("#status")).toHaveText("3 added, 0 already imported.");
}

async function openTask(panel: Page, title: string): Promise<void> {
  await panel.getByRole("button", { name: new RegExp(title.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")) }).click();
  await expect(panel.locator("#title")).toHaveText(title);
}

/** Insert targets the tab the person is looking at: make the claude page the active tab. */
async function insert(panel: Page, claude: Page): Promise<void> {
  await claude.bringToFront();
  await panel.locator("#insert").click();
}

async function sent(page: Page): Promise<string[]> {
  return page.evaluate(() => (window as unknown as { sent: string[] }).sent);
}

test("imports the engine's export, ignores a second import and keeps tasks across a reload", async () => {
  const panel = await session.panel();
  await importGolden(panel);
  await expect(panel.locator(".task")).toHaveCount(3);

  await panel.locator("#import").setInputFiles(goldenExport);
  await expect(panel.locator("#status")).toHaveText("0 added, 3 already imported.");

  await panel.reload();
  await expect(panel.locator(".task")).toHaveCount(3);
});

test("shows the full task and prompt, and newer evidence waits for review", async () => {
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);
  await expect(panel.locator("#findings li")).toHaveCount(3);
  await expect(panel.locator("#criteria li")).toHaveCount(5);
  await expect(panel.locator("#draft")).toHaveValue(fp0302.task.promptMarkdown);

  const newer = structuredClone(golden);
  const changed = newer.envelopes.find(e => e.task.ruleId === "FP0302")!;
  changed.task.evidenceHash = "f".repeat(64);
  changed.task.promptMarkdown += "\nNewer evidence.\n";
  await panel.locator("#back").click();
  await panel.locator("#import").setInputFiles(file("newer.json", newer));
  await expect(panel.locator("#status")).toHaveText("0 added, 2 already imported, 1 with newer evidence to review.");
  await expect(panel.locator(".badge")).toHaveText("update");

  await openTask(panel, fp0302.task.title);
  await expect(panel.locator("#pending")).toBeVisible();
  await expect(panel.locator("#draft")).toHaveValue(fp0302.task.promptMarkdown);
  await panel.locator("#use-new").click();
  await expect(panel.locator("#pending")).toBeHidden();
  await expect(panel.locator("#draft")).toHaveValue(changed.task.promptMarkdown);
});

test("refuses unknown files and shows untrusted text as text", async () => {
  const panel = await session.panel();
  await panel.locator("#import").setInputFiles(file("other.json", { kind: "something-else" }));
  await expect(panel.locator("#status")).toContainText("Not imported: other.json: Unknown kind");
  await expect(panel.locator("#status")).toHaveClass(/error/);

  const hostile = structuredClone(golden);
  hostile.envelopes[0]!.task.title = '<img src=x onerror="window.pwned=1">Title';
  await panel.locator("#import").setInputFiles(file("hostile.json", hostile));
  await expect(panel.getByText('<img src=x onerror="window.pwned=1">Title')).toBeVisible();
  await expect(panel.locator("img")).toHaveCount(0);
  expect(await panel.evaluate(() => (window as unknown as { pwned?: number }).pwned)).toBeUndefined();
});

test("inserts the full multi-line prompt into a rich composer and never sends", async () => {
  const claude = await session.claude();
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);

  await insert(panel, claude);
  await expect(panel.locator("#status")).toContainText("Inserted into the Claude composer. Nothing was sent");
  const inserted = await claude.locator("#composer").innerText();
  expect(normalize(inserted)).toBe(normalize(fp0302.task.promptMarkdown));
  expect(fp0302.task.promptMarkdown.length).toBeGreaterThan(2000);
  expect(await sent(claude)).toEqual([]);
});

test("asks before replacing text the person already wrote", async () => {
  session.composer = "prefilled";
  const claude = await session.claude();
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);

  await insert(panel, claude);
  await expect(panel.locator("#consent")).toBeVisible();
  await panel.locator("#cancel-replace").click();
  await expect(claude.locator("#composer")).toHaveText("A draft the person is still writing.");

  await insert(panel, claude);
  await panel.locator("#replace").click();
  await expect(panel.locator("#status")).toContainText("Inserted");
  expect(normalize(await claude.locator("#composer").innerText())).toBe(normalize(fp0302.task.promptMarkdown));
  expect(await sent(claude)).toEqual([]);
});

test("a textarea composer receives the exact text, and the person's draft is what goes in", async () => {
  session.composer = "textarea";
  const claude = await session.claude();
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);
  const draft = `${fp0302.task.promptMarkdown}\nAlso check the README.\n`;
  await panel.locator("#draft").fill(draft);
  await expect(panel.locator("#draft-state")).toContainText("Your edited draft");

  await insert(panel, claude);
  await expect(panel.locator("#status")).toContainText("Inserted");
  await expect(claude.locator("#composer")).toHaveValue(draft);
  expect(await claude.evaluate(() => (window as unknown as { inputEvents: number }).inputEvents)).toBeGreaterThan(0);
  expect(await sent(claude)).toEqual([]);

  await panel.reload();
  await openTask(panel, fp0302.task.title);
  await expect(panel.locator("#draft")).toHaveValue(draft);
});

test("an editor without its own paste handling still gets the text", async () => {
  session.composer = "plain";
  const claude = await session.claude();
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);

  await insert(panel, claude);
  await expect(panel.locator("#status")).toContainText("Inserted");
  expect(normalize(await claude.locator("#composer").innerText())).toBe(normalize(fp0302.task.promptMarkdown));
});

for (const [fixture, message] of [
  ["none", "No Claude composer on that page. The prompt was copied instead; paste it into a new chat."],
  ["two", "That page has 2 text fields and none is clearly the composer. The prompt was copied instead."],
] as const) {
  test(`falls back to copying when the page has ${fixture === "none" ? "no composer" : "two editors"}`, async () => {
    session.composer = fixture;
    const claude = await session.claude();
    await session.context.grantPermissions(["clipboard-read", "clipboard-write"], { origin: "https://claude.ai" });
    const panel = await session.panel();
    await importGolden(panel);
    await openTask(panel, fp0302.task.title);

    await insert(panel, claude);
    await expect(panel.locator("#status")).toHaveText(message);
    expect(await claude.evaluate(() => navigator.clipboard.readText())).toBe(fp0302.task.promptMarkdown);
    expect(await sent(claude)).toEqual([]);
  });
}

test("Insert works only on the active tab of a Claude chat, and Open Claude opens a new chat", async () => {
  const background = await session.claude();
  const settings = await session.claude("/settings/profile");
  await session.context.grantPermissions(["clipboard-read", "clipboard-write"], { origin: "https://claude.ai" });
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);

  // The panel itself is the active tab: no Claude chat is in front, even though one is open behind it.
  await panel.locator("#insert").click();
  await expect(panel.locator("#status")).toContainText("The active tab in this window is not a Claude chat. The prompt was copied");
  await expect(background.locator("#composer")).toHaveText("");

  await insert(panel, settings);
  await expect(panel.locator("#status")).toContainText("That claude.ai page is not a chat. The prompt was copied");
  await expect(settings.locator("#composer")).toHaveText("");
  expect(await settings.evaluate(() => navigator.clipboard.readText())).toBe(fp0302.task.promptMarkdown);

  const opened = session.context.waitForEvent("page");
  await panel.locator("#open").click();
  expect((await opened).url()).toBe("https://claude.ai/new");
});

test("Copy prompt puts the exact prompt on the clipboard", async () => {
  const claude = await session.claude();
  await session.context.grantPermissions(["clipboard-read", "clipboard-write"], { origin: "https://claude.ai" });
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);

  await panel.locator("#copy").click();
  await expect(panel.locator("#status")).toHaveText("Prompt copied. Paste it into a Claude chat.");
  expect(await claude.evaluate(() => navigator.clipboard.readText())).toBe(fp0302.task.promptMarkdown);
});

test("Replace overwrites only the text the person agreed to, in the tab they agreed for", async () => {
  session.composer = "prefilled";
  const claude = await session.claude();
  const panel = await session.panel();
  await importGolden(panel);
  await openTask(panel, fp0302.task.title);

  await insert(panel, claude);
  await expect(panel.locator("#consent")).toBeVisible();
  // The person keeps typing in the composer before clicking Replace.
  await claude.evaluate(() => { document.querySelector("#composer p")!.textContent = "A draft the person is still writing, now longer."; });
  await panel.locator("#replace").click();

  await expect(panel.locator("#status")).toHaveText("The composer text changed since you agreed. Replace it now?");
  await expect(claude.locator("#composer")).toHaveText("A draft the person is still writing, now longer.");

  // A second chat comes to the front; Replace still targets the tab the consent was given for.
  const other = await session.claude("/chat/another");
  await panel.locator("#replace").click();
  await expect(panel.locator("#status")).toContainText("Inserted");
  expect(normalize(await claude.locator("#composer").innerText())).toBe(normalize(fp0302.task.promptMarkdown));
  await expect(other.locator("#composer")).toHaveText("A draft the person is still writing.");
});

test("two side panels in two windows see each other's imports", async () => {
  const first = await session.panel();
  const second = await session.panel();
  await expect(second.locator(".task")).toHaveCount(0);

  await importGolden(first);

  await expect(second.locator(".task")).toHaveCount(3);
  await second.locator(".task").first().click();
  await second.locator("#draft").fill("Edited in the second panel.");
  await first.reload();
  await first.locator(".task").first().click();
  await expect(first.locator("#draft")).toHaveValue("Edited in the second panel.");
});
