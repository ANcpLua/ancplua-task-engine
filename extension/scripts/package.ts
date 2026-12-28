/**
 * Packs dist-chrome/ into ancplua-task-engine-chrome-<version>.zip with its .sha256 and checks the
 * result: manifest.json at the zip root, every file the manifest names present, manifest.json and
 * package.json versions equal, and nothing unexpected inside. Entries are sorted and dated 1980-01-01
 * so identical builds produce byte-identical zips.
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
  content_scripts: { js: string[] }[];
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

const allowed = /^(LICENSE|manifest\.json|background\.js|content\.js|sidepanel\.(html|css|js)|icons\/icon-(16|32|48|128)\.png)$/;
const entries: Zippable = {};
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

const unpacked = unzipSync(zip);
const names = new Set(Object.keys(unpacked));
const required = [
  "LICENSE",
  "manifest.json",
  manifest.background.service_worker,
  ...manifest.content_scripts.flatMap(cs => cs.js),
  manifest.side_panel.default_path,
  ...Object.values(manifest.icons),
];
const absent = required.filter(name => !names.has(name));
if (absent.length > 0) {
  console.error(`✘ ${zipName} lacks ${absent.join(", ")}`);
  process.exit(1);
}

const digest = createHash("sha256").update(zip).digest("hex");
writeFileSync(`${zipPath}.sha256`, `${digest}  ${zipName}\n`);
console.log(`✓ ${zipName} (${(zip.length / 1024).toFixed(1)} KB, ${names.size} files) sha256 ${digest}`);
