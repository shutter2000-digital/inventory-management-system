import { defineConfig } from "@playwright/test";
import { isolatedAuthOrigin } from "./fixtures/isolated-auth-config";

export default defineConfig({
  testDir: ".",
  testMatch: process.env.IMS_E2E_DEMO_IDENTITY === "true" ? ["demo-credentials.spec.ts"] : ["account-writes.spec.ts", "audit.spec.ts", "auth-ui.spec.ts", "catalogue.spec.ts", "inventory.spec.ts", "jobs.spec.ts", "issue-return-closure.spec.ts", "reconciliation.spec.ts", "stock-controls.spec.ts", "reporting.spec.ts", "keyboard.spec.ts"],
  forbidOnly: Boolean(process.env.CI),
  reporter: "list",
  timeout: 60_000,
  workers: 1,
  // IMS_E2E_CHANNEL=msedge or chrome runs the same suite in an installed branded browser (IMS-041 Chrome/Edge evidence).
  use: { baseURL: isolatedAuthOrigin(), browserName: "chromium", channel: process.env.IMS_E2E_CHANNEL || undefined, trace: "off", reducedMotion: "reduce" },
});
