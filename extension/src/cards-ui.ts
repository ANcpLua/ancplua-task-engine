import type { SuggestionCard, SuggestionsResponse } from "../../helper/src/types";
import type { InsertOutcome } from "./handoff";
import { describeOutcome, isSafeHttpUrl } from "./handoff";

const SVG_NS = "http://www.w3.org/2000/svg";

export interface CardsWidgetCallbacks {
  readonly onRefresh: () => void;
  readonly onCopy: (card: SuggestionCard) => Promise<void>;
  readonly onInsert: (card: SuggestionCard, replaceFingerprint: string | null) => Promise<InsertOutcome>;
}

export interface CardsWidgetState {
  loading: boolean;
  response: SuggestionsResponse | null;
  readonly expandedIds: Set<string>;
  pendingConsent: { readonly cardId: string; readonly fingerprint: string } | null;
  readonly cardNotices: Map<string, { readonly text: string; readonly isError?: boolean }>;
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
    color: #8bb4f7;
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
  .te-footer {
    margin-top: 12px;
    font-size: 12px;
    color: #7d7d87;
    overflow-wrap: anywhere;
  }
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

function repoIcon(): SVGSVGElement {
  const svg = document.createElementNS(SVG_NS, "svg");
  svg.setAttribute("width", "14");
  svg.setAttribute("height", "14");
  svg.setAttribute("viewBox", "0 0 16 16");
  svg.setAttribute("fill", "currentColor");
  svg.setAttribute("aria-hidden", "true");
  const path = document.createElementNS(SVG_NS, "path");
  path.setAttribute(
    "d",
    "M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.013 8.013 0 0016 8c0-4.42-3.58-8-8-8z",
  );
  svg.append(path);
  return svg;
}

const BRAND_PATHS = ["M2 5.5 8 2.5l6 3-6 3-6-3Z", "M2 8.5 8 11.5l6-3", "M2 11.5 8 14.5l6-3"];
const REFRESH_PATHS = ["M13.5 8a5.5 5.5 0 1 1-1.35-3.6", "M13.5 2.5v2.75h-2.75"];
const EXPAND_PATHS = ["M9.5 2.5h4v4", "M6.5 13.5h-4v-4", "M13.5 2.5 9.25 6.75", "M2.5 13.5 6.75 9.25"];
const COPY_PATHS = ["M5.5 5.5h7v8h-7z", "M3.5 10.5h-1v-8h7v1"];
const INSERT_PATHS = ["M3 4v4.5a2 2 0 0 0 2 2h8", "M10.5 8 13 10.5 10.5 13"];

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
  container.replaceChildren();

  const shell = document.createElement("section");
  shell.className = "te-shell";
  shell.setAttribute("aria-label", "ANcpLua Repository suggestions");

  const divider = document.createElement("div");
  divider.className = "te-divider";

  const header = document.createElement("div");
  header.className = "te-header";

  const brand = document.createElement("div");
  brand.className = "te-brand";
  brand.append(svgIcon(BRAND_PATHS, 15, "te-icon-brand"));
  const brandName = document.createElement("strong");
  brandName.textContent = "ANCPLUA";
  const brandSep = document.createElement("span");
  brandSep.textContent = "·";
  const brandSub = document.createElement("span");
  brandSub.textContent = "Repository suggestions";
  brand.append(brandName, brandSep, brandSub);

  const refreshBtn = document.createElement("button");
  refreshBtn.type = "button";
  refreshBtn.className = state.loading ? "te-refresh te-spinning" : "te-refresh";
  refreshBtn.setAttribute("aria-label", "Refresh repository suggestions");
  refreshBtn.title = "Refresh";
  refreshBtn.disabled = state.loading;
  refreshBtn.append(svgIcon(REFRESH_PATHS, 15));
  refreshBtn.addEventListener("click", () => callbacks.onRefresh());

  header.append(brand, refreshBtn);
  divider.append(header);

  const { response } = state;
  if (state.loading && !response) {
    const loadingBox = document.createElement("div");
    loadingBox.className = "te-state te-state-loading";
    loadingBox.dataset.state = "loading";
    loadingBox.textContent = "Checking active repositories...";
    divider.append(loadingBox);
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

    errorBox.append(title, detail, retry);
    divider.append(errorBox);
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

    for (const card of response.cards) {
      const article = document.createElement("article");
      article.className = "te-card";
      article.dataset.cardId = card.id;

      const repoRow = document.createElement("div");
      repoRow.className = "te-repo-row";
      repoRow.append(repoIcon());
      const repoSpan = document.createElement("span");
      repoSpan.textContent = card.repo;
      repoRow.append(repoSpan);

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

  const footer = document.createElement("div");
  footer.className = "te-footer";
  footer.textContent = "Powered by your local Task Engine · No provider API";
  divider.append(footer);

  shell.append(divider);
  container.append(shell);
}
