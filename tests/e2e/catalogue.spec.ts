import { randomBytes, randomUUID } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Locator, type Page } from "@playwright/test";

const password = process.env.IMS_E2E_AUTH_PASSWORD!;
const manager = "ims-e2e-manager";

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
  const folder = join(test.info().config.rootDir, "test-results", "ims-013-visual");
  await mkdir(folder, { recursive: true });
  await page.screenshot({ path: join(folder, name + ".png"), fullPage: true, animations: "disabled" });
}

async function choose(page: Page, label: string, option: string | RegExp) {
  await page.getByRole("combobox", { name: label, exact: true }).click();
  await page.getByRole("option", { name: option }).click();
}

async function selectRecord(page: Page, label: string, value: string, search: string) {
  await page.getByRole("button", { name: label, exact: true }).click();
  const picker = page.getByRole("dialog", { name: `Choose ${label.toLowerCase()}` });
  await picker.getByRole("searchbox", { name: search }).fill(value);
  await picker.getByRole("button", { name: new RegExp(value) }).click();
}

async function fillSupplier(page: Page, code: string, name: string) {
  await page.getByRole("textbox", { name: "Supplier code" }).fill(code);
  await page.getByRole("textbox", { name: "Supplier name" }).fill(name);
  await page.getByRole("textbox", { name: "Contact name" }).fill("Synthetic Accounts Desk");
  await page.getByRole("textbox", { name: "Email" }).fill("catalogue@example.test");
  await page.getByRole("textbox", { name: "Notes" }).fill("Synthetic delivery coordination for the regional workshop.");
}

function savedRecord(page: Page, resource: string) {
  return expect(page).toHaveURL(new RegExp(`/app/${resource}/[0-9a-f-]{36}$`));
}

async function search(page: Page, name: string, query: string, row: Locator) {
  await page.getByRole("searchbox", { name, exact: true }).fill(query);
  await expect(row).toBeVisible();
}

