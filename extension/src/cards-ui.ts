import type { SuggestionCard, SuggestionsResponse } from "../../helper/src/types";
import type { InsertOutcome } from "./handoff";
import { describeOutcome, isSafeHttpUrl } from "./handoff";

const SVG_NS = "http://www.w3.org/2000/svg";

export const SETUP_URL = "https://github.com/ANcpLua/ancplua-task-engine#set-up-the-local-helper";

/** Shown wherever Insert is offered, so the person knows what it reads before they click it. */
export const DISCLOSURE =
  "Insert reads the claude.ai message box so it does not overwrite your text. Nothing is stored.";

export interface CardsWidgetCallbacks {
  readonly onRefresh: () => void;
  readonly onCopy: (card: SuggestionCard) => Promise<void>;
  readonly onInsert: (card: SuggestionCard, replaceFingerprint: string | null) => Promise<InsertOutcome>;
}

export interface CardsWidgetState {
  loading: boolean;
  response: SuggestionsResponse | null;
  /** The extension was updated while this page was open, so it can no longer reach its worker. */
  outdated?: boolean;
  readonly expandedIds: Set<string>;
  pendingConsent: { readonly cardId: string; readonly fingerprint: string } | null;
  readonly cardNotices: Map<string, { readonly text: string; readonly isError?: boolean }>;
  /** Cards the person removed. Kept in memory only, so they may come back after the page is reloaded. */
  readonly removedIds: Set<string>;
  /** The card removed last, while Undo is offered. */
  lastRemovedId: string | null;
}

export function createWidgetState(): CardsWidgetState {
  return {
    loading: false,
    response: null,
    expandedIds: new Set(),
    pendingConsent: null,
    cardNotices: new Map(),
    removedIds: new Set(),
    lastRemovedId: null,
  };
}

const VISIBLE_CARDS = 3;

function visibleCards(state: CardsWidgetState): readonly SuggestionCard[] {
  if (state.response?.status !== "ok") return [];
  return [...state.response.cards, ...(state.response.next ?? [])]
    .filter(card => !state.removedIds.has(card.id))
    .slice(0, VISIBLE_CARDS);
}

