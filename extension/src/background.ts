import type { SuggestionsResponse } from "../../helper/src/types";

export const HELPER_BASE_URL = "http://127.0.0.1:47831";

const openPanelOnClick = (): void => {
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true }).catch((error: unknown) => {
    console.error("Could not make the toolbar button open the side panel:", error);
  });
};

chrome.runtime.onInstalled.addListener(openPanelOnClick);
openPanelOnClick();

function isSuggestionsResponse(value: unknown): value is SuggestionsResponse {
  if (typeof value !== "object" || value === null) return false;
  const candidate = value as Record<string, unknown>;
  if (candidate.status === "ok") {
    return typeof candidate.checkedAt === "string" && Array.isArray(candidate.cards);
  }
  if (candidate.status === "error") {
    return typeof candidate.checkedAt === "string" && typeof candidate.reason === "string";
  }
  return false;
}

async function fetchSuggestions(refresh: boolean): Promise<SuggestionsResponse> {
  const checkedAt = new Date().toISOString();
  const url = `${HELPER_BASE_URL}/suggestions${refresh ? "?refresh=1" : ""}`;
  try {
    const res = await fetch(url, { cache: "no-store" });
    const body = (await res.json().catch(() => null)) as unknown;
    if (isSuggestionsResponse(body)) {
      if (!res.ok && body.status === "ok") {
        return { status: "error", checkedAt, reason: `Local helper returned HTTP ${res.status}.` };
      }
      return body;
    }
    return {
      status: "error",
      checkedAt,
      reason: res.ok
        ? "Local helper returned an unexpected payload."
        : `Local helper returned HTTP ${res.status}.`,
    };
  } catch {
    return {
      status: "error",
      checkedAt,
      reason: `Local helper is not reachable at ${HELPER_BASE_URL}. Start it with \`bun run helper\`.`,
    };
  }
}

chrome.runtime.onMessage.addListener((message: unknown, _sender, sendResponse) => {
  if (typeof message !== "object" || message === null) return false;
  const msg = message as { readonly type?: string; readonly refresh?: boolean };
  if (msg.type === "get-suggestions") {
    void fetchSuggestions(Boolean(msg.refresh)).then(sendResponse);
    return true;
  }
  return false;
});

chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (changeInfo.url?.startsWith("https://claude.ai/")) {
    chrome.tabs.sendMessage(tabId, { type: "url-changed", url: changeInfo.url }).catch(() => {
      // Content script may not be mounted yet on initial navigation.
    });
  }
});