test("real catalogue management, archived history and identity-scoped viewer screens", async ({ page }) => {
  test.setTimeout(120_000);
  const tag = randomBytes(3).toString("hex");
  const category = `Aluminium sections ${tag}`;
  const unit = `Metre for extrusion ${tag}`;
  const material = `Roller guide profile ${tag}`;
  const supplier = `Synthetic Northern Profiles ${tag}`;
  await page.setViewportSize({ width: 1440, height: 900 });
  await signIn(page, manager);

  await mainLinks(page).getByRole("link", { name: "Categories and units" }).click();
  await page.getByRole("link", { name: "Add category" }).click();
  await page.getByRole("textbox", { name: "Category code" }).fill(`CAT-${tag}`);
  await page.getByRole("textbox", { name: "Category name" }).fill(category);
  await page.getByRole("button", { name: "Create category" }).click();
  await savedRecord(page, "catalogue/categories");
  const categoryPath = new URL(page.url()).pathname;
  await expect(page.getByRole("heading", { name: category })).toBeVisible();
  await page.getByRole("link", { name: "Back to catalogue" }).first().click();
  await expect(page.getByRole("link", { name: category })).toBeVisible();
  await capture(page, "04-categories-desktop", 1440, 900);

  await page.getByRole("tab", { name: "Units of measure" }).click();
  await page.getByRole("link", { name: "Add unit" }).click();
  await page.getByRole("textbox", { name: "Unit code" }).fill(`UNIT-${tag}`);
  await page.getByRole("textbox", { name: "Unit name" }).fill(unit);
  await page.getByRole("textbox", { name: "Unit symbol" }).fill(`m-${tag}`);
  await choose(page, "Maximum precision", "3 decimal places");
  await page.getByRole("button", { name: "Create unit" }).click();
  await savedRecord(page, "catalogue/units");
  await expect(page.getByText("3 decimal places", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Back to catalogue" }).first().click();
  await expect(page.getByRole("link", { name: unit })).toBeVisible();
  await capture(page, "05-units-tablet", 820, 1000);

  await page.setViewportSize({ width: 1440, height: 900 });
  await mainLinks(page).getByRole("link", { name: "Materials" }).click();
  await page.getByRole("link", { name: "Add material" }).click();
  await page.getByRole("textbox", { name: "Material code" }).fill(`MAT-${tag}`);
  await page.getByRole("textbox", { name: "Material name" }).fill(material);
  await selectRecord(page, "Category", category, "Search categories");
  await selectRecord(page, "Base unit", unit, "Search units");
  await choose(page, "Quantity precision", "3 decimal places");
  await page.getByRole("textbox", { name: /Low-stock threshold/ }).fill("1.250");
  await page.getByRole("textbox", { name: "Notes" }).fill("Synthetic profile for catalogue review. Opening count is pending.");
  await capture(page, "03-material-create-desktop", 1440, 900);
  const materialPost = page.waitForRequest((req) => req.method() === "POST" && req.url().endsWith("/api/v1/materials"));
  await page.getByRole("button", { name: "Create material" }).click();
  expect((await materialPost).postDataJSON().lowStockThreshold).toBe("1.250");
  await savedRecord(page, "materials");
  const materialPath = new URL(page.url()).pathname;
  await expect(page.getByText("Pending opening", { exact: true })).toBeVisible();
  await expect(page.getByText("Change saved", { exact: true })).toBeVisible();
  await capture(page, "02-material-detail-tablet", 820, 1000);

  await page.getByRole("link", { name: "Edit material", exact: true }).click();
  await page.getByRole("textbox", { name: "Material name" }).fill(material + " revised");
  await page.getByRole("textbox", { name: /Low-stock threshold/ }).fill("0");
  await page.getByRole("button", { name: "Save changes" }).click();
  await savedRecord(page, "materials");
  await expect(page.getByRole("heading", { name: material + " revised" })).toBeVisible();
  await page.getByRole("link", { name: "Back to materials" }).first().click();
  await choose(page, "Opening status", "Pending");
  await choose(page, "Status", "Active");
  await selectRecord(page, "Category", category, "Search categories");
  await search(page, "Search materials", tag, page.getByRole("link", { name: material + " revised" }));
  await expect(page.getByRole("table", { name: "Materials" }).getByText("Pending opening")).toBeVisible();
  await capture(page, "01-materials-desktop", 1440, 900);
  await expect(page.getByText("Change saved", { exact: true })).toHaveCount(0);
  await page.setViewportSize({ width: 720, height: 900 });
  await expect(page.getByRole("searchbox", { name: "Search materials" })).toBeVisible();
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(720);
  await page.getByRole("searchbox", { name: "Search materials" }).fill("no-match-" + tag);
  await expect(page.getByRole("heading", { name: "No matching records" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Clear filters", exact: true })).toHaveCount(1);
  await capture(page, "11-empty-materials", 820, 1000);

  await page.goto(categoryPath);
  await page.getByRole("button", { name: "Archive", exact: true }).click();
  await page.getByRole("textbox", { name: "Archive reason" }).fill("Synthetic attempt to archive a used category.");
  await page.getByRole("button", { name: "Archive category", exact: true }).click();
  await expect(page.getByText(/active references or unresolved dependencies/)).toBeVisible();

  await mainLinks(page).getByRole("link", { name: "Suppliers" }).click();
  await page.getByRole("link", { name: "Add supplier" }).click();
  await fillSupplier(page, `SUP-${tag}`, supplier);
  await page.getByRole("button", { name: "Create supplier" }).click();
  await savedRecord(page, "suppliers");
  const supplierPath = new URL(page.url()).pathname;
  await expect(page.getByText("catalogue@example.test")).toBeVisible();
  await page.getByRole("link", { name: "Edit supplier" }).click();
  await page.getByRole("textbox", { name: "Phone" }).fill("+94 00 000 0000");
  await capture(page, "07-supplier-edit-mobile", 390, 844);
  await page.getByRole("button", { name: "Save changes" }).click();
  await savedRecord(page, "suppliers");
  await expect(page.getByText("+94 00 000 0000")).toBeVisible();

  await page.setViewportSize({ width: 1440, height: 900 });
  await page.getByRole("link", { name: "Back to suppliers", exact: true }).click();
  await search(page, "Search suppliers", tag, page.getByRole("link", { name: supplier }));
  await capture(page, "06-suppliers-desktop", 1440, 900);
  await page.getByRole("link", { name: supplier }).click();
  await page.getByRole("button", { name: "Archive", exact: true }).click();
  const confirmation = page.getByRole("alertdialog");
  await expect(confirmation.getByText(/historical references will remain available/)).toBeVisible();
  await expect(confirmation.getByRole("button", { name: "Cancel" })).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("button", { name: "Archive", exact: true })).toBeFocused();
  await page.getByRole("button", { name: "Archive", exact: true }).click();
  await confirmation.getByRole("textbox", { name: "Archive reason" }).fill("Synthetic supplier no longer in use.");
  await capture(page, "08-archive-confirmation", 1440, 900);
  await confirmation.getByRole("button", { name: "Archive supplier" }).click();
  await expect(page.getByText("Archived", { exact: true })).toBeVisible();
  await expect(page.getByRole("link", { name: "Edit supplier" })).toHaveCount(0);

  await signOut(page);
  await signIn(page, "ims-e2e-viewer");
  await page.goto(supplierPath);
  await expect(page.getByRole("heading", { name: supplier })).toBeVisible();
  await expect(page.getByText("catalogue@example.test")).toHaveCount(0);
  await expect(page.getByText("Contact name", { exact: true })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Edit supplier" })).toHaveCount(0);
  await capture(page, "09-staff-viewer-tablet", 820, 1000);
  await page.goto(supplierPath + "/edit");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();

  await page.setViewportSize({ width: 1440, height: 900 });
  await signOut(page);
  await signIn(page, "ims-e2e-operational");
  await mainLinks(page).getByRole("link", { name: "Materials" }).click();
  await search(page, "Search materials", tag, page.getByText(material + " revised", { exact: true }));
  await expect(page.getByRole("table", { name: "Materials" }).getByRole("columnheader")).toHaveCount(3);
  await expect(page.getByRole("link", { name: "Add material" })).toHaveCount(0);
  await capture(page, "10-operational-viewer-mobile", 390, 844);
  await page.getByRole("button", { name: "Toggle sidebar" }).click();
  await expect(mainLinks(page).getByRole("link", { name: "Materials" })).toBeVisible();
  await page.keyboard.press("Escape");
  const forbiddenReads: string[] = [];
  page.on("request", (req) => {
    if (req.method() === "GET" && new URL(req.url()).pathname === materialPath.replace("/app", "/api/v1")) forbiddenReads.push(req.url());
  });
  await page.goto(materialPath);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  expect(forbiddenReads).toEqual([]);
});

test("recovers a committed lost response and requires review of a stale revision", async ({ page }) => {
  test.setTimeout(90_000);
  await page.setViewportSize({ width: 1440, height: 900 });
  await signIn(page, manager);
  const tag = randomBytes(3).toString("hex");
  const name = `Synthetic delivery desk ${tag}`;
  const code = `REC-${tag}`;
  let operationKey = "";
  let writes = 0;
  await page.route("**/api/v1/suppliers", async (route) => {
    if (route.request().method() !== "POST") return route.continue();
    writes++;
    operationKey = route.request().headers()["idempotency-key"];
    const committed = await route.fetch();
    expect(committed.status()).toBe(201);
    await route.abort("connectionfailed");
  });
  await page.goto("/app/suppliers/new");
  await fillSupplier(page, code, name);
  await page.getByRole("button", { name: "Create supplier" }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Create supplier" })).toBeDisabled();
  await expect(page.getByText(operationKey)).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Copy operation reference" })).toBeVisible();
  await capture(page, "12-unknown-outcome", 1440, 900);
  await page.getByRole("button", { name: "Check operation status" }).click();
  await expect(page.getByText("Committed change found")).toBeVisible();
  expect(writes).toBe(1);
  await savedRecord(page, "suppliers");
  await expect(page.getByRole("heading", { name })).toBeVisible();
  const api = new URL(page.url()).pathname.replace("/app", "/api/v1");
  await page.getByRole("link", { name: "Edit supplier" }).click();
  await expect(page.getByRole("textbox", { name: "Supplier name" })).toHaveValue(name);
  const csrfReply = await page.request.get("/api/v1/auth/csrf");
  expect(csrfReply.ok()).toBeTruthy();
  const { requestToken } = await csrfReply.json();
  const concurrent = await page.request.put(api, {
    data: { code, name: "Synthetic change from another request", expectedVersion: "0" },
    headers: { "X-CSRF-Token": requestToken, "Idempotency-Key": randomUUID() },
  });
  expect(concurrent.status()).toBe(200);
  await page.getByRole("textbox", { name: "Supplier name" }).fill("Synthetic retained draft");
  await page.getByRole("button", { name: "Save changes" }).click();
  await expect(page.getByText("Review the latest record")).toBeVisible();
  await expect(page.getByRole("textbox", { name: "Supplier name" })).toHaveValue("Synthetic retained draft");
  await page.getByRole("button", { name: "Replace draft with latest values" }).click();
  await expect(page.getByRole("textbox", { name: "Supplier name" })).toHaveValue("Synthetic change from another request");
  await page.getByRole("textbox", { name: "Supplier name" }).fill("Synthetic reviewed change");
  await page.getByRole("button", { name: "Save changes" }).click();
  await expect(page.getByRole("heading", { name: "Synthetic reviewed change" })).toBeVisible();
});
