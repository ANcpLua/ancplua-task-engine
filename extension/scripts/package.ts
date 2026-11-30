/**
 * Packs dist-chrome/ into ancplua-task-engine-chrome-<version>.zip with its .sha256 and checks the
 * result (docs/chrome-extension-spec.md, "Build and package"): manifest.json at the zip root, every
 * file the manifest names present, the versions of manifest.json and package.json equal, and nothing
 * in the zip that the build did not produce on purpose. Entries are sorted and dated 1980-01-01, so
 * the same build gives the same zip bytes.
 */
import { createHash } from "node:crypto";
import { readdirSync, readFileSync, statSync, writeFileSync } from "node:fs";
import { dirname, join, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { unzipSync, zipSync, type Zippable } from "fflate";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const dist = join(root, "dist-chrome");

const manifest = JSON.parse(readFileSync(join(root, "manifest.json"), "utf8")) as {
  version: string;
  background: { service_worker: string };
  side_panel: { default_path: string };
  icons: Record<string, string>;
};
const pkg = JSON.parse(readFileSync(join(root, "package.json"), "utf8")) as { version: string };
if (manifest.version !== pkg.version) {
  console.error(`✘ manifest.json has version ${manifest.version}, package.json ${pkg.version}; raise both together.`);
  process.exit(1);
}

function files(directory: string): string[] {
  return readdirSync(directory).flatMap(name => {
    const path = join(directory, name);
    return statSync(path).isDirectory() ? files(path) : [path];
  });
}

const allowed = /^(manifest\.json|background\.js|sidepanel\.(html|css|js)|icons\/icon-(16|32|48|128)\.png)$/;
const entries: Zippable = {};
// fflate writes a zip entry's DOS time from the Date's local fields, so a fixed UTC instant gave
// 01:00 in Vienna and 00:00 on CI, and the two zips differed (observed 2026-11-30, fflate 0.8.3).
// Local midnight is 1980-01-01 00:00 in every time zone.
const entryTime = new Date(1980, 0, 1);
const unexpected: string[] = [];
for (const path of files(dist).sort()) {
  const name = relative(dist, path).split(sep).join("/");
  if (!allowed.test(name)) unexpected.push(name);
  entries[name] = [readFileSync(path), { mtime: entryTime, level: 9 }];
}
if (unexpected.length > 0) {
  console.error(`✘ dist-chrome holds files the package must not ship: ${unexpected.join(", ")}`);
  process.exit(1);
}

const zip = zipSync(entries);
const zipName = `ancplua-task-engine-chrome-${manifest.version}.zip`;
const zipPath = join(root, zipName);
writeFileSync(zipPath, zip);

// Read the zip back: the manifest must be at its root and every file it names must be inside.
const unpacked = unzipSync(zip);
const names = new Set(Object.keys(unpacked));
const required = ["manifest.json", manifest.background.service_worker, manifest.side_panel.default_path, ...Object.values(manifest.icons)];
const absent = required.filter(name => !names.has(name));
if (absent.length > 0) {
  console.error(`✘ ${zipName} lacks ${absent.join(", ")}`);
  process.exit(1);
}

const digest = createHash("sha256").update(zip).digest("hex");
writeFileSync(`${zipPath}.sha256`, `${digest}  ${zipName}\n`);
console.log(`✓ ${zipName} (${(zip.length / 1024).toFixed(1)} KB, ${names.size} files) sha256 ${digest}`);
