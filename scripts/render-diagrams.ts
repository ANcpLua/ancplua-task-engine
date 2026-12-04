/**
 * Generates docs/assets/*.svg and docs/diagrams/*.mmd from the definitions below, in the visual
 * language of the 2026-11-29 design bundle (dark slate, lime eyebrow, cyan and lime accents). Edit a
 * diagram here and run `bun run diagrams`; never edit the generated files. The output is
 * deterministic, so an unchanged definition gives unchanged files.
 */
import { mkdirSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const C = { bg: "#111318", card: "#1B2028", line: "#39424E", text: "#F1F4F8", muted: "#A7B1C0", lime: "#A3E635", cyan: "#76D9EE" };
const FONT = "DejaVu Sans, Helvetica, Arial, sans-serif";

interface Node {
  readonly id: string;
  readonly title: string;
  readonly sub?: string;
  readonly x: number;
  readonly y: number;
  readonly w: number;
  readonly h?: number;
  readonly accent?: "lime" | "cyan";
  readonly muted?: boolean;
}

interface Edge {
  readonly from: string;
  readonly to: string;
  readonly label?: string;
  /** Explicit polyline, for loops and detours; otherwise routed from the boxes' positions. */
  readonly via?: readonly (readonly [number, number])[];
  readonly dashed?: boolean;
}

interface Diagram {
  readonly file: string;
  readonly number: string;
  readonly tag: string;
  readonly title: string;
  readonly subtitle: string;
  readonly height: number;
  readonly footer: string;
  readonly nodes: readonly Node[];
  readonly edges: readonly Edge[];
}

const H = 78;
const esc = (text: string): string => text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

function text(x: number, y: number, value: string, size: number, color: string, weight = 400, anchor = "middle", spacing = 0): string {
  return `<text x="${x}" y="${y}" fill="${color}" font-size="${size}" font-weight="${weight}" font-family="${FONT}" text-anchor="${anchor}" letter-spacing="${spacing}">${esc(value)}</text>`;
}

function box(n: Node): string {
  const h = n.h ?? H;
  const cx = n.x + n.w / 2;
  const parts = [
    `<rect x="${n.x}" y="${n.y}" width="${n.w}" height="${h}" rx="13" fill="${n.muted ? C.bg : C.card}" stroke="${C.line}" stroke-width="1.4"${n.muted ? ' stroke-dasharray="6 5"' : ""}/>`,
  ];
  if (n.accent) parts.push(`<rect x="${n.x + 18}" y="${n.y + 18}" width="4" height="${h - 36}" rx="2" fill="${C[n.accent]}"/>`);
  const titleY = n.sub ? n.y + h / 2 - 3 : n.y + h / 2 + 6;
  parts.push(text(cx, titleY, n.title, 18, n.muted ? C.muted : C.text, 700));
  if (n.sub) parts.push(text(cx, n.y + h / 2 + 21, n.sub, 13, C.muted));
  return parts.join("");
}

function route(a: Node, b: Node): [number, number][] {
  const ah = a.h ?? H;
  const bh = b.h ?? H;
  const acx = a.x + a.w / 2;
  const bcx = b.x + b.w / 2;
  if (b.y >= a.y + ah) {
    const midY = a.y + ah + (b.y - (a.y + ah)) / 2;
    return acx === bcx ? [[acx, a.y + ah], [bcx, b.y]] : [[acx, a.y + ah], [acx, midY], [bcx, midY], [bcx, b.y]];
  }
  if (b.y + bh <= a.y) {
    const midY = b.y + bh + (a.y - (b.y + bh)) / 2;
    return acx === bcx ? [[acx, a.y], [bcx, b.y + bh]] : [[acx, a.y], [acx, midY], [bcx, midY], [bcx, b.y + bh]];
  }
  const acy = a.y + ah / 2;
  const bcy = b.y + bh / 2;
  return b.x >= a.x + a.w ? [[a.x + a.w, acy], [b.x, bcy]] : [[a.x, acy], [b.x + b.w, bcy]];
}

function edge(e: Edge, nodes: ReadonlyMap<string, Node>): string {
  const a = nodes.get(e.from);
  const b = nodes.get(e.to);
  if (!a || !b) throw new Error(`Edge ${e.from} -> ${e.to} names an unknown node.`);
  const points = e.via ? [...e.via] : route(a, b);
  const d = points.map(([x, y], i) => `${i === 0 ? "M" : "L"}${x} ${y}`).join(" ");
  const parts = [`<path d="${d}" stroke="${C.muted}" stroke-width="1.6" fill="none" marker-end="url(#arrow)"${e.dashed ? ' stroke-dasharray="5 4"' : ""}/>`];
  if (e.label) {
    // The label sits on the longest segment, on a background so it never collides with the line.
    let best = 0;
    for (let i = 1; i < points.length; i++) {
      const [x0, y0] = points[i - 1]!;
      const [x1, y1] = points[i]!;
      const [bx0, by0] = points[best]!;
      const [bx1, by1] = points[best + 1] ?? points[best]!;
      if (Math.hypot(x1 - x0, y1 - y0) > Math.hypot(bx1 - bx0, by1 - by0)) best = i - 1;
    }
    const [x0, y0] = points[best]!;
    const [x1, y1] = points[best + 1]!;
    const mx = (x0 + x1) / 2;
    const my = (y0 + y1) / 2;
    const width = e.label.length * 6.6 + 14;
    parts.push(`<rect x="${(mx - width / 2).toFixed(1)}" y="${my - 11}" width="${width.toFixed(1)}" height="20" rx="6" fill="${C.bg}"/>`);
    parts.push(text(mx, my + 4, e.label, 12, C.cyan));
  }
  return parts.join("");
}

function svg(d: Diagram): string {
  const nodes = new Map(d.nodes.map(n => [n.id, n]));
  const footerY = d.height - 24;
  return [
    `<svg xmlns="http://www.w3.org/2000/svg" width="1000" height="${d.height}" viewBox="0 0 1000 ${d.height}" role="img">`,
    `<title>${esc(d.title)}</title><desc>${esc(d.subtitle)}</desc>`,
    `<defs><marker id="arrow" markerWidth="8" markerHeight="8" refX="6" refY="4" orient="auto"><path d="M0 0L8 4L0 8Z" fill="${C.muted}"/></marker></defs>`,
    `<rect x="0" y="0" width="1000" height="${d.height}" fill="${C.bg}"/>`,
    text(36, 38, "ANCPLUA  /  TASK ENGINE", 12, C.lime, 700, "start", 2),
    text(964, 38, `${d.number} / ${d.tag}`, 12, C.muted, 600, "end", 1),
    text(36, 84, d.title, 31, C.text, 700, "start"),
    text(36, 112, d.subtitle, 15, C.muted, 400, "start"),
    ...d.edges.map(e => edge(e, nodes)),
    ...d.nodes.map(box),
    `<path d="M36 ${footerY - 22} L964 ${footerY - 22}" stroke="${C.line}" stroke-width="1"/>`,
    text(36, footerY, d.footer, 12, C.muted, 400, "start"),
    text(964, footerY, "DESIGN / v0.2", 12, C.muted, 700, "end", 1),
    "</svg>",
    "",
  ].join("\n");
}

function mermaid(d: Diagram): string {
  const label = (n: Node): string => `${n.id}["${(n.sub ? `${n.title}: ${n.sub}` : n.title).replace(/"/g, "'")}"]`;
  return [
    "flowchart TD",
    ...d.nodes.map(n => `  ${label(n)}`),
    ...d.edges.map(e => `  ${e.from} ${e.dashed ? "-.->" : "-->"}${e.label ? `|${e.label.replace(/\|/g, "/")}|` : ""} ${e.to}`),
    "",
  ].join("\n");
}

const FOOT = "Claude only. No private endpoints. Nothing is submitted for you.";

const diagrams: Diagram[] = [
  {
    file: "01-system-architecture", number: "01", tag: "SYSTEM", height: 1120, footer: FOOT,
    title: "Local-first task discovery",
    subtitle: "Stable inputs, deterministic reconciliation, one full task document for Claude.",
    nodes: [
      { id: "git", title: "Local Git", sub: "Commits · worktrees", x: 36, y: 145, w: 300 },
      { id: "gh", title: "GitHub API / gh", sub: "Issues · releases", x: 350, y: 145, w: 300 },
      { id: "scan", title: "Analyzers & tests", sub: "SARIF · scan reports", x: 664, y: 145, w: 300 },
      { id: "collect", title: "Context Collector", sub: "Pinned commit · input hashes · complete flag", x: 200, y: 290, w: 600 },
      { id: "discover", title: "Task Discovery", sub: "Grouping by rule · stable ids · untrusted text quoted", x: 200, y: 420, w: 600, accent: "cyan" },
      { id: "reconcile", title: "Reconciliation Engine", sub: "Pure plan · single writer · journal first", x: 200, y: 550, w: 600, accent: "lime" },
      { id: "state", title: "Local state", sub: "Scans · journal · writer lock", x: 100, y: 690, w: 360, accent: "cyan" },
      { id: "issues", title: "GitHub Issues", sub: "Task records · people's decisions", x: 540, y: 690, w: 360, accent: "lime" },
      { id: "render", title: "TaskEnvelope + prompt", sub: "Full document · JSON export · deterministic bytes", x: 200, y: 830, w: 600 },
      { id: "claude", title: "Claude Code", sub: "Worktree at the commit · run --launch", x: 100, y: 970, w: 360 },
      { id: "panel", title: "Chrome side panel", sub: "claude.ai · copy · open · insert", x: 540, y: 970, w: 360 },
    ],
    edges: [
      { from: "git", to: "collect" }, { from: "gh", to: "collect" }, { from: "scan", to: "collect" },
      { from: "collect", to: "discover" }, { from: "discover", to: "reconcile" },
      { from: "reconcile", to: "state" }, { from: "reconcile", to: "issues", label: "sync --apply" },
      { from: "state", to: "render" }, { from: "issues", to: "render" },
      { from: "render", to: "claude" }, { from: "render", to: "panel", label: "export" },
    ],
  },
  {
    file: "02-idempotent-reconciliation", number: "02", tag: "LIFECYCLE", height: 660, footer: "Every write is journaled before it is sent. An ambiguous create is reconciled, never repeated.",
    title: "Idempotent reconciliation",
    subtitle: "One issue per task, found by its marker. Closing needs a complete scan and --resolve.",
    nodes: [
      { id: "absent", title: "No issue", sub: "No marker found", x: 36, y: 150, w: 240 },
      { id: "pending", title: "Pending create", sub: "Outcome unknown", x: 36, y: 300, w: 240, accent: "cyan" },
      { id: "open", title: "Open", sub: "Managed section current", x: 390, y: 300, w: 220, accent: "lime" },
      { id: "resolved", title: "Resolved", sub: "Closed as completed", x: 724, y: 300, w: 240 },
      { id: "person", title: "A person decides", sub: "journal resolve · edit · close", x: 36, y: 480, w: 240 },
      { id: "conflict", title: "Conflict", sub: "Duplicates · edited section", x: 390, y: 480, w: 220, muted: true },
      { id: "dismissed", title: "Dismissed", sub: "Not planned · label", x: 724, y: 480, w: 240, muted: true },
    ],
    edges: [
      { from: "absent", to: "open", label: "create once", via: [[276, 189], [440, 189], [440, 300]] },
      { from: "absent", to: "pending", label: "timeout" },
      { from: "pending", to: "open", label: "adopt" },
      { from: "pending", to: "person", label: "not found: blocked" },
      { from: "open", to: "open", label: "evidence changed: update", via: [[530, 300], [530, 262], [590, 262], [590, 300]] },
      { from: "open", to: "resolved", label: "--resolve" },
      { from: "resolved", to: "open", label: "finding back: reopen", via: [[844, 378], [844, 420], [560, 420], [560, 378]], dashed: true },
      { from: "open", to: "dismissed", label: "not planned", via: [[610, 360], [667, 360], [667, 519], [724, 519]] },
      { from: "open", to: "conflict", via: [[460, 378], [460, 480]] },
      { from: "conflict", to: "person" },
    ],
  },
  {
    file: "03-cli-preview", number: "03", tag: "CLI", height: 700, footer: "sync without --apply only prints the plan. A selector that matches two tasks fails.",
    title: "One CLI, read first",
    subtitle: "task-engine: every command but sync --apply and run is read-only.",
    nodes: [
      { id: "init", title: "init", sub: "Config with the repository id", x: 36, y: 150, w: 280 },
      { id: "scan", title: "scan", sub: "--input or --sarif", x: 360, y: 150, w: 280, accent: "cyan" },
      { id: "suggest", title: "suggest · show", sub: "Read-only view", x: 684, y: 150, w: 280 },
      { id: "prompt", title: "prompt · export", sub: "Markdown · TaskExport JSON", x: 36, y: 330, w: 280 },
      { id: "plan", title: "sync", sub: "Plan against Issues, dry run", x: 360, y: 330, w: 280, accent: "lime" },
      { id: "run", title: "run", sub: "Worktree job for Claude Code", x: 684, y: 330, w: 280 },
      { id: "apply", title: "sync --apply", sub: "Lock · journal · re-read", x: 360, y: 490, w: 280, accent: "lime" },
      { id: "journal", title: "journal", sub: "Resolve an ambiguous create", x: 684, y: 490, w: 280 },
    ],
    edges: [
      { from: "init", to: "scan" }, { from: "scan", to: "suggest" },
      { from: "scan", to: "prompt" }, { from: "scan", to: "plan" }, { from: "scan", to: "run" },
      { from: "plan", to: "apply", label: "review, then apply" }, { from: "apply", to: "journal" },
    ],
  },
  {
    file: "04-delivery-roadmap", number: "04", tag: "ROADMAP", height: 700, footer: "Engine before extension: the extension is tested against the engine's real export.",
    title: "Delivery order",
    subtitle: "Each phase ends with its gate and a dated entry in docs/implementation-status.md.",
    nodes: [
      { id: "p1", title: "1. Engine and reconciliation", sub: "Identity · plan · journal · export · Gate A", x: 200, y: 150, w: 600, accent: "lime" },
      { id: "p2", title: "2. Discovery sources", sub: "SARIF from Alexander's analyzers and test runs", x: 200, y: 280, w: 600, accent: "cyan" },
      { id: "p3", title: "3. Claude Code execution", sub: "Worktree at the commit · job identity · review", x: 200, y: 410, w: 600, accent: "cyan" },
      { id: "p4", title: "4. Chrome side panel for claude.ai", sub: "Released to the Chrome Web Store from a GitHub release", x: 200, y: 540, w: 600, accent: "lime" },
    ],
    edges: [{ from: "p1", to: "p2" }, { from: "p2", to: "p3" }, { from: "p3", to: "p4" }],
  },
  {
    file: "05-context-contract", number: "05", tag: "CONTRACT", height: 820, footer: "The agent receives exactly the document a person can read. Nothing is hidden behind a preview.",
    title: "The full task, not a preview",
    subtitle: "A short title with a hover preview hides the real input. This contract shows all of it.",
    nodes: [
      { id: "preview", title: "Title + hover preview", sub: "Input unknown, not reproducible", x: 36, y: 150, w: 360, muted: true },
      { id: "pinned", title: "Pinned commit + findings", sub: "Versioned inputs with hashes", x: 604, y: 150, w: 360 },
      { id: "envelope", title: "TaskEnvelope v1", sub: "schemas/task-envelope.schema.json", x: 300, y: 300, w: 400, accent: "lime" },
      { id: "markdown", title: "promptMarkdown", sub: "Evidence quoted as data · criteria · rules", x: 36, y: 450, w: 440, accent: "cyan" },
      { id: "json", title: "TaskExport JSON", sub: "Identities · evidence hash · findings", x: 524, y: 450, w: 440, accent: "cyan" },
      { id: "code", title: "Claude Code", sub: "Same prompt in a worktree", x: 36, y: 620, w: 440 },
      { id: "web", title: "Claude on claude.ai", sub: "Copy · insert with readback · never sent", x: 524, y: 620, w: 440 },
    ],
    edges: [
      { from: "preview", to: "envelope", label: "replaced by", dashed: true },
      { from: "pinned", to: "envelope" },
      { from: "envelope", to: "markdown" }, { from: "envelope", to: "json" },
      { from: "markdown", to: "code" }, { from: "json", to: "web", label: "side panel" },
    ],
  },
  {
    file: "06-github-adapters", number: "06", tag: "GITHUB", height: 760, footer: "Reads need read access. Writes need --apply, the configured writer and the lock.",
    title: "GitHub boundaries",
    subtitle: "Stable, documented interfaces only: gh api, git worktree, GitHub releases.",
    nodes: [
      { id: "core", title: "Task Engine core", sub: "Pure plan from a snapshot", x: 300, y: 150, w: 400, accent: "lime" },
      { id: "read", title: "gh api, read", sub: "All pages · open and closed · PRs dropped", x: 60, y: 300, w: 410 },
      { id: "write", title: "gh api, write", sub: "Create · update · reopen · resolve", x: 530, y: 300, w: 410, accent: "cyan" },
      { id: "issues", title: "GitHub Issues", sub: "Marker + managed section", x: 300, y: 450, w: 400 },
      { id: "worktree", title: "git worktree", sub: "Claude Code at the pinned commit", x: 60, y: 600, w: 410 },
      { id: "release", title: "GitHub release", sub: "Alexander's approval · CI to the store", x: 530, y: 600, w: 410 },
    ],
    edges: [
      { from: "core", to: "read" }, { from: "core", to: "write", label: "--apply" },
      { from: "read", to: "issues" }, { from: "write", to: "issues" },
      { from: "core", to: "worktree", label: "run", via: [[300, 189], [36, 189], [36, 639], [60, 639]] },
      { from: "core", to: "release", via: [[700, 189], [964, 189], [964, 639], [940, 639]], dashed: true },
    ],
  },
  {
    file: "07-extension-architecture", number: "07", tag: "EXTENSION", height: 900, footer: "Permissions: sidePanel, storage, scripting, https://claude.ai/* only.",
    title: "The side panel",
    subtitle: "Imports our own export, keeps it in the browser, hands the full prompt to Claude.",
    nodes: [
      { id: "file", title: "task-engine export", sub: "TaskExport JSON file", x: 300, y: 150, w: 400 },
      { id: "validate", title: "Import and validate", sub: "Schema v1 · unknown versions refused", x: 300, y: 280, w: 400, accent: "lime" },
      { id: "storage", title: "chrome.storage.local", sub: "Envelopes · drafts · pending updates", x: 300, y: 410, w: 400, accent: "cyan" },
      { id: "panel", title: "Side panel", sub: "Text set as text, never as HTML", x: 300, y: 540, w: 400 },
      { id: "copy", title: "Copy prompt", sub: "Clipboard", x: 36, y: 690, w: 280 },
      { id: "open", title: "Open Claude", sub: "New chat tab", x: 360, y: 690, w: 280 },
      { id: "insert", title: "Insert into Claude", sub: "Readback · consent · no send", x: 684, y: 690, w: 280, accent: "lime" },
    ],
    edges: [
      { from: "file", to: "validate" }, { from: "validate", to: "storage", label: "same evidence: no-op" },
      { from: "storage", to: "panel" },
      { from: "panel", to: "copy" }, { from: "panel", to: "open" }, { from: "panel", to: "insert" },
      { from: "insert", to: "copy", label: "fails toward copy", via: [[824, 768], [824, 800], [176, 800], [176, 768]], dashed: true },
    ],
  },
  {
    file: "08-release-pipeline", number: "08", tag: "RELEASE", height: 860, footer: "The release is the only manual step. The first store item is created once in the dashboard.",
    title: "From release to store",
    subtitle: "Publishing a GitHub release is the approval; CI does the rest on that exact tag.",
    nodes: [
      { id: "owner", title: "Alexander publishes a release", sub: "Tag v<version>", x: 300, y: 150, w: 400, accent: "lime" },
      { id: "version", title: "Version check", sub: "Tag = manifest = package.json", x: 300, y: 280, w: 400 },
      { id: "engine", title: "Engine gates", sub: "Build -warnaserror · tests · golden", x: 36, y: 410, w: 440 },
      { id: "ext", title: "Extension gates", sub: "Typecheck · unit · package · Chromium E2E", x: 524, y: 410, w: 440 },
      { id: "attach", title: "Attach zip + sha256", sub: "To the GitHub release", x: 300, y: 540, w: 400, accent: "cyan" },
      { id: "store", title: "Chrome Web Store", sub: "store-publish chrome release · review", x: 300, y: 690, w: 400, accent: "lime" },
    ],
    edges: [
      { from: "owner", to: "version" }, { from: "version", to: "engine" }, { from: "version", to: "ext" },
      { from: "engine", to: "attach" }, { from: "ext", to: "attach" },
      { from: "attach", to: "store", label: "pre-release: upload only" },
    ],
  },
];

mkdirSync(join(root, "docs/assets"), { recursive: true });
mkdirSync(join(root, "docs/diagrams"), { recursive: true });
for (const d of diagrams) {
  writeFileSync(join(root, "docs/assets", `${d.file}.svg`), svg(d));
  writeFileSync(join(root, "docs/diagrams", `${d.file}.mmd`), mermaid(d));
  console.log(`✓ ${d.file}`);
}
