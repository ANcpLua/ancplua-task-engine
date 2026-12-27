import type { InsertResult } from "./composer";

/**
 * URL guards, clipboard copy fallback, and human-readable status messages for handoff into claude.ai.
 */

export const CLAUDE_NEW_CHAT = "https://claude.ai/new";

export function isNewChatUrl(url: string | undefined): boolean {
  if (!url) return false;
  try {
    const parsed = new URL(url);
    if (parsed.origin !== "https://claude.ai") return false;
    return parsed.pathname === "/" || parsed.pathname === "/new";
  } catch {
    return false;
  }
}

export function isChatUrl(url: string | undefined): boolean {
  if (!url) return false;
  try {
    const parsed = new URL(url);
    if (parsed.origin !== "https://claude.ai") return false;
    return parsed.pathname === "/" || parsed.pathname === "/new" || parsed.pathname.startsWith("/chat/") || parsed.pathname.startsWith("/project/");
  } catch {
    return false;
  }
}

export function isSafeHttpUrl(url: string): boolean {
  try {
    const parsed = new URL(url);
    return parsed.protocol === "https:" || parsed.protocol === "http:";
  } catch {
    return false;
  }
}

export async function copyText(text: string): Promise<void> {
  try {
    await navigator.clipboard.writeText(text);
  } catch {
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

export type InsertOutcome =
  | InsertResult
  | { readonly status: "no-claude-tab" }
  | { readonly status: "not-a-chat" };

export function describeOutcome(outcome: InsertOutcome): string {
  switch (outcome.status) {
    case "inserted":
      return "Inserted into the Claude composer. Nothing was sent: review it there and press send yourself.";
    case "needs-consent":
      return "The Claude composer already holds text. Replace it?";
    case "no-composer":
      return "No Claude composer on this page. The prompt was copied instead; paste it into a new chat.";
    case "ambiguous":
      return `This page has ${outcome.count} text fields and none is clearly the composer. The prompt was copied instead.`;
    case "mismatch":
      return "The composer does not show the full prompt after inserting. The prompt was copied instead; paste to replace.";
    case "no-claude-tab":
      return "The active tab is not a Claude chat. The prompt was copied; switch to claude.ai and paste it.";
    case "not-a-chat":
      return "That claude.ai page is not a chat. The prompt was copied; open a new chat and paste it.";
  }
}
