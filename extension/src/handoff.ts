import { insertIntoComposer, type InsertResult } from "./composer";

/**
 * The three handoffs to Claude (docs/chrome-extension-spec.md, "Handoff"). Copy and Open do not depend
 * on claude.ai's page; Insert does, and every failure of Insert says what happened so the panel can
 * fall back to Copy.
 */

export const CLAUDE_NEW_CHAT = "https://claude.ai/new";

export async function copyText(text: string): Promise<void> {
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    // The Clipboard API needs a focused document; a selected textarea and the copy command do not.
    const area = document.createElement("textarea");
    area.value = text;
    area.setAttribute("readonly", "");
    area.style.position = "fixed";
    area.style.opacity = "0";
    document.body.append(area);
    area.select();
    const copied = document.execCommand("copy");
    area.remove();
    if (!copied) throw new Error("The browser refused to copy.");
  }
}

export async function openClaude(): Promise<void> {
  await chrome.tabs.create({ url: CLAUDE_NEW_CHAT });
}

/** The person's agreement to replace the composer text of one tab at one URL, as it was when they agreed. */
export interface Consent {
  readonly tabId: number;
  readonly url: string;
  readonly fingerprint: string;
}

export type InsertOutcome =
  | Exclude<InsertResult, { status: "needs-consent" }>
  | { readonly status: "needs-consent"; readonly consent: Consent }
  | { readonly status: "no-claude-tab" }
  | { readonly status: "not-a-chat" };

/** claude.ai pages with a chat composer: a new chat, a chat, a project. Settings and the like are not. */
export function isChatUrl(url: string | undefined): boolean {
  if (!url?.startsWith("https://claude.ai/")) return false;
  const path = new URL(url).pathname;
  return path === "/new" || path.startsWith("/chat/") || path.startsWith("/project/");
}

/** The tab the person is looking at in the panel's window, if it is a Claude chat. */
async function activeChatTab(): Promise<{ readonly tabId: number; readonly url: string } | InsertOutcome> {
  const window = await chrome.windows.getCurrent();
  const [tab] = await chrome.tabs.query({ active: true, windowId: window.id });
  if (tab?.id === undefined || !tab.url?.startsWith("https://claude.ai/")) return { status: "no-claude-tab" };
  if (!isChatUrl(tab.url)) return { status: "not-a-chat" };
  return { tabId: tab.id, url: tab.url };
}

/**
 * Inserts into the active Claude chat, or, with a consent, into exactly the tab and URL the person
 * agreed to and only while its composer still holds the text they agreed to replace.
 */
export async function insertIntoClaude(text: string, consent: Consent | null): Promise<InsertOutcome> {
  let tabId: number;
  let url: string;
  if (consent) {
    const tab = await chrome.tabs.get(consent.tabId).catch(() => undefined);
    if (!tab || !isChatUrl(tab.url) || tab.url !== consent.url) return { status: "no-claude-tab" };
    tabId = consent.tabId;
    url = tab.url;
  } else {
    const target = await activeChatTab();
    if ("status" in target) return target;
    tabId = target.tabId;
    url = target.url;
  }
  const [injection] = await chrome.scripting.executeScript({
    target: { tabId },
    func: insertIntoComposer,
    args: [text, consent?.fingerprint ?? null],
  });
  const result: InsertResult = injection?.result ?? { status: "no-composer" };
  return result.status === "needs-consent" ? { status: "needs-consent", consent: { tabId, url, fingerprint: result.fingerprint } } : result;
}

/** What the panel tells the person after an insert attempt; every failure ends with the prompt copied. */
export function describe(outcome: InsertOutcome): string {
  switch (outcome.status) {
    case "inserted":
      return "Inserted into the Claude composer. Nothing was sent: review it there and press send yourself.";
    case "needs-consent":
      return "The Claude composer already holds text.";
    case "no-composer":
      return "No Claude composer on that page. The prompt was copied instead; paste it into a new chat.";
    case "ambiguous":
      return `That page has ${outcome.count} text fields and none is clearly the composer. The prompt was copied instead.`;
    case "mismatch":
      return "The composer does not show the full prompt after inserting. The prompt was copied instead; replace the composer's text by pasting.";
    case "no-claude-tab":
      return "The active tab in this window is not a Claude chat. The prompt was copied; switch to your chat and paste it, or use Open Claude.";
    case "not-a-chat":
      return "That claude.ai page is not a chat. The prompt was copied; open a chat and paste it, or use Open Claude.";
  }
}