export const WIDGET_STYLES = `
  :host, .te-shell {
    display: block;
    width: 100%;
    min-width: 0;
    max-width: 760px;
    margin: 20px auto 0;
    box-sizing: border-box;
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
    color: #ececef;
    -webkit-font-smoothing: antialiased;
  }
  .te-shell *, .te-shell *::before, .te-shell *::after {
    box-sizing: border-box;
  }
  .te-divider {
    border-top: 1px solid rgba(255, 255, 255, 0.11);
    padding-top: 16px;
  }
  .te-header {
    display: flex;
    align-items: center;
    justify-content: space-between;
    margin-bottom: 12px;
    gap: 12px;
  }
  .te-brand {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 13px;
    line-height: 1.3;
    color: #c8c8cf;
  }
  .te-brand strong {
    color: #f3f3f6;
    font-weight: 600;
    letter-spacing: 0.03em;
  }
  .te-icon-brand {
    flex-shrink: 0;
  }
  .te-refresh {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 28px;
    height: 28px;
    border: 1px solid transparent;
    border-radius: 7px;
    background: transparent;
    color: #a1a1aa;
    cursor: pointer;
    padding: 0;
    transition: background 120ms ease, color 120ms ease;
  }
  .te-refresh:hover {
    background: rgba(255, 255, 255, 0.08);
    color: #f3f3f6;
  }
  .te-refresh[disabled] {
    opacity: 0.5;
    cursor: wait;
  }
  @keyframes te-spin {
    from { transform: rotate(0deg); }
    to { transform: rotate(360deg); }
  }
  .te-refresh.te-spinning svg {
    animation: te-spin 850ms linear infinite;
  }
  .te-list {
    display: flex;
    flex-direction: column;
    gap: 10px;
  }
  .te-card {
    min-width: 0;
    background: #1d1d20;
    border: 1px solid rgba(255, 255, 255, 0.08);
    border-radius: 12px;
    padding: 14px 16px;
    transition: border-color 120ms ease, background 120ms ease;
  }
  .te-card:hover {
    border-color: rgba(255, 255, 255, 0.16);
    background: #222226;
  }
  .te-repo-row {
    display: flex;
    align-items: center;
    gap: 6px;
    font-size: 12.5px;
    color: #9b9ba5;
    margin-bottom: 6px;
  }
  .te-repo-row svg {
    flex-shrink: 0;
    color: #8b8b96;
  }
  .te-remove {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 28px;
    height: 28px;
    margin: -8px -8px -8px auto;
    border: none;
    border-radius: 7px;
    background: transparent;
    color: #9b9ba5;
    cursor: pointer;
    padding: 0;
  }
  .te-remove svg {
    color: inherit;
  }
  .te-remove:hover {
    background: rgba(255, 255, 255, 0.08);
    color: #f3f3f6;
  }
  .te-removed {
    display: flex;
    align-items: center;
    gap: 10px;
    margin-top: 10px;
    font-size: 12.5px;
    color: #9b9ba5;
  }
  .te-visually-hidden {
    position: absolute;
    width: 1px;
    height: 1px;
    overflow: hidden;
    clip-path: inset(50%);
    white-space: nowrap;
  }
  .te-title {
    margin: 0 0 5px;
    font-size: 15px;
    font-weight: 600;
    line-height: 1.35;
    color: #f3f3f6;
    word-break: break-word;
  }
  .te-meta {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 6px;
    font-size: 12.5px;
    color: #8e8e98;
    margin-bottom: 10px;
  }
  .te-source-link {
    color: #8bb4f7;
    text-decoration: none;
  }
  .te-source-link:hover {
    text-decoration: underline;
  }
  .te-actions {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 14px;
  }
  .te-action {
    display: inline-flex;
    align-items: center;
    gap: 5px;
    border: none;
    background: transparent;
    color: #8bb4f7;
    font-size: 12.5px;
    font-family: inherit;
    padding: 2px 0;
    cursor: pointer;
  }
  .te-action:hover {
    color: #b4d0ff;
    text-decoration: underline;
  }
  .te-context {
    margin-top: 12px;
    padding-top: 10px;
    border-top: 1px solid rgba(255, 255, 255, 0.08);
  }
  .te-context pre {
    margin: 0;
    padding: 10px 12px;
    border-radius: 8px;
    background: #141416;
    border: 1px solid rgba(255, 255, 255, 0.07);
    color: #d4d4dc;
    font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
    font-size: 11.5px;
    line-height: 1.45;
    white-space: pre-wrap;
    word-break: break-word;
    max-height: 240px;
    overflow: auto;
  }
  .te-consent {
    margin-top: 10px;
    padding: 10px 12px;
    border-radius: 8px;
    background: rgba(245, 158, 11, 0.12);
    border: 1px solid rgba(245, 158, 11, 0.35);
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    font-size: 12.5px;
    color: #fde68a;
  }
  .te-consent-buttons {
    display: flex;
    gap: 8px;
  }
  .te-btn {
    border-radius: 6px;
    font-size: 12px;
    font-family: inherit;
    padding: 4px 10px;
    cursor: pointer;
    border: 1px solid rgba(255, 255, 255, 0.16);
    background: #27272a;
    color: #f3f3f6;
  }
  .te-btn:hover {
    background: #323238;
  }
  .te-btn-primary {
    background: #2563eb;
    border-color: #3b82f6;
    color: #ffffff;
  }
  .te-btn-primary:hover {
    background: #1d4ed8;
  }
  .te-notice {
    margin-top: 8px;
    font-size: 12px;
    color: #a5f3fc;
  }
  .te-notice.te-notice-error {
    color: #fca5a5;
  }
  .te-state {
    border-radius: 12px;
    padding: 14px 16px;
    font-size: 13px;
    line-height: 1.45;
  }
  .te-state-loading {
    background: #1d1d20;
    border: 1px solid rgba(255, 255, 255, 0.08);
    color: #a1a1aa;
  }
  .te-state-empty {
    background: #191d1b;
    border: 1px solid rgba(52, 211, 153, 0.22);
    color: #d1fae5;
  }
  .te-state-empty .te-state-detail {
    color: #9ca3af;
    font-size: 12px;
    margin-top: 4px;
  }
  .te-state-error {
    background: rgba(127, 29, 29, 0.24);
    border: 1px solid rgba(248, 113, 113, 0.42);
    color: #fecaca;
  }
  .te-state-error .te-state-title {
    font-weight: 600;
    color: #fca5a5;
  }
  .te-state-error .te-state-detail {
    margin-top: 4px;
    font-size: 12px;
    color: #fed7d7;
    word-break: break-word;
  }
  .te-state-error .te-btn {
    margin-top: 10px;
  }
  .te-setup-link {
    margin-left: 12px;
    font-size: 12px;
    color: #b4d0ff;
  }
  .te-footer {
    margin-top: 12px;
    font-size: 12px;
    color: #7d7d87;
    overflow-wrap: anywhere;
  }
  :host([data-theme="light"]), :host([data-theme="light"]) .te-shell { color: #27272a; }
  :host([data-theme="light"]) .te-divider { border-top-color: rgba(0, 0, 0, 0.12); }
  :host([data-theme="light"]) .te-brand strong,
  :host([data-theme="light"]) .te-title { color: #18181b; }
  :host([data-theme="light"]) .te-refresh,
  :host([data-theme="light"]) .te-remove { color: #52525b; }
  :host([data-theme="light"]) .te-removed { color: #5b5b64; }
  :host([data-theme="light"]) .te-remove:hover,
  :host([data-theme="light"]) .te-refresh:hover { background: rgba(0, 0, 0, 0.06); color: #18181b; }
  :host([data-theme="light"]) .te-card { background: #ffffff; border-color: rgba(0, 0, 0, 0.12); }
  :host([data-theme="light"]) .te-card:hover { background: #fafafa; border-color: rgba(0, 0, 0, 0.22); }
  :host([data-theme="light"]) .te-repo-row,
  :host([data-theme="light"]) .te-repo-row svg,
  :host([data-theme="light"]) .te-meta,
  :host([data-theme="light"]) .te-footer { color: #5b5b64; }
  :host([data-theme="light"]) .te-source-link,
  :host([data-theme="light"]) .te-action,
  :host([data-theme="light"]) .te-setup-link { color: #1d4ed8; }
  :host([data-theme="light"]) .te-action:hover { color: #1e3a8a; }
  :host([data-theme="light"]) .te-context { border-top-color: rgba(0, 0, 0, 0.1); }
  :host([data-theme="light"]) .te-context pre { background: #f4f4f5; border-color: rgba(0, 0, 0, 0.1); color: #27272a; }
  :host([data-theme="light"]) .te-consent { color: #713f12; }
  :host([data-theme="light"]) .te-btn:not(.te-btn-primary) { background: #ffffff; border-color: rgba(0, 0, 0, 0.2); color: #18181b; }
  :host([data-theme="light"]) .te-btn:not(.te-btn-primary):hover { background: #f4f4f5; }
  :host([data-theme="light"]) .te-notice { color: #155e75; }
  :host([data-theme="light"]) .te-notice.te-notice-error { color: #b91c1c; }
  :host([data-theme="light"]) .te-state-loading { background: #ffffff; border-color: rgba(0, 0, 0, 0.12); color: #52525b; }
  :host([data-theme="light"]) .te-state-empty { background: #ecfdf5; border-color: rgba(4, 120, 87, 0.3); color: #064e3b; }
  :host([data-theme="light"]) .te-state-empty .te-state-detail { color: #4b5563; }
  :host([data-theme="light"]) .te-state-error { background: #fef2f2; border-color: rgba(185, 28, 28, 0.35); color: #7f1d1d; }
  :host([data-theme="light"]) .te-state-error .te-state-title { color: #991b1b; }
  :host([data-theme="light"]) .te-state-error .te-state-detail { color: #7f1d1d; }
`;

