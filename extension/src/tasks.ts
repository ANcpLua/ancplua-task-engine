import type { TaskEnvelope } from "./envelope";

/**
 * The panel's stored state and the import rules (docs/chrome-extension-spec.md, "Behavior"). All
 * functions here are pure: they take a state and return a new one, so the rules are unit tested
 * without a browser. An imported envelope is never edited; a person's changes live in the draft.
 */

export interface StoredTask {
  readonly envelope: TaskEnvelope;
  readonly importedAt: string;
  /** The person's edited prompt, or null to use the engine's prompt. */
  readonly draft: string | null;
  /** True after a newer envelope was adopted while a draft existed: the draft was written against older evidence. */
  readonly draftStale: boolean;
  /** A newer envelope for the same task, waiting for the person to choose. */
  readonly pending: TaskEnvelope | null;
}

export interface PanelState {
  readonly version: 1;
  readonly tasks: Readonly<Record<string, StoredTask>>;
}

export const emptyState: PanelState = { version: 1, tasks: {} };

export interface ImportReport {
  readonly added: number;
  readonly unchanged: number;
  readonly updatesPending: number;
}

/** Same evidence, commit and prompt: importing it again changes nothing. The prompt covers title and criteria too. */
function sameTask(a: TaskEnvelope, b: TaskEnvelope): boolean {
  return a.task.evidenceHash === b.task.evidenceHash && a.baseCommit === b.baseCommit && a.task.promptMarkdown === b.task.promptMarkdown;
}

export function importEnvelopes(state: PanelState, envelopes: readonly TaskEnvelope[], now: Date): { state: PanelState; report: ImportReport } {
  const tasks: Record<string, StoredTask> = { ...state.tasks };
  let added = 0;
  let unchanged = 0;
  let updatesPending = 0;
  for (const envelope of envelopes) {
    const id = envelope.task.taskId;
    const existing = tasks[id];
    if (!existing) {
      tasks[id] = { envelope, importedAt: now.toISOString(), draft: null, draftStale: false, pending: null };
      added++;
    } else if (sameTask(existing.envelope, envelope) || (existing.pending && sameTask(existing.pending, envelope))) {
      unchanged++;
    } else {
      tasks[id] = { ...existing, pending: envelope };
      updatesPending++;
    }
  }
  return { state: { version: 1, tasks }, report: { added, unchanged, updatesPending } };
}

function change(state: PanelState, taskId: string, update: (task: StoredTask) => StoredTask | null): PanelState {
  const task = state.tasks[taskId];
  if (!task) return state;
  const tasks: Record<string, StoredTask> = { ...state.tasks };
  const next = update(task);
  if (next) tasks[taskId] = next;
  else delete tasks[taskId];
  return { version: 1, tasks };
}

/** "Use new": the pending envelope replaces the current one; an existing draft is marked as based on older evidence. */
export function adoptPending(state: PanelState, taskId: string): PanelState {
  return change(state, taskId, task => task.pending
    ? { ...task, envelope: task.pending, pending: null, draftStale: task.draft !== null }
    : task);
}

export function keepCurrent(state: PanelState, taskId: string): PanelState {
  return change(state, taskId, task => ({ ...task, pending: null }));
}

export function removeTask(state: PanelState, taskId: string): PanelState {
  return change(state, taskId, () => null);
}

/** Stores the person's edit; text equal to the engine's prompt clears the draft. */
export function setDraft(state: PanelState, taskId: string, text: string): PanelState {
  return change(state, taskId, task => text === task.envelope.task.promptMarkdown
    ? { ...task, draft: null, draftStale: false }
    : { ...task, draft: text });
}

export function resetDraft(state: PanelState, taskId: string): PanelState {
  return change(state, taskId, task => ({ ...task, draft: null, draftStale: false }));
}

/** The text a handoff uses: the draft when there is one, otherwise the engine's prompt. */
export function promptFor(task: StoredTask): string {
  return task.draft ?? task.envelope.task.promptMarkdown;
}

/** Tasks in a stable order for the list: repository, then title. */
export function orderedTasks(state: PanelState): StoredTask[] {
  return Object.values(state.tasks).sort((a, b) =>
    `${a.envelope.repository.owner}/${a.envelope.repository.name}`.localeCompare(`${b.envelope.repository.owner}/${b.envelope.repository.name}`)
    || a.envelope.task.title.localeCompare(b.envelope.task.title)
    || a.envelope.task.taskId.localeCompare(b.envelope.task.taskId));
}

export const STORAGE_KEY = "ancplua.taskPanel.v1";

/** The stored state, or empty when nothing readable is stored, instead of breaking the panel. */
export function readState(stored: unknown): PanelState {
  const state = stored as PanelState | undefined;
  return state?.version === 1 && typeof state.tasks === "object" && state.tasks !== null ? state : emptyState;
}

export async function loadState(): Promise<PanelState> {
  return readState((await chrome.storage.local.get(STORAGE_KEY))[STORAGE_KEY]);
}

export async function saveState(state: PanelState): Promise<void> {
  await chrome.storage.local.set({ [STORAGE_KEY]: state });
}
