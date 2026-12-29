import type { SuggestionCard, SuggestionsResponse } from "../../helper/src/types";
import { createWidgetState, renderSuggestionsWidget, WIDGET_STYLES } from "./cards-ui";
import { findComposerAnchor, findUniqueComposer, insertIntoComposer, isOverlayOpen } from "./composer";
import { copyText, isNewChatUrl, type InsertOutcome } from "./handoff";

const ROOT_ID = "ancplua-task-engine-root";

const state = createWidgetState();

/** Cards older than this are loaded again when a new chat opens, while the old ones stay visible. */
const STALE_AFTER_MS = 5 * 60_000;

let loadedAt = 0;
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
      loadedAt = Date.now();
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
    state.lastRemovedId = null;
    if (isNewChatUrl(location.href) && state.response && !state.loading && Date.now() - loadedAt > STALE_AFTER_MS) {
      void requestSuggestions(false);
    }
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
    applyTheme(currentHost, found.composer);
    if (!state.response && !state.loading) {
      void requestSuggestions(false);
    }
    return;
  }

  removeAllHosts();
  const host = createHost();
  applyTheme(host, found.composer);
  anchor.insertAdjacentElement("afterend", host);
  renderIfMounted();

  if (!state.response && !state.loading) {
    void requestSuggestions(false);
  }
}

const themeCanvas = document.createElement("canvas").getContext("2d", { willReadFrequently: true });

/**
 * The message box always has readable text, so dark text there means a light page. A canvas turns any
 * CSS color into plain red, green and blue.
 */
function pageTheme(composer: HTMLElement): "light" | "dark" {
  if (!themeCanvas) return "dark";
  themeCanvas.fillStyle = getComputedStyle(composer).color;
  themeCanvas.fillRect(0, 0, 1, 1);
  const [red = 255, green = 255, blue = 255] = themeCanvas.getImageData(0, 0, 1, 1).data;
  return 0.299 * red + 0.587 * green + 0.114 * blue < 128 ? "light" : "dark";
}

function applyTheme(host: HTMLElement, composer: HTMLElement): void {
  const theme = pageTheme(composer);
  if (host.dataset.theme !== theme) host.dataset.theme = theme;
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

// A switch between light and dark changes only attributes on the root elements, or only the system setting.
const themeObserver = new MutationObserver(() => scheduleSync());
for (const el of [document.documentElement, document.body]) {
  if (el) themeObserver.observe(el, { attributes: true });
}
matchMedia("(prefers-color-scheme: dark)").addEventListener("change", scheduleSync);

window.addEventListener("popstate", scheduleSync);
window.addEventListener("hashchange", scheduleSync);

// Load the cards once on every claude.ai page, so they are there before a new chat opens.
const preload = (): void => {
  if (!state.response && !state.loading) void requestSuggestions(false);
};
if ("requestIdleCallback" in window) requestIdleCallback(preload, { timeout: 3000 });
else setTimeout(preload, 1000);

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
