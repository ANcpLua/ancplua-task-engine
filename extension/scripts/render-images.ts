/**
 * Renders the toolbar icons and the store tile from the SVG sources in store/art with Playwright's
 * Chromium, so every PNG has one editable source. Run after changing an SVG: `bun scripts/render-images.ts`.
 */
import { mkdirSync, readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { chromium } from "@playwright/test";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const { name: extensionName } = JSON.parse(readFileSync(join(root, "manifest.json"), "utf8")) as { name: string };
// The tile shows the name from the manifest, so renaming the extension does not need a new drawing.
const art = (name: string): string =>
  readFileSync(join(root, "store/art", name), "utf8").replaceAll("{{NAME}}", extensionName.toUpperCase());

const renders: { svg: string; out: string; width: number; height: number }[] = [
  // 16 pixels has its own drawing on whole pixels, the big one would blur.
  { svg: art("icon-16.svg"), out: "public/icons/icon-16.png", width: 16, height: 16 },
  ...[32, 48, 128].map(size => ({ svg: art("icon.svg"), out: `public/icons/icon-${size}.png`, width: size, height: size })),
  { svg: art("icon.svg"), out: "store/images/icon-128.png", width: 128, height: 128 },
  { svg: art("promo-440x280.svg"), out: "store/images/promo-440x280.png", width: 440, height: 280 },
];

const browser = await chromium.launch({ channel: "chromium" });
try {
  for (const r of renders) {
    const page = await browser.newPage({ viewport: { width: r.width, height: r.height }, deviceScaleFactor: 1 });
    const svg = r.svg.replace(/<svg([^>]*)\swidth="\d+"\sheight="\d+"/, `<svg$1 width="${r.width}" height="${r.height}"`);
    await page.setContent(`<!doctype html><html><body style="margin:0;background:transparent">${svg}</body></html>`);
    mkdirSync(dirname(join(root, r.out)), { recursive: true });
    await page.screenshot({ path: join(root, r.out), omitBackground: true, clip: { x: 0, y: 0, width: r.width, height: r.height } });
    await page.close();
    console.log(`✓ ${r.out}`);
  }
} finally {
  await browser.close();
}
