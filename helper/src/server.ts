import { collectSuggestions, type CollectDeps } from "./collect";
import type { SuggestionsResponse } from "./types";

export const DEFAULT_PORT = 47831;
export const DEFAULT_CACHE_TTL_MS = 60_000;

export interface HelperServerOptions {
  readonly port?: number;
  readonly hostname?: string;
  readonly cacheTtlMs?: number;
  readonly collect?: () => Promise<SuggestionsResponse>;
  readonly deps?: CollectDeps;
}

export interface RunningHelperServer {
  readonly port: number;
  readonly url: string;
  stop(): void;
}

export function startHelperServer(options: HelperServerOptions = {}): RunningHelperServer {
  const port = options.port ?? Number(process.env.TASK_ENGINE_PORT ?? DEFAULT_PORT);
  const hostname = options.hostname ?? "127.0.0.1";
  const cacheTtlMs = options.cacheTtlMs ?? DEFAULT_CACHE_TTL_MS;
  const runCollect = options.collect ?? (() => collectSuggestions(options.deps));

  let cached: { readonly response: SuggestionsResponse; readonly expiresAt: number } | null = null;
  let inflight: Promise<SuggestionsResponse> | null = null;

  async function getSuggestions(forceRefresh: boolean): Promise<SuggestionsResponse> {
    const now = Date.now();
    if (!forceRefresh && cached && now < cached.expiresAt) {
      return cached.response;
    }
    if (!inflight) {
      inflight = runCollect()
        .then(response => {
          // Never cache errors so a retry immediately tries GitHub again.
          if (response.status === "ok") {
            cached = { response, expiresAt: Date.now() + cacheTtlMs };
          } else {
            cached = null;
          }
          return response;
        })
        .finally(() => {
          inflight = null;
        });
    }
    return inflight;
  }

  const server = Bun.serve({
    hostname,
    port,
    async fetch(req) {
      const activePort = server.port ?? port;
      const hostHeader = (req.headers.get("host") ?? "").trim().toLowerCase();
      if (hostHeader !== `127.0.0.1:${activePort}` && hostHeader !== `localhost:${activePort}`) {
        return Response.json(
          { error: "Forbidden host" },
          { status: 403, headers: { "Cache-Control": "no-store" } },
        );
      }

      // The browser says where a request comes from: `none` for the extension and the address bar, `cross-site` or `same-site`
      // for a page at any other address (Chromium of Playwright 1.66.1, 2027-01-01). Without this an <img> in any page had the
      // helper ask GitHub, and with ?refresh=1 again each time. curl sends no such header.
      const site = req.headers.get("sec-fetch-site");
      if (site !== null && site !== "none") {
        return Response.json(
          { error: "Forbidden origin" },
          { status: 403, headers: { "Cache-Control": "no-store" } },
        );
      }

      const url = new URL(req.url);
      if (req.method === "GET" && url.pathname === "/health") {
        return Response.json(
          { ok: true, service: "ancplua-task-engine-helper" },
          { headers: { "Cache-Control": "no-store" } },
        );
      }
      if (req.method === "GET" && url.pathname === "/suggestions") {
        const refresh = url.searchParams.get("refresh") === "1";
        const body = await getSuggestions(refresh);
        const status = body.status === "ok" ? 200 : 503;
        return Response.json(body, {
          status,
          headers: { "Cache-Control": "no-store" },
        });
      }
      return Response.json({ error: "Not found" }, { status: 404 });
    },
  });

  const boundPort = server.port ?? port;
  return {
    port: boundPort,
    url: `http://${hostname}:${boundPort}`,
    stop() {
      server.stop(true);
    },
  };
}

if (import.meta.main) {
  const running = startHelperServer();
  console.log(`ancplua-task-engine helper listening on ${running.url}`);
  const shutdown = (): void => {
    running.stop();
    process.exit(0);
  };
  process.on("SIGINT", shutdown);
  process.on("SIGTERM", shutdown);
}
