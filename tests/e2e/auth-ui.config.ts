import { defineConfig } from "@playwright/test";
import { isolatedAuthOrigin } from "./fixtures/isolated-auth-config";

export default defineConfig({
  testDir: ".",
  testMatch: process.env.IMS_E2E_DEMO_IDENTITY === "true" ? ["demo-credentials.spec.ts"] : ["account-writes.spec.ts", "audit.spec.ts", "auth-ui.spec.ts", "catalogue.spec.ts", "inventory.spec.ts", "jobs.spec.ts", "issue-return-closure.spec.ts", "reconciliation.spec.ts", "stock-controls.spec.ts", "reporting.spec.ts"],
  forbidOnly: Boolean(process.env.CI),
  reporter: "list",
  timeout: 60_000,
  workers: 1,
  use: { baseURL: isolatedAuthOrigin(), browserName: "chromium", trace: "off", reducedMotion: "reduce" },
});