function svgIcon(paths: readonly string[], size = 14, className?: string): SVGSVGElement {
  const svg = document.createElementNS(SVG_NS, "svg");
  svg.setAttribute("width", String(size));
  svg.setAttribute("height", String(size));
  svg.setAttribute("viewBox", "0 0 16 16");
  svg.setAttribute("fill", "none");
  svg.setAttribute("aria-hidden", "true");
  if (className) svg.setAttribute("class", className);
  for (const d of paths) {
    const path = document.createElementNS(SVG_NS, "path");
    path.setAttribute("d", d);
    path.setAttribute("stroke", "currentColor");
    path.setAttribute("stroke-width", "1.4");
    path.setAttribute("stroke-linecap", "round");
    path.setAttribute("stroke-linejoin", "round");
    svg.append(path);
  }
  return svg;
}

// A neutral folder: the code host's own logo is a trademark and stays out of the product.
const REPO_PATHS = ["M2 4.5a1 1 0 0 1 1-1h3.2l1.5 1.7H13a1 1 0 0 1 1 1v5.6a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1Z"];
const REFRESH_PATHS = ["M13.5 8a5.5 5.5 0 1 1-1.35-3.6", "M13.5 2.5v2.75h-2.75"];
const EXPAND_PATHS = ["M9.5 2.5h4v4", "M6.5 13.5h-4v-4", "M13.5 2.5 9.25 6.75", "M2.5 13.5 6.75 9.25"];
const COPY_PATHS = ["M5.5 5.5h7v8h-7z", "M3.5 10.5h-1v-8h7v1"];
const REMOVE_PATHS = ["M4 4l8 8", "M12 4l-8 8"];
const INSERT_PATHS = ["M3 4v4.5a2 2 0 0 0 2 2h8", "M10.5 8 13 10.5 10.5 13"];

