/**
 * The function the panel injects into a claude.ai tab to put a prompt into the composer
 * (docs/chrome-extension-spec.md, "Handoff"). chrome.scripting serializes it, so it must not use
 * anything outside its own body. It never presses Enter, clicks a button or submits a form.
 */

export type InsertResult =
  | { readonly status: "inserted" }
  /** The composer holds text; `fingerprint` identifies it, so a later Replace can refuse if it changed. */
  | { readonly status: "needs-consent"; readonly existingLength: number; readonly fingerprint: string }
  | { readonly status: "no-composer" }
  | { readonly status: "ambiguous"; readonly count: number }
  | { readonly status: "mismatch"; readonly expectedLength: number; readonly actualLength: number };

/**
 * @param replaceFingerprint null to insert only into an empty composer; the fingerprint from an earlier
 * needs-consent answer to replace exactly the text the person agreed to replace.
 */
export function insertIntoComposer(text: string, replaceFingerprint: string | null): InsertResult {
  const normalize = (value: string): string => value.replace(/\s+/g, " ").trim();
  // FNV-1a over the normalized text: enough to notice that the composer changed since the consent.
  const fingerprintOf = (value: string): string => {
    let hash = 0x811c9dc5;
    for (let i = 0; i < value.length; i++) {
      hash ^= value.charCodeAt(i);
      hash = Math.imul(hash, 0x01000193) >>> 0;
    }
    return `${value.length}:${hash.toString(16)}`;
  };

  const visible = (element: HTMLElement): boolean => {
    const box = element.getBoundingClientRect();
    const style = getComputedStyle(element);
    return box.width > 0 && box.height > 0 && style.visibility !== "hidden" && style.display !== "none";
  };

  const editable = (element: HTMLElement): boolean => {
    if (element instanceof HTMLTextAreaElement) return !element.disabled && !element.readOnly;
    return element.isContentEditable && element.getAttribute("aria-readonly") !== "true" && element.getAttribute("aria-disabled") !== "true";
  };

  // The outermost usable editable elements only: an editor's own nested contenteditable parts are not
  // composers, and hidden/disabled/aria-hidden ancestors must not hide a usable inner composer.
  const all = Array.from(document.querySelectorAll<HTMLElement>("textarea, [contenteditable]"));
  const usable = all.filter(element =>
    visible(element)
    && editable(element)
    && !element.closest("[aria-hidden='true'], [inert]"));
  const candidates = usable.filter(element =>
    !usable.some(other => other !== element && other.contains(element)));

  if (candidates.length === 0) return { status: "no-composer" };
  if (candidates.length > 1) return { status: "ambiguous", count: candidates.length };
  const composer = candidates[0]!;

  const read = (): string => composer instanceof HTMLTextAreaElement ? composer.value : composer.innerText;
  const existing = read();
  if (normalize(existing).length > 0) {
    const fingerprint = fingerprintOf(normalize(existing));
    if (fingerprint !== replaceFingerprint) return { status: "needs-consent", existingLength: existing.length, fingerprint };
  }

  composer.focus();
  if (composer instanceof HTMLTextAreaElement) {
    // The native setter, so frameworks that track the value see the change through the input event.
    const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")?.set;
    setter?.call(composer, text);
    composer.dispatchEvent(new Event("input", { bubbles: true }));
  } else {
    const selection = window.getSelection();
    const range = document.createRange();
    range.selectNodeContents(composer);
    selection?.removeAllRanges();
    selection?.addRange(range);

    // Rich editors handle paste themselves and keep paragraphs; a plain contenteditable ignores a
    // synthetic paste, so insertText follows when nobody took the event.
    const data = new DataTransfer();
    data.setData("text/plain", text);
    const paste = new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true });
    const handled = !composer.dispatchEvent(paste);
    if (!handled) document.execCommand("insertText", false, text);
  }

  const actual = read();
  return normalize(actual) === normalize(text)
    ? { status: "inserted" }
    : { status: "mismatch", expectedLength: text.length, actualLength: actual.length };
}
