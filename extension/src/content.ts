import type { SuggestionCard, SuggestionsResponse } from "../../helper/src/types";
import { renderSuggestionsWidget, WIDGET_STYLES, type CardsWidgetState } from "./cards-ui";
import { findComposerAnchor, findUniqueComposer, insertIntoComposer, isOverlayOpen } from "./composer";
import { copyText, isNewChatUrl, type InsertOutcome } from "./handoff";

const ROOT_ID = "ancplua-task-engine-root";

const state: CardsWidgetState = {
  loading: false,
  response: null,
  expandedIds: new Set<string>(),
  pendingConsent: null,
  cardNotices: new Map(),
};

let lastHref = location.href;
let mountContainer: HTMLElement | null = null;
let scheduled = false;
let fetchPromise: Promise<void> | null = null;

function requestSuggestions(refresh: boolean): Promise<void> {
  if (fetchPromise && !refresh) return fetchPromise;
  state.loading = true;
  if (refresh) {
    state.pendingConsent = null;
    state.cardNotices.clear();
  }
  renderIfMounted();

  const run = (async (): Promise<void> => {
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
      // After an update or reload of the extension, the script in an already open tab has no runtime
      // id any more. Trying again can never work there, only reloading the page does.
      state.outdated = !chrome.runtime?.id;
      state.response = {
        status: "error",
        checkedAt: new Date().toISOString(),
        reason: "Could not contact the extension background worker.",
      };
    } finally {
      state.loading = false;
      fetchPromise = null;
      syncMount();
      renderIfMounted();
    }
  })();

  fetchPromise = run;
  return run;
}

async function handleInsert(card: SuggestionCard, replaceFingerprint: string | null): Promise<InsertOutcome> {
  const result = await insertIntoComposer(card.promptMarkdown, replaceFingerprint);
  if (result.status !== "inserted" && result.status !== "needs-consent") {
    await copyText(card.promptMarkdown).catch(() => {});
  }
  return result;
}

function renderIfMounted(): void {
  if (!mountContainer || !mountContainer.isConnected) return;
  renderSuggestionsWidget(
    mountContainer,
    state,
    {
      onRefresh: () => {
        void requestSuggestions(true);
      },
      onCopy: card => copyText(card.promptMarkdown),
      onInsert: handleInsert,
    },
    renderIfMounted,
  );
}

function removeAllHosts(): void {
  for (const el of document.querySelectorAll(`#${ROOT_ID}`)) {
    el.remove();
  }
  mountContainer = null;
}

function createHost(): HTMLElement {
  const host = document.createElement("div");
  host.id = ROOT_ID;
  host.dataset.ancpluaTaskEngine = "true";
  const shadow = host.attachShadow({ mode: "open" });
  const style = document.createElement("style");
  style.textContent = WIDGET_STYLES;
  const mount = document.createElement("div");
  mount.id = "mount";
  shadow.append(style, mount);
  mountContainer = mount;
  return host;
}

function syncMount(): void {
  const hrefChanged = location.href !== lastHref;
  if (hrefChanged) {
    lastHref = location.href;
    state.pendingConsent = null;
    state.cardNotices.clear();
  }

  if (!isNewChatUrl(location.href)) {
    removeAllHosts();
    return;
  }

  const found = findUniqueComposer(document);
  if (found.status !== "found") {
    // Behind an open window such as search the composer is only hidden: leave the cards where they are.
    if (mountContainer?.isConnected && isOverlayOpen(document)) return;
    // Placement failed: leave claude.ai untouched; fallback side panel still provides Copy.
    removeAllHosts();
    return;
  }

  const anchor = findComposerAnchor(found.composer);
  const existing = Array.from(document.querySelectorAll<HTMLElement>(`#${ROOT_ID}`));
  if (existing.length > 1) {
    for (const extra of existing.slice(1)) extra.remove();
  }

  const currentHost = existing[0] ?? null;
  if (currentHost && anchor.nextElementSibling === currentHost && mountContainer?.isConnected) {
    if (!state.response && !state.loading) {
      void requestSuggestions(false);
    }
    return;
  }

  removeAllHosts();
  const host = createHost();
  anchor.insertAdjacentElement("afterend", host);
  renderIfMounted();

  if (!state.response && !state.loading) {
    void requestSuggestions(false);
  }
}

function scheduleSync(): void {
  if (scheduled) return;
  scheduled = true;
  requestAnimationFrame(() => {
    scheduled = false;
    syncMount();
  });
}

// Observe claude.ai SPA re-renders and route changes without modifying page globals.
const observer = new MutationObserver(() => scheduleSync());
if (document.documentElement) {
  observer.observe(document.documentElement, { childList: true, subtree: true });
}

window.addEventListener("popstate", scheduleSync);
window.addEventListener("hashchange", scheduleSync);

chrome.runtime.onMessage.addListener((message: unknown, _sender, sendResponse) => {
  if (typeof message !== "object" || message === null) return false;
  const msg = message as {
    readonly type?: string;
    readonly text?: string;
    readonly replaceFingerprint?: string | null;
  };
  if (msg.type === "url-changed") {
    scheduleSync();
    return false;
  }
  if (msg.type === "insert-prompt" && typeof msg.text === "string") {
    void insertIntoComposer(msg.text, msg.replaceFingerprint ?? null).then(sendResponse);
    return true;
  }
  return false;
});

syncMount();
