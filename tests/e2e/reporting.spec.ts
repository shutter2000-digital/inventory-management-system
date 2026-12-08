import { expect, test, type Page } from "@playwright/test";

async function signIn(page: Page, username: string) {
  await page.goto("/login");
  await page.getByLabel("Username").fill(username);
  await page.getByLabel("Password", { exact: true }).fill(process.env.IMS_E2E_AUTH_PASSWORD!);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL(/\/app$/);
}

test("manager reads reports on mobile and Staff Viewer cannot open reporting URLs", async ({ page, browser, baseURL }) => {
  await signIn(page, "ims-e2e-manager");
  await page.getByRole("navigation", { name: "Primary navigation" }).getByRole("link", { name: "Dashboard" }).click();
  await expect(page.getByRole("heading", { name: "Active materials" })).toBeVisible();
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole("link", { name: "View movement report" }).focus();
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { name: "Inventory reports" })).toBeVisible();
  await expect(page.getByText(/does not show a historical stock balance/)).toBeVisible();
  await page.getByLabel("From date (Colombo)").fill("2026-01-01");
  await expect(page).toHaveURL(/from=2026-01-01/);
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await page.getByRole("navigation", { name: "Report views" }).getByRole("link", { name: "Current stock" }).click();
  await expect(page.getByText(/Colombo\)\. Pending opening/)).toBeVisible();

  const context = await browser.newContext({ baseURL });
  try {
    const viewer = await context.newPage();
    await signIn(viewer, "ims-e2e-viewer");
    await expect(viewer.getByRole("navigation", { name: "Primary navigation" })
      .getByRole("link", { name: /^(Dashboard|Reports)$/ })).toHaveCount(0);
    const reportingRequests: string[] = [];
    viewer.on("request", (request) => {
      const path = new URL(request.url()).pathname;
      if (path === "/api/v1/dashboard" || path.startsWith("/api/v1/reports/")) reportingRequests.push(path);
    });
    await viewer.goto("/app/reports");
    await expect(viewer.getByRole("heading", { name: "Access denied" })).toBeVisible();
    await viewer.goto("/app/dashboard");
    await expect(viewer.getByRole("heading", { name: "Access denied" })).toBeVisible();
    expect(reportingRequests).toEqual([]);
  } finally {
    await context.close();
  }
});
