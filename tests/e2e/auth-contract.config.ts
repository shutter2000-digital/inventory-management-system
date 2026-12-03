import { defineConfig } from "@playwright/test";

const origin = process.env.IMS_E2E_BASE_URL;
if (!origin) throw new Error("Set IMS_E2E_BASE_URL to the migrated disposable same-origin stack.");
const parsed = new URL(origin);
if (parsed.protocol !== "http:" || !["127.0.0.1", "localhost"].includes(parsed.hostname)
    || parsed.username || parsed.password || parsed.pathname !== "/" || parsed.search || parsed.hash) {
  throw new Error("The auth contract test requires a synthetic loopback HTTP origin.");
}
if (!process.env.IMS_E2E_AUTH_USERNAME || !process.env.IMS_E2E_AUTH_PASSWORD) {
  throw new Error("Provision the disposable administrator and supply the synthetic test credentials.");
}

export default defineConfig({
  testDir: ".",
  testMatch: "auth-contract.spec.ts",
  forbidOnly: Boolean(process.env.CI),
  reporter: "list",
  timeout: 45_000,
  use: { baseURL: parsed.origin, browserName: "chromium", trace: "off" },
});
