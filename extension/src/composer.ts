/**
 * Locates the unique chat composer on claude.ai and safely inserts text without ever submitting.
 * Never presses Enter, never clicks a button, and never submits a form.
 */

export type InsertResult =
  | { readonly status: "inserted" }
  /** The composer holds text; `fingerprint` identifies it, so a later Replace refuses if it changed. */
  | { readonly status: "needs-consent"; readonly existingLength: number; readonly fingerprint: string }
  | { readonly status: "no-composer" }
  | { readonly status: "ambiguous"; readonly count: number }
  | { readonly status: "mismatch"; readonly expectedLength: number; readonly actualLength: number };

export type ComposerLookup =
  | { readonly status: "found"; readonly composer: HTMLElement }
  | { readonly status: "no-composer" }
  | { readonly status: "ambiguous"; readonly count: number };

const normalize = (value: string): string => value.replace(/\s+/g, " ").trim();

const stripRenderedMarkdownSyntax = (value: string): string =>
  value
    .split(/\r?\n/)
    .map(line =>
      line
        .replace(/^\s*(?:>\s*)+/, "")
        .replace(/^\s{0,3}#{1,6}\s+/, "")
        .replace(/^\s*[-*+]\s+/, ""),
    )
    .join("\n");

/**
 * Verifies that the composer holds the full prompt, allowing rich-text editors like ProseMirror on
 * claude.ai that turn pasted Markdown blockquotes (`> ...`) or list/heading prefixes into styled blocks.
 */
export function matchesInsertedText(expected: string, actual: string): boolean {
  const normExpected = normalize(expected);
  const normActual = normalize(actual);
  if (normActual === normExpected) return true;
  const renderedExpected = normalize(stripRenderedMarkdownSyntax(expected));
  return renderedExpected.length > 0 && normActual === renderedExpected;
}

// FNV-1a over normalized text: detects if the person kept typing after consent was requested.
const fingerprintOf = (value: string): string => {
  let hash = 0x811c9dc5;
  for (let i = 0; i < value.length; i++) {
    hash ^= value.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193) >>> 0;
  }
  return `${value.length}:${hash.toString(16)}`;
};

const isVisible = (element: HTMLElement): boolean => {
  const box = element.getBoundingClientRect();
  const style = getComputedStyle(element);
  return box.width > 0 && box.height > 0 && style.visibility !== "hidden" && style.display !== "none";
};

// Text fields inside these are search or settings fields that open over the page, never the composer.
const OVERLAY = "dialog, [role='dialog'], [role='alertdialog'], [aria-modal='true'], [popover]";
const SEARCH_FIELD = "[role='search'], [role='searchbox'], [role='combobox']";

/** While a window lies over the page, its composer is hidden from assistive technology but still there. */
export const isOverlayOpen = (doc: Document = document): boolean =>
  Array.from(doc.querySelectorAll<HTMLElement>(OVERLAY)).some(isVisible);

const isEditable = (element: HTMLElement): boolean => {
  if (element instanceof HTMLTextAreaElement) return !element.disabled && !element.readOnly;
  return (
    element.isContentEditable
    && element.getAttribute("aria-readonly") !== "true"
    && element.getAttribute("aria-disabled") !== "true"
  );
};

export function findUniqueComposer(doc: Document = document): ComposerLookup {
  const all = Array.from(doc.querySelectorAll<HTMLElement>("textarea, [contenteditable]"));
  const usable = all.filter(
    element =>
      isVisible(element)
      && isEditable(element)
      && !element.closest("[aria-hidden='true'], [inert]")
      && !element.closest("#ancplua-task-engine-root")
      && !element.closest(OVERLAY)
      && !element.closest(SEARCH_FIELD),
  );
  const candidates = usable.filter(
    element => !usable.some(other => other !== element && other.contains(element)),
  );

  if (candidates.length === 0) return { status: "no-composer" };
  if (candidates.length > 1) return { status: "ambiguous", count: candidates.length };
  return { status: "found", composer: candidates[0]! };
}

/**
 * Finds the visual container directly wrapping the composer box so suggestion cards mount right underneath it.
 */
export function findComposerAnchor(composer: HTMLElement): HTMLElement {
  const form = composer.closest("form");
  if (form instanceof HTMLElement && form !== document.body && form !== document.documentElement) {
    return form;
  }
  const fieldset = composer.closest("fieldset");
  if (fieldset instanceof HTMLElement && fieldset !== document.body) {
    return fieldset;
  }
  let node: HTMLElement = composer;
  while (
    node.parentElement
    && node.parentElement !== document.body
    && node.parentElement !== document.documentElement
    && node.parentElement.tagName !== "MAIN"
  ) {
    const parentBox = node.parentElement.getBoundingClientRect();
    if (parentBox.height > 320) break;
    node = node.parentElement;
  }
  return node;
}

const READBACK_LIMIT_MS = 1_000;
const READBACK_STEP_MS = 16;

/**
 * claude.ai draws pasted text only after the paste event has returned, so the text is read until it
 * matches or the limit is over. A timer, not an animation frame: those stop in a hidden tab.
 *
 * @param replaceFingerprint null to insert only into an empty composer; the fingerprint from an earlier
 * needs-consent answer to replace exactly the text the person agreed to replace.
 */
export async function insertIntoComposer(
  text: string,
  replaceFingerprint: string | null,
  doc: Document = document,
): Promise<InsertResult> {
  const found = findUniqueComposer(doc);
  if (found.status !== "found") return found;
  const { composer } = found;

  const read = (): string => (composer instanceof HTMLTextAreaElement ? composer.value : composer.innerText);
  const existing = read();
  if (normalize(existing).length > 0) {
    // A second click on the same card changes nothing and asks nothing.
    if (matchesInsertedText(text, existing)) return { status: "inserted" };
    const fingerprint = fingerprintOf(normalize(existing));
    if (fingerprint !== replaceFingerprint) {
      return { status: "needs-consent", existingLength: existing.length, fingerprint };
    }
  }

  composer.focus();
  if (composer instanceof HTMLTextAreaElement) {
    const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")?.set;
    setter?.call(composer, text);
    composer.dispatchEvent(new Event("input", { bubbles: true }));
  } else {
    const selection = window.getSelection();
    const range = doc.createRange();
    range.selectNodeContents(composer);
    selection?.removeAllRanges();
    selection?.addRange(range);

    const data = new DataTransfer();
    data.setData("text/plain", text);
    const paste = new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true });
    const handled = !composer.dispatchEvent(paste);
    if (!handled) doc.execCommand("insertText", false, text);
  }

  let actual = read();
  const deadline = Date.now() + READBACK_LIMIT_MS;
  while (!matchesInsertedText(text, actual) && Date.now() < deadline) {
    await new Promise(resolve => setTimeout(resolve, READBACK_STEP_MS));
    actual = read();
  }
  return matchesInsertedText(text, actual)
    ? { status: "inserted" }
    : { status: "mismatch", expectedLength: text.length, actualLength: actual.length };
}
