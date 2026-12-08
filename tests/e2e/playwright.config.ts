import { fileURLToPath } from "node:url";
import { defineConfig } from "@playwright/test";

const repository = fileURLToPath(new URL("../../", import.meta.url));
const apiOrigin = "http://127.0.0.1:55080";
const viteOrigin = "http://127.0.0.1:55173";
const runningStack = process.env.IMS_E2E_BASE_URL;
const isolatedCredentials = {
  ConnectionStrings__InventoryRuntime: "",
  ConnectionStrings__InventoryMigrations: "",
  DATABASE_URL: "",
  DATABASE_MIGRATION_URL: "",
  PGPASSWORD: "",
  Identity__Bootstrap__Username: "",
  Identity__Bootstrap__DisplayName: "",
  Identity__Bootstrap__Password: "",
};

if (runningStack) {
  const url = new URL(runningStack);
  if (url.protocol !== "http:" || !["localhost", "127.0.0.1"].includes(url.hostname)
      || url.username || url.password || url.pathname !== "/" || url.search || url.hash) {
    throw new Error("IMS_E2E_BASE_URL must be a local HTTP origin for the synthetic stack.");
  }
}

export default defineConfig({
  testDir: ".",
  testMatch: "*.spec.ts",
  testIgnore: ["demo-credentials.spec.ts", "account-writes.spec.ts", "audit.spec.ts", "auth-contract.spec.ts", "auth-ui.spec.ts", "catalogue.spec.ts", "inventory.spec.ts", "jobs.spec.ts", "issue-return-closure.spec.ts", "reconciliation.spec.ts", "stock-controls.spec.ts", "reporting.spec.ts"],
  forbidOnly: Boolean(process.env.CI),
  reporter: "list",
  use: {
    baseURL: runningStack || viteOrigin,
    browserName: "chromium",
    trace: "retain-on-failure",
  },
  webServer: runningStack ? undefined : [
    {
      command: "dotnet run --project backend/src/Inventory.Api --no-launch-profile",
      cwd: repository,
      url: `${apiOrigin}/health/live`,
      env: {
        ...isolatedCredentials,
        ASPNETCORE_URLS: apiOrigin,
        ASPNETCORE_ENVIRONMENT: "Testing",
        DOTNET_ENVIRONMENT: "Testing",
      },
      reuseExistingServer: false,
      timeout: 120_000,
    },
    {
      command: "pnpm --dir frontend dev --host 127.0.0.1 --port 55173 --strictPort",
      cwd: repository,
      url: viteOrigin,
      env: { ...isolatedCredentials, VITE_API_PROXY_TARGET: apiOrigin },
      reuseExistingServer: false,
      timeout: 60_000,
    },
  ],
});
