import { parseImport, type TaskEnvelope } from "./envelope";
import { type Consent, copyText, describe, insertIntoClaude, openClaude } from "./handoff";
import {
  adoptPending, importEnvelopes, keepCurrent, loadState, orderedTasks, promptFor, readState, removeTask, resetDraft, saveState, setDraft,
  STORAGE_KEY, type PanelState, type StoredTask,
} from "./tasks";

/**
 * The side panel. Every text from an envelope is set with textContent: the files are untrusted, and
 * nothing in them is parsed as HTML.
 */

function element<T extends HTMLElement>(id: string): T {
  const found = document.getElementById(id);
  if (!found) throw new Error(`The side panel is missing #${id}.`);
  return found as T;
}

const ui = {
  status: element<HTMLParagraphElement>("status"),
  importInput: element<HTMLInputElement>("import"),
  listView: element<HTMLElement>("list-view"),
  list: element<HTMLUListElement>("task-list"),
  empty: element<HTMLDivElement>("empty"),
  detailView: element<HTMLElement>("detail-view"),
  back: element<HTMLButtonElement>("back"),
  pending: element<HTMLDivElement>("pending"),
  useNew: element<HTMLButtonElement>("use-new"),
  keepCurrent: element<HTMLButtonElement>("keep-current"),
  repo: element<HTMLParagraphElement>("repo"),
  title: element<HTMLHeadingElement>("title"),
  key: element<HTMLParagraphElement>("key"),
  copy: element<HTMLButtonElement>("copy"),
  open: element<HTMLButtonElement>("open"),
  insert: element<HTMLButtonElement>("insert"),
  consent: element<HTMLDivElement>("consent"),
  replace: element<HTMLButtonElement>("replace"),
  cancelReplace: element<HTMLButtonElement>("cancel-replace"),
  findings: element<HTMLOListElement>("findings"),
  criteria: element<HTMLOListElement>("criteria"),
  draftState: element<HTMLParagraphElement>("draft-state"),
  draft: element<HTMLTextAreaElement>("draft"),
  reset: element<HTMLButtonElement>("reset"),
  remove: element<HTMLButtonElement>("remove"),
};

let state: PanelState = await loadState();
let selected: string | null = null;
let consent: Consent | null = null;
let commitQueue: Promise<void> = Promise.resolve();

function say(message: string, isError = false): void {
  ui.status.textContent = message;
  ui.status.classList.toggle("error", isError);
}

/**
 * Applies a change to the stored state as it is now, serialized per panel so rapid edits never
 * overtake each other (another window still reads/writes via chrome.storage.local and notifies
 * this panel through storage.onChanged).
 */
function commit(change: (current: PanelState) => PanelState): Promise<void> {
  const next = commitQueue.then(async () => {
    state = change(await loadState());
    await saveState(state);
    render();
  });
  commitQueue = next.catch(() => undefined);
  return next;
}

