import { defineConfig } from "@playwright/test";

// Every test launches its own Chromium with the built extension (tests/e2e/extension.ts); the
// extension is global to that browser, so tests run one at a time.
export default defineConfig({
  testDir: "./tests/e2e",
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  outputDir: "test-results",
  reporter: [["list"], ["html", { outputFolder: "playwright-report", open: "never" }]],
  use: { trace: "retain-on-failure", screenshot: "only-on-failure" },
});
