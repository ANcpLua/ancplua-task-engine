import type { SuggestionCard, SuggestionsResponse } from "../../helper/src/types";
import { renderSuggestionsWidget, WIDGET_STYLES, type CardsWidgetState } from "./cards-ui";
import type { InsertResult } from "./composer";
import { CLAUDE_NEW_CHAT, copyText, isChatUrl, type InsertOutcome } from "./handoff";

document.title = chrome.runtime.getManifest().name;

const style = document.createElement("style");
style.textContent = WIDGET_STYLES;
document.head.append(style);

const root = document.getElementById("root")!;
const openBtn = document.getElementById("open-claude")!;

const state: CardsWidgetState = {
  loading: false,
  response: null,
  expandedIds: new Set<string>(),
  pendingConsent: null,
  cardNotices: new Map(),
};

function render(): void {
  renderSuggestionsWidget(
    root,
    state,
    {
      onRefresh: () => {
        void load(true);
      },
      onCopy: card => copyText(card.promptMarkdown),
      onInsert: insertIntoActiveClaudeTab,
    },
    render,
  );
}

async function load(refresh: boolean): Promise<void> {
  state.loading = true;
  if (refresh) {
    state.pendingConsent = null;
    state.cardNotices.clear();
  }
  render();

  try {
    const response = (await chrome.runtime.sendMessage({
      type: "get-suggestions",
      refresh,
    })) as SuggestionsResponse | undefined;
    state.response = response ?? {
      status: "error",
      checkedAt: new Date().toISOString(),
      reason: "Extension background worker did not respond.",
    };
  } catch {
    state.response = {
      status: "error",
      checkedAt: new Date().toISOString(),
      reason: "Could not contact the extension background worker.",
    };
  } finally {
    state.loading = false;
    render();
    document.documentElement.dataset.ready = "true";
  }
}

async function insertIntoActiveClaudeTab(
  card: SuggestionCard,
  replaceFingerprint: string | null,
): Promise<InsertOutcome> {
  const win = await chrome.windows.getCurrent();
  const [tab] = await chrome.tabs.query({ active: true, windowId: win.id });
  if (tab?.id === undefined || !tab.url?.startsWith("https://claude.ai/")) {
    await copyText(card.promptMarkdown).catch(() => {});
    return { status: "no-claude-tab" };
  }
  if (!isChatUrl(tab.url)) {
    await copyText(card.promptMarkdown).catch(() => {});
    return { status: "not-a-chat" };
  }

  try {
    const result = (await chrome.tabs.sendMessage(tab.id, {
      type: "insert-prompt",
      text: card.promptMarkdown,
      replaceFingerprint,
    })) as InsertResult | undefined;
    const outcome: InsertOutcome = result ?? { status: "no-composer" };
    if (outcome.status !== "inserted" && outcome.status !== "needs-consent") {
      await copyText(card.promptMarkdown).catch(() => {});
    }
    return outcome;
  } catch {
    await copyText(card.promptMarkdown).catch(() => {});
    return { status: "no-composer" };
  }
}

openBtn.addEventListener("click", () => {
  void chrome.tabs.create({ url: CLAUDE_NEW_CHAT });
});

void load(false);