function make<K extends keyof HTMLElementTagNameMap>(tag: K, className?: string, text?: string): HTMLElementTagNameMap[K] {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

function repoLine(envelope: TaskEnvelope): string {
  return `${envelope.repository.owner}/${envelope.repository.name} @ ${envelope.baseCommit.slice(0, 12)}`
    + (envelope.run.complete ? "" : " · incomplete scan");
}

function renderList(): void {
  const tasks = orderedTasks(state);
  ui.list.replaceChildren(...tasks.map(task => {
    const item = make("li");
    const button = make("button", "task");
    button.type = "button";
    button.dataset.taskId = task.envelope.task.taskId;
    const name = make("span", "name", task.envelope.task.title);
    if (task.pending) name.append(make("span", "badge", "update"));
    const count = task.envelope.task.findings.length;
    button.append(
      make("span", "repo", repoLine(task.envelope)),
      name,
      make("span", "facts", `${task.envelope.task.shortId} · ${count} ${count === 1 ? "finding" : "findings"}`),
    );
    button.addEventListener("click", () => {
      selected = task.envelope.task.taskId;
      say("");
      render();
    });
    item.append(button);
    return item;
  }));
  ui.empty.hidden = tasks.length > 0;
}

function renderDetail(task: StoredTask): void {
  const { envelope } = task;
  ui.pending.hidden = task.pending === null;
  ui.repo.textContent = repoLine(envelope);
  ui.title.textContent = envelope.task.title;
  ui.key.textContent = `${envelope.task.readableKey} · ${envelope.task.shortId}`;
  ui.findings.replaceChildren(...envelope.task.findings.map(finding => {
    const item = make("li");
    const where = `${finding.location.path}:${finding.location.startLine}${finding.location.startColumn ? `:${finding.location.startColumn}` : ""}`;
    item.append(make("span", "where", `${where} (${finding.severity})`), make("pre", undefined, finding.message));
    return item;
  }));
  ui.criteria.replaceChildren(...envelope.task.acceptanceCriteria.map(criterion => make("li", undefined, criterion)));
  if (document.activeElement !== ui.draft) ui.draft.value = promptFor(task);
  ui.draftState.textContent = task.draft === null
    ? "The engine's prompt. Edits are saved as your draft; the imported task stays unchanged."
    : task.draftStale
      ? "Your draft was written against older evidence. Reset it to see the current prompt."
      : "Your edited draft. Reset to return to the engine's prompt.";
}

function render(): void {
  const task = selected ? state.tasks[selected] : undefined;
  if (!task) selected = null;
  ui.listView.hidden = task !== undefined;
  ui.detailView.hidden = task === undefined;
  ui.consent.hidden = true;
  consent = null;
  if (task) renderDetail(task);
  else renderList();
}

function current(): StoredTask {
  const task = selected ? state.tasks[selected] : undefined;
  if (!task) throw new Error("No task is selected.");
  return task;
}

async function importFiles(files: FileList): Promise<void> {
  const envelopes: TaskEnvelope[] = [];
  const problems: string[] = [];
  for (const file of Array.from(files)) {
    const parsed = parseImport(await file.text());
    if (parsed.ok) envelopes.push(...parsed.envelopes);
    else problems.push(`${file.name}: ${parsed.error}`);
  }
  let report = { added: 0, unchanged: 0, updatesPending: 0 };
  if (envelopes.length > 0) {
    await commit(current => {
      const result = importEnvelopes(current, envelopes, new Date());
      report = result.report;
      return result.state;
    });
  }
  const parts = [`${report.added} added`, `${report.unchanged} already imported`];
  if (report.updatesPending > 0) parts.push(`${report.updatesPending} with newer evidence to review`);
  say(problems.length > 0 ? `${parts.join(", ")}. Not imported: ${problems.join(" ")}` : `${parts.join(", ")}.`, problems.length > 0);
}

async function copyPrompt(prefix = ""): Promise<boolean> {
  try {
    await copyText(promptFor(current()));
    say(prefix || "Prompt copied. Paste it into a Claude chat.");
    return true;
  } catch (error) {
    say(`${prefix} Copying failed: ${error instanceof Error ? error.message : String(error)}. Select the prompt below and copy it by hand.`, true);
    return false;
  }
}

async function insert(agreed: Consent | null): Promise<void> {
  ui.consent.hidden = true;
  consent = null;
  let outcome;
  try {
    outcome = await insertIntoClaude(promptFor(current()), agreed);
  } catch {
    await copyPrompt("Could not reach the Claude tab. The prompt was copied instead; paste it into a chat.");
    return;
  }
  if (outcome.status === "inserted") {
    say(describe(outcome));
  } else if (outcome.status === "needs-consent") {
    // The consent covers this tab and this text only; Replace refuses if either changed.
    consent = outcome.consent;
    say(agreed ? "The composer text changed since you agreed. Replace it now?" : describe(outcome));
    ui.consent.hidden = false;
  } else {
    await copyPrompt(describe(outcome));
  }
}

function guarded(action: () => Promise<unknown>): () => void {
  return () => {
    action().catch((error: unknown) => say(error instanceof Error ? error.message : String(error), true));
  };
}

ui.importInput.addEventListener("change", guarded(async () => {
  if (ui.importInput.files && ui.importInput.files.length > 0) await importFiles(ui.importInput.files);
  ui.importInput.value = "";
}));
ui.back.addEventListener("click", () => {
  selected = null;
  say("");
  render();
});
ui.useNew.addEventListener("click", guarded(() => commit(s => adoptPending(s, current().envelope.task.taskId))));
ui.keepCurrent.addEventListener("click", guarded(() => commit(s => keepCurrent(s, current().envelope.task.taskId))));
ui.copy.addEventListener("click", guarded(() => copyPrompt()));
ui.open.addEventListener("click", guarded(async () => {
  await openClaude();
  say("Opened a new Claude chat. Use Insert into Claude, or paste the copied prompt.");
}));
ui.insert.addEventListener("click", guarded(() => insert(null)));
ui.replace.addEventListener("click", guarded(() => insert(consent)));
ui.cancelReplace.addEventListener("click", () => {
  ui.consent.hidden = true;
  consent = null;
  say("Nothing was changed in the composer.");
});
ui.draft.addEventListener("input", guarded(async () => {
  const id = current().envelope.task.taskId;
  const text = ui.draft.value;
  await commit(s => setDraft(s, id, text));
}));
ui.reset.addEventListener("click", guarded(async () => {
  ui.draft.blur();
  const id = current().envelope.task.taskId;
  await commit(s => resetDraft(s, id));
}));
ui.remove.addEventListener("click", guarded(async () => {
  const id = current().envelope.task.taskId;
  selected = null;
  await commit(s => removeTask(s, id));
  say("Task removed from this browser.");
}));

// Another panel (another window) changed the tasks: show its changes here too.
chrome.storage.onChanged.addListener((changes, area) => {
  const change = changes[STORAGE_KEY];
  if (area !== "local" || !change) return;
  state = readState(change.newValue);
  render();
});

render();
document.documentElement.dataset.ready = "true";
