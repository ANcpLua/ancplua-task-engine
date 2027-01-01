export const GH_NOT_INSTALLED_MESSAGE =
  "GitHub CLI (gh) is not installed. Install it from https://cli.github.com and run `gh auth login`.";

export const GH_NOT_SIGNED_IN_MESSAGE =
  "GitHub CLI is not signed in. Run `gh auth login` and try again.";

/**
 * How long one call may take. Every request to the helper waits for the check that is under way, so until 2027-01-01 a
 * single call that hung, as after the computer slept, kept all later ones waiting until the helper was restarted.
 */
const GH_TIMEOUT_MS = 20_000;

export interface GhExecResult {
  readonly exitCode: number;
  readonly stdout: string;
  readonly stderr: string;
  readonly notFound?: boolean;
}

export type GhExec = (args: readonly string[]) => Promise<GhExecResult>;

export interface ExecGhOptions {
  readonly command?: string;
  readonly timeoutMs?: number;
}

function isNotFound(error: unknown): boolean {
  return error instanceof Error && ((error as NodeJS.ErrnoException).code === "ENOENT" || /\bENOENT\b|Executable not found/i.test(error.message));
}

export async function execGh(args: readonly string[], options: ExecGhOptions = {}): Promise<GhExecResult> {
  const timeoutMs = options.timeoutMs ?? GH_TIMEOUT_MS;
  let proc: Bun.Subprocess<"ignore", "pipe", "pipe">;
  try {
    proc = Bun.spawn([options.command ?? "gh", ...args], {
      stdin: "ignore",
      stdout: "pipe",
      stderr: "pipe",
      timeout: timeoutMs,
      killSignal: "SIGKILL",
    });
  } catch (error) {
    if (isNotFound(error)) return { exitCode: -1, stdout: "", stderr: "", notFound: true };
    throw error;
  }
  const [stdout, stderr, exitCode] = await Promise.all([
    new Response(proc.stdout).text(),
    new Response(proc.stderr).text(),
    proc.exited,
  ]);
  if (proc.signalCode === "SIGKILL") {
    return { exitCode: -1, stdout: "", stderr: `gh was stopped before it answered (the limit is ${timeoutMs / 1000} seconds)` };
  }
  return { exitCode, stdout, stderr };
}
