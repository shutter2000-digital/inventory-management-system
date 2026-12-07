import { randomBytes } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";

const password = process.env.IMS_E2E_AUTH_PASSWORD!;
const manager = "ims-e2e-manager";
const approver = "ims-e2e-reviewer";
const administrator = "ims-e2e-inventory-admin";

function mainLinks(page: Page) {
  return page.getByRole("navigation", { name: "Primary navigation" });
}

async function signIn(page: Page, user: string) {
  await page.goto("/login");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL(/\/app(?:\/|$)/);
}

async function signOut(page: Page) {
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(page.getByRole("heading", { name: "Staff sign in" })).toBeVisible();
}

async function capture(page: Page, name: string, width: number, height: number) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  const folder = join(test.info().config.rootDir, "test-results", "ims-037-visual");
  await mkdir(folder, { recursive: true });
  await page.screenshot({ path: join(folder, name + ".png"), fullPage: true, animations: "disabled" });
}

test("business and security audit stay separately authorized, filtered and read-only", async ({ page }) => {
  test.setTimeout(120_000);
  const tag = randomBytes(3).toString("hex");
  const auditResponses: string[] = [];
  page.on("response", (response) => {
    if (new URL(response.url()).pathname.startsWith("/api/v1/audit/")) auditResponses.push(response.headers()["cache-control"] ?? "");
  });
  await page.setViewportSize({ width: 1440, height: 900 });

  // A Factory Manager commits one synthetic business change and has no audit access under the interim policy.
  await signIn(page, manager);
  await expect(mainLinks(page).getByRole("link", { name: /audit/i })).toHaveCount(0);
  await page.goto("/app/catalogue/categories/new");
  await page.getByRole("textbox", { name: "Category code" }).fill(`AUD-${tag}`);
  await page.getByRole("textbox", { name: "Category name" }).fill(`Synthetic audit category ${tag}`);
  await page.getByRole("button", { name: "Create category" }).click();
  await expect(page).toHaveURL(/\/app\/catalogue\/categories\/[0-9a-f-]{36}$/);
  const categoryId = new URL(page.url()).pathname.split("/").at(-1)!;
  await page.goto("/app/audit/business");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await signOut(page);

  // The System Administrator sees security audit only; business history is not granted by default.
  await signIn(page, administrator);
  const adminLinks = mainLinks(page);
  await expect(adminLinks.getByRole("link", { name: "Business audit" })).toHaveCount(0);
  await page.goto("/app/audit/business");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await adminLinks.getByRole("link", { name: "Security audit" }).click();
  await expect(page.getByRole("heading", { name: "Security audit", level: 1 })).toBeVisible();
  const securityTable = page.getByRole("table", { name: "Security audit events" });
  await expect(securityTable).toBeVisible();
  await page.getByRole("textbox", { name: "Action" }).fill("auth.signIn.succeeded");
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(page).toHaveURL(/action=auth\.signIn\.succeeded/);
  // Sign-in events show the account username to the security reviewer.
  await expect(securityTable.getByRole("row", { name: /ims-e2e-manager/ }).first()).toContainText("auth.signIn.succeeded");
  await securityTable.getByRole("button", { name: "View auth.signIn.succeeded event details" }).first().click();
  const securityDetail = page.getByRole("dialog", { name: "auth.signIn.succeeded" });
  await expect(securityDetail.getByText("Read-only audit record. History cannot be changed here.")).toBeVisible();
  await expect(securityDetail.getByRole("button", { name: /edit|delete|export/i })).toHaveCount(0);
  await page.keyboard.press("Escape");
  await capture(page, "01-security-audit-1440", 1440, 900);
  await signOut(page);

  // The Management Approver reads business history only, filtered to the synthetic category.
  await page.setViewportSize({ width: 1440, height: 900 });
  await signIn(page, approver);
  await expect(mainLinks(page).getByRole("link", { name: "Security audit" })).toHaveCount(0);
  await page.goto("/app/audit/security");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await mainLinks(page).getByRole("link", { name: "Business audit" }).click();
  const businessTable = page.getByRole("table", { name: "Business audit events" });
  await expect(businessTable).toBeVisible();
  await page.getByRole("textbox", { name: "Target ID" }).fill(categoryId);
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(page).toHaveURL(new RegExp(`targetId=${categoryId}`));
  const row = businessTable.getByRole("row", { name: new RegExp(categoryId) });
  await expect(row).toHaveCount(1);
  await expect(row).toContainText("Synthetic Factory Manager");
  await row.getByRole("button", { name: /View .* event details/ }).click();
  const detail = page.getByRole("dialog");
  await expect(detail.getByText(`AUD-${tag}`)).toBeVisible();
  await expect(detail.getByRole("heading", { name: "Withheld values" })).toBeVisible();
  await expect(detail.getByRole("textbox")).toHaveCount(0);
  await capture(page, "02-business-audit-detail-390", 390, 844);
  await page.keyboard.press("Escape");
  await capture(page, "03-business-audit-390", 390, 844);

  // Invalid filters are explained without a request.
  const requests = auditResponses.length;
  await page.getByRole("textbox", { name: "Actor account ID" }).fill("not-a-uuid");
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(page.getByText("Use a staff account ID.")).toBeVisible();
  expect(auditResponses).toHaveLength(requests);
  await signOut(page);

  expect(auditResponses.length).toBeGreaterThan(0);
  for (const cacheControl of auditResponses) expect(cacheControl).toContain("no-store");
});