/** The toolbar icon, the same drawing as store/art/icon-16.svg. */
function dolphinIcon(): SVGSVGElement {
  const svg = svgIcon([], 16, "te-icon-brand");
  const body = document.createElementNS(SVG_NS, "path");
  body.setAttribute("fill", "#1597E5");
  body.setAttribute("d", "M6 4C6.2 2.8 6 1.5 5 0C7.5 .4 9 1.8 9.3 3.5C13 3.7 15 6 15 9C15 9.7 15.2 10.2 15.5 10.9C15.9 11.8 16 12.3 16 12.9C15.8 13.7 14.9 13.5 14.4 12.7C13 10.5 11 9 8.6 8C6.5 7.3 5 8.3 5 10C5.3 11.5 5.2 13 4.6 14.5C3.2 14.1 2.3 13.2 2.2 11.8C1.2 11.5 .3 10.7 0 9.4C1.5 9.5 2.3 8.8 2.5 7.7C2.9 5.7 4 4.4 6 4Z");
  const eye = document.createElementNS(SVG_NS, "rect");
  eye.setAttribute("fill", "#fff");
  eye.setAttribute("x", "12");
  eye.setAttribute("y", "7");
  eye.setAttribute("width", "1");
  eye.setAttribute("height", "1");
  const ball = document.createElementNS(SVG_NS, "circle");
  ball.setAttribute("fill", "#FFAB12");
  ball.setAttribute("cx", "9");
  ball.setAttribute("cy", "13");
  ball.setAttribute("r", "2");
  svg.append(body, eye, ball);
  return svg;
}

export function formatObservedTime(iso: string): string {
  const ts = Date.parse(iso);
  if (Number.isNaN(ts)) return iso;
  const diffMin = Math.round((Date.now() - ts) / 60_000);
  if (diffMin >= 0 && diffMin < 1) return "just now";
  if (diffMin >= 1 && diffMin < 60) return `${diffMin}m ago`;
  const diffHours = Math.round(diffMin / 60);
  if (diffHours >= 1 && diffHours < 24) return `${diffHours}h ago`;
  return iso.slice(0, 10);
}

/**
 * Renders the suggestion widget using strictly createElement + textContent (zero innerHTML).
 */
