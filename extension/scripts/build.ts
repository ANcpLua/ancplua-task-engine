/**
 * Builds the unpacked extension into dist-chrome/: Bun bundles the MV3 service worker and side panel
 * as ESM, and the claude.ai content script as a self-contained IIFE. Static files are copied as-is.
 */
import { cpSync, existsSync, mkdirSync, readFileSync, rmSync } from "node:fs";
import { basename, dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const dist = join(root, "dist-chrome");

rmSync(dist, { recursive: true, force: true });
mkdirSync(dist, { recursive: true });

const esmResult = await Bun.build({
  entrypoints: [join(root, "src/background.ts"), join(root, "src/sidepanel.ts")],
  outdir: dist,
  target: "browser",
  format: "esm",
  minify: false,
  sourcemap: "none",
  naming: "[name].js",
});
if (!esmResult.success) {
  for (const log of esmResult.logs) console.error(log);
  process.exit(1);
}

const contentResult = await Bun.build({
  entrypoints: [join(root, "src/content.ts")],
  outdir: dist,
  target: "browser",
  format: "iife",
  minify: false,
  sourcemap: "none",
  naming: "[name].js",
});
if (!contentResult.success) {
  for (const log of contentResult.logs) console.error(log);
  process.exit(1);
}

cpSync(join(root, "manifest.json"), join(dist, "manifest.json"));
cpSync(join(root, "../LICENSE"), join(dist, "LICENSE"));
cpSync(join(root, "src/sidepanel.html"), join(dist, "sidepanel.html"));
cpSync(join(root, "src/sidepanel.css"), join(dist, "sidepanel.css"));
// Hidden files (.DS_Store from Finder) never belong in the package.
cpSync(join(root, "public"), dist, { recursive: true, filter: source => !basename(source).startsWith(".") });

const manifest = JSON.parse(readFileSync(join(dist, "manifest.json"), "utf8")) as {
  background: { service_worker: string };
  content_scripts: { js: string[] }[];
  side_panel: { default_path: string };
  icons: Record<string, string>;
  action: { default_icon: Record<string, string> };
};
const referenced = [
  manifest.background.service_worker,
  ...manifest.content_scripts.flatMap(cs => cs.js),
  manifest.side_panel.default_path,
  ...Object.values(manifest.icons),
  ...Object.values(manifest.action.default_icon),
];
const missing = referenced.filter(file => !existsSync(join(dist, file)));
if (missing.length > 0) {
  console.error(`✘ The manifest names files the build lacks: ${missing.join(", ")}`);
  process.exit(1);
}
console.log(`✓ built ${dist}`);
