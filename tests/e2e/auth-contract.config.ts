import { defineConfig } from "@playwright/test";
import { isolatedAuthOrigin } from "./fixtures/isolated-auth-config";

export default defineConfig({
  testDir: ".",
  testMatch: "auth-contract.spec.ts",
  forbidOnly: Boolean(process.env.CI),
  reporter: "list",
  timeout: 45_000,
  use: { baseURL: isolatedAuthOrigin(), browserName: "chromium", trace: "off" },
});