export function renderSuggestionsWidget(
  container: HTMLElement,
  state: CardsWidgetState,
  callbacks: CardsWidgetCallbacks,
  rerender: () => void,
): void {
  const focusKey = focusedKey(container);

  const shell = document.createElement("section");
  shell.className = "te-shell";
  shell.setAttribute("aria-label", "Repository suggestions");

  const divider = document.createElement("div");
  divider.className = "te-divider";

  const header = document.createElement("div");
  header.className = "te-header";

  const brand = document.createElement("div");
  brand.className = "te-brand";
  brand.append(dolphinIcon());
  const brandName = document.createElement("strong");
  brandName.textContent = "Repository suggestions";
  brand.append(brandName);

  const refreshBtn = document.createElement("button");
  refreshBtn.type = "button";
  refreshBtn.className = state.loading ? "te-refresh te-spinning" : "te-refresh";
  refreshBtn.setAttribute("aria-label", "Refresh repository suggestions");
  refreshBtn.title = "Refresh";
  refreshBtn.dataset.focusKey = "refresh";
  refreshBtn.disabled = state.loading;
  refreshBtn.append(svgIcon(REFRESH_PATHS, 15));
  refreshBtn.addEventListener("click", () => callbacks.onRefresh());

  header.append(brand, refreshBtn);
  divider.append(header);

  const { response } = state;
  const cards = visibleCards(state);
  if (state.loading && !response) {
    const loadingBox = document.createElement("div");
    loadingBox.className = "te-state te-state-loading";
    loadingBox.dataset.state = "loading";
    loadingBox.textContent = "Checking active repositories...";
    divider.append(loadingBox);
  } else if (state.outdated) {
    const outdatedBox = document.createElement("div");
    outdatedBox.className = "te-state";
    outdatedBox.dataset.state = "outdated";
    outdatedBox.setAttribute("role", "status");
    outdatedBox.textContent = "The extension was updated. Reload this page to see your cards.";
    divider.append(outdatedBox);
  } else if (!response || response.status === "error") {
    const errorBox = document.createElement("div");
    errorBox.className = "te-state te-state-error";
    errorBox.dataset.state = "error";
    errorBox.setAttribute("role", "alert");

    const title = document.createElement("div");
    title.className = "te-state-title";
    title.textContent = "Could not check repositories";

    const detail = document.createElement("div");
    detail.className = "te-state-detail";
    detail.textContent = response?.reason ?? "Local helper did not answer.";

    const retry = document.createElement("button");
    retry.type = "button";
    retry.className = "te-btn";
    retry.textContent = "Try again";
    retry.addEventListener("click", () => callbacks.onRefresh());

    const setup = document.createElement("a");
    setup.className = "te-setup-link";
    setup.href = SETUP_URL;
    setup.target = "_blank";
    setup.rel = "noopener noreferrer";
    setup.textContent = "Set up the local helper";

    errorBox.append(title, detail, retry, setup);
    divider.append(errorBox);
  } else if (cards.length === 0 && state.removedIds.size > 0 && response.cards.length > 0) {
    const clearedBox = document.createElement("div");
    clearedBox.className = "te-state te-state-empty";
    clearedBox.dataset.state = "cleared";

    const title = document.createElement("div");
    title.textContent = "No more cards. You removed them all.";

    const showAgain = document.createElement("button");
    showAgain.type = "button";
    showAgain.className = "te-btn te-show-again";
    showAgain.dataset.focusKey = "show-again";
    showAgain.textContent = "Show them again";
    showAgain.addEventListener("click", () => {
      state.removedIds.clear();
      state.lastRemovedId = null;
      rerender();
      focusCard(container, 0);
    });

    clearedBox.append(title, showAgain);
    divider.append(clearedBox);
  } else if (response.cards.length === 0) {
    const emptyBox = document.createElement("div");
    emptyBox.className = "te-state te-state-empty";
    emptyBox.dataset.state = "empty";

    const title = document.createElement("div");
    title.textContent = "Nothing open right now";

    const detail = document.createElement("div");
    detail.className = "te-state-detail";
    detail.textContent = `Checked ${response.repoCount} active repositories (${formatObservedTime(response.checkedAt)}).`;

    emptyBox.append(title, detail);
    divider.append(emptyBox);
  } else {
    const list = document.createElement("div");
    list.className = "te-list";
    list.dataset.state = "cards";

    for (const [index, card] of cards.entries()) {
      const article = document.createElement("article");
      article.className = "te-card";
      article.dataset.cardId = card.id;

      const repoRow = document.createElement("div");
      repoRow.className = "te-repo-row";
      repoRow.append(svgIcon(REPO_PATHS, 14));
      const repoSpan = document.createElement("span");
      repoSpan.textContent = card.repo;

      const removeBtn = document.createElement("button");
      removeBtn.type = "button";
      removeBtn.className = "te-remove";
      removeBtn.dataset.action = "remove";
      removeBtn.dataset.focusKey = `${card.id} remove`;
      removeBtn.setAttribute("aria-label", `Remove ${card.repo}: ${card.title}`);
      removeBtn.title = "Remove";
      removeBtn.append(svgIcon(REMOVE_PATHS, 14));
      removeBtn.addEventListener("click", () => {
        state.removedIds.add(card.id);
        state.lastRemovedId = card.id;
        state.cardNotices.delete(card.id);
        if (state.pendingConsent?.cardId === card.id) state.pendingConsent = null;
        rerender();
        focusCard(container, index);
      });
      repoRow.append(repoSpan, removeBtn);

      const titleEl = document.createElement("h3");
      titleEl.className = "te-title";
      titleEl.textContent = card.title;

      const metaRow = document.createElement("div");
      metaRow.className = "te-meta";
      const provSpan = document.createElement("span");
      provSpan.textContent = `${card.provenance} · ${formatObservedTime(card.observedAt)}`;
      metaRow.append(provSpan);

      if (isSafeHttpUrl(card.sourceUrl)) {
        const dot = document.createElement("span");
        dot.textContent = "·";
        const link = document.createElement("a");
        link.className = "te-source-link";
        link.href = card.sourceUrl;
        link.target = "_blank";
        link.rel = "noopener noreferrer";
        link.textContent = "Source";
        metaRow.append(dot, link);
      }

      const actions = document.createElement("div");
      actions.className = "te-actions";

      const isExpanded = state.expandedIds.has(card.id);
      const contextBtn = document.createElement("button");
      contextBtn.type = "button";
      contextBtn.className = "te-action";
      contextBtn.dataset.action = "context";
      contextBtn.dataset.focusKey = `${card.id} context`;
      contextBtn.setAttribute("aria-expanded", String(isExpanded));
      contextBtn.append(svgIcon(EXPAND_PATHS, 13));
      const contextLabel = document.createElement("span");
      contextLabel.textContent = isExpanded ? "Hide context" : "Full context";
      contextBtn.append(contextLabel);
      contextBtn.addEventListener("click", () => {
        if (state.expandedIds.has(card.id)) state.expandedIds.delete(card.id);
        else state.expandedIds.add(card.id);
        rerender();
      });

      const copyBtn = document.createElement("button");
      copyBtn.type = "button";
      copyBtn.className = "te-action";
      copyBtn.dataset.action = "copy";
      copyBtn.dataset.focusKey = `${card.id} copy`;
      copyBtn.append(svgIcon(COPY_PATHS, 13));
      const copyLabel = document.createElement("span");
      copyLabel.textContent = "Copy";
      copyBtn.append(copyLabel);
      copyBtn.addEventListener("click", async () => {
        try {
          await callbacks.onCopy(card);
          state.cardNotices.set(card.id, { text: "Prompt copied to clipboard." });
        } catch (error) {
          state.cardNotices.set(card.id, {
            text: error instanceof Error ? error.message : "Could not copy prompt.",
            isError: true,
          });
        }
        rerender();
      });

      const insertBtn = document.createElement("button");
      insertBtn.type = "button";
      insertBtn.className = "te-action";
      insertBtn.dataset.action = "insert";
      insertBtn.dataset.focusKey = `${card.id} insert`;
      insertBtn.append(svgIcon(INSERT_PATHS, 13));
      const insertLabel = document.createElement("span");
      insertLabel.textContent = "Insert";
      insertBtn.append(insertLabel);
      insertBtn.addEventListener("click", async () => {
        const outcome = await callbacks.onInsert(card, null);
        if (outcome.status === "needs-consent") {
          state.pendingConsent = { cardId: card.id, fingerprint: outcome.fingerprint };
          state.cardNotices.delete(card.id);
        } else {
          state.pendingConsent = null;
          state.cardNotices.set(card.id, {
            text: describeOutcome(outcome),
            isError: outcome.status !== "inserted",
          });
        }
        rerender();
      });

      actions.append(contextBtn, copyBtn, insertBtn);
      article.append(repoRow, titleEl, metaRow, actions);

      if (state.pendingConsent?.cardId === card.id) {
        const consentFingerprint = state.pendingConsent.fingerprint;
        const consentBar = document.createElement("div");
        consentBar.className = "te-consent";
        consentBar.dataset.consent = "open";

        const promptText = document.createElement("span");
        promptText.textContent = "The composer already holds text. Replace it?";

        const btnGroup = document.createElement("div");
        btnGroup.className = "te-consent-buttons";

        const replaceBtn = document.createElement("button");
        replaceBtn.type = "button";
        replaceBtn.className = "te-btn te-btn-primary";
        replaceBtn.dataset.action = "confirm-replace";
        replaceBtn.textContent = "Replace";
        replaceBtn.addEventListener("click", async () => {
          const outcome = await callbacks.onInsert(card, consentFingerprint);
          if (outcome.status === "needs-consent") {
            state.pendingConsent = { cardId: card.id, fingerprint: outcome.fingerprint };
            state.cardNotices.set(card.id, {
              text: "The composer text changed since you agreed. Replace it now?",
              isError: true,
            });
          } else {
            state.pendingConsent = null;
            state.cardNotices.set(card.id, {
              text: describeOutcome(outcome),
              isError: outcome.status !== "inserted",
            });
          }
          rerender();
        });

        const cancelBtn = document.createElement("button");
        cancelBtn.type = "button";
        cancelBtn.className = "te-btn";
        cancelBtn.dataset.action = "cancel-replace";
        cancelBtn.textContent = "Cancel";
        cancelBtn.addEventListener("click", () => {
          state.pendingConsent = null;
          state.cardNotices.delete(card.id);
          rerender();
        });

        btnGroup.append(replaceBtn, cancelBtn);
        consentBar.append(promptText, btnGroup);
        article.append(consentBar);
      }

      const notice = state.cardNotices.get(card.id);
      if (notice) {
        const noticeEl = document.createElement("div");
        noticeEl.className = notice.isError ? "te-notice te-notice-error" : "te-notice";
        noticeEl.setAttribute("role", "status");
        noticeEl.textContent = notice.text;
        article.append(noticeEl);
      }

      if (isExpanded) {
        const ctx = document.createElement("div");
        ctx.className = "te-context";
        const pre = document.createElement("pre");
        pre.textContent = card.promptMarkdown;
        ctx.append(pre);
        article.append(ctx);
      }

      list.append(article);
    }

    divider.append(list);
  }

  if (state.lastRemovedId !== null) {
    const removedId = state.lastRemovedId;
    const removedRow = document.createElement("div");
    removedRow.className = "te-removed";
    const removedText = document.createElement("span");
    removedText.textContent = "Card removed.";
    const undoBtn = document.createElement("button");
    undoBtn.type = "button";
    undoBtn.className = "te-action";
    undoBtn.dataset.action = "undo-remove";
    undoBtn.dataset.focusKey = "undo-remove";
    undoBtn.textContent = "Undo";
    undoBtn.addEventListener("click", () => {
      state.removedIds.delete(removedId);
      state.lastRemovedId = null;
      rerender();
      focusCard(container, Math.max(0, visibleCards(state).findIndex(card => card.id === removedId)));
    });
    removedRow.append(removedText, undoBtn);
    divider.append(removedRow);
  }

  const footer = document.createElement("div");
  footer.className = "te-footer";
  footer.textContent = `${DISCLOSURE} Independent project, not made by claude.ai.`;
  divider.append(footer);

  shell.append(divider);

  // Screen readers announce a change only in an element that was there before, so this one stays.
  let live = container.querySelector<HTMLElement>(":scope > .te-live");
  if (!live) {
    live = document.createElement("div");
    live.className = "te-live te-visually-hidden";
    live.setAttribute("role", "status");
    container.replaceChildren(live);
  }
  for (const old of container.querySelectorAll(":scope > .te-shell")) old.remove();
  container.prepend(shell);
  const announcement = state.lastRemovedId === null ? "" : `Card removed. ${cards.length} shown.`;
  if (live.textContent !== announcement) live.textContent = announcement;

  if (focusKey) findByFocusKey(container, focusKey)?.focus({ preventScroll: true });
}

/** Drawing again replaces every button, so the one with the keyboard focus is remembered by name. */
function focusedKey(container: HTMLElement): string | null {
  const active = (container.getRootNode() as Document | ShadowRoot).activeElement;
  return active instanceof HTMLElement && container.contains(active) ? (active.dataset.focusKey ?? null) : null;
}

function findByFocusKey(container: HTMLElement, key: string): HTMLElement | null {
  return Array.from(container.querySelectorAll<HTMLElement>("[data-focus-key]")).find(el => el.dataset.focusKey === key) ?? null;
}

/** After a removal the focus goes to the card that moved up, or to the last button that is left. */
function focusCard(container: HTMLElement, index: number): void {
  const buttons = container.querySelectorAll<HTMLElement>(".te-remove");
  const target = buttons[Math.min(index, buttons.length - 1)] ?? findByFocusKey(container, "show-again");
  target?.focus({ preventScroll: true });
}
