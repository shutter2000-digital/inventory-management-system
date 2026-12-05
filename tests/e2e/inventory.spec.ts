import { randomBytes, randomUUID } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";

const password = process.env.IMS_E2E_AUTH_PASSWORD!;
const balances = "/app/inventory/balances";
const movements = "/app/inventory/movements";
const receive = "/app/inventory/receive";
const opening = "/app/opening-stock";
const batches = "/api/v1/opening/batches";
const observation = "2026-06-10";

type Material = { id: string; code: string; name: string; baseUnitId: string };
type OpeningLine = { materialId: string; baseUnitId: string; quantity: string };
type Batch = { id: string; version: string };

async function signIn(page: Page, user: string) {
  await page.goto("/login");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL(/\/app(?:\/|$)/);
}

async function switchUser(page: Page, user: string) {
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(page.getByRole("heading", { name: "Staff sign in" })).toBeVisible();
  await signIn(page, user);
}

async function capture(page: Page, name: string, width: number, height: number) {
  await reflow(page, width, height);
  await page.evaluate(() => window.scrollTo(0, 0));
  const folder = join(test.info().config.rootDir, "test-results", "ims-017-visual");
  await mkdir(folder, { recursive: true });
  await page.screenshot({ path: join(folder, name + ".png"), fullPage: true, animations: "disabled" });
}

async function reflow(page: Page, width: number, height: number) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
}

async function verifyFormControlsFit(page: Page) {
  await expect.poll(() => page.locator("#main-content form input, #main-content form textarea, #main-content form button[aria-haspopup]")
    .evaluateAll((fields) => fields.every((field) => {
      const card = field.closest('[data-slot="card"]');
      return !card || field.getBoundingClientRect().right <= card.getBoundingClientRect().right;
    }))).toBe(true);
}

async function mutation<T>(page: Page, path: string, data: object, method = "POST"): Promise<T> {
  const csrf = await page.request.get("/api/v1/auth/csrf");
  expect(csrf.status()).toBe(200);
  const reply = await page.request.fetch(path, { method, data, headers: {
    "X-CSRF-Token": (await csrf.json()).requestToken, "Idempotency-Key": randomUUID(),
  } });
  expect(reply.status(), path).toBe(method === "POST" && (path === batches || !path.startsWith(batches)) ? 201 : 200);
  return reply.json();
}

async function seed(page: Page) {
  const tag = randomBytes(3).toString("hex");
  const category = await mutation<{ id: string }>(page, "/api/v1/categories", { code: "CAT-" + tag, name: "Shutter service stock " + tag });
  const piece = await mutation<{ id: string }>(page, "/api/v1/units", { code: "PC-" + tag, name: "Piece " + tag, symbol: "pc-" + tag, precision: 0 });
  const metre = await mutation<{ id: string }>(page, "/api/v1/units", { code: "M-" + tag, name: "Metre " + tag, symbol: "m-" + tag, precision: 3 });
  const makeMaterial = (prefix: string, name: string, baseUnitId: string, quantityPrecision: number, lowStockThreshold: string | null) =>
    mutation<Material>(page, "/api/v1/materials", { code: prefix + "-" + tag, name, categoryId: category.id,
      baseUnitId, quantityPrecision, lowStockThreshold });
  const positive = await makeMaterial("LATCH", "Heavy-duty replacement shutter latch assembly", piece.id, 0, "6");
  const zero = await makeMaterial("RUNNER", "Reinforced aluminium bottom rail for wide service entrances", metre.id, 3, "0");
  const pending = await makeMaterial("STOP", "Galvanized side guide stop plate", piece.id, 0, null);
  const supplier = await mutation<{ id: string; code: string; name: string }>(page, "/api/v1/suppliers", {
    code: "SUP-" + tag, name: "Southern Industrial Profiles and Component Distribution " + tag,
  });
  return { tag, positive, zero, pending, supplier };
}

async function pick(page: Page, label: string, code: string, kind: "materials" | "suppliers") {
  await page.getByRole("button", { name: label, exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Choose " + label.toLowerCase() });
  await dialog.getByRole("searchbox", { name: "Search " + kind }).fill(code);
  await dialog.getByRole("button", { name: new RegExp(code) }).click();
}

async function confirmation(page: Page, action: string) {
  await page.getByRole("button", { name: action, exact: true }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: action, exact: true }).click();
}

function line(material: Material, quantity: string): OpeningLine {
  return { materialId: material.id, baseUnitId: material.baseUnitId, quantity };
}

test("approved mixed opening, verified delivery and read-only history through the stock workspace", async ({ page }) => {
  test.setTimeout(145_000);
  await signIn(page, "ims-e2e-manager");
  const data = await seed(page);
  await page.goto(opening);
  await expect(page.getByRole("heading", { name: "Opening stock" })).toBeVisible();
  await page.getByRole("link", { name: "New opening batch" }).click();
  await page.getByLabel("Observation date").fill(observation);
  await page.getByLabel("Source reference").fill("Synthetic opening sheet " + data.tag);
  await pick(page, "Material 1", data.positive.code, "materials");
  await page.getByLabel("Quantity 1").fill("5");
  await page.getByRole("button", { name: "Add material line" }).click();
  await pick(page, "Material 2", data.zero.code, "materials");
  await page.getByLabel("Quantity 2").fill("0");
  await page.getByLabel("Source row 2").fill("Count sheet row 2");
  await capture(page, "01-opening-draft-tablet", 768, 980);
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page).toHaveURL(/\/app\/opening-stock\/[a-f0-9-]{36}$/);
  const batchPath = new URL(page.url()).pathname;
  await confirmation(page, "Submit for approval");
  await expect(page.getByText("Pending approval", { exact: true })).toBeVisible();
  await page.goto(balances);
  await page.getByRole("searchbox", { name: "Search stock balances" }).fill(data.tag);
  const pendingRow = page.getByRole("row", { name: new RegExp(data.positive.code) });
  await expect(pendingRow).toContainText("Pending opening");
  await capture(page, "02-pending-balances-desktop", 1440, 900);

  await switchUser(page, "ims-e2e-reviewer");
  await page.goto(opening + "?status=pending");
  await expect(page.getByRole("link", { name: "Synthetic opening sheet " + data.tag })).toBeVisible();
  await capture(page, "03-opening-queue-desktop", 1440, 900);
  await page.goto(batchPath);
  await page.getByLabel("Decision reason").fill("The physical count agrees with the signed workshop sheet.");
  await page.getByLabel("Sign-off reference").fill("SYN-SIGN-" + data.tag);
  await capture(page, "04-independent-opening-review", 1440, 980);
  await confirmation(page, "Approve opening");
  await expect(page.getByText("Opening established", { exact: true })).toBeVisible();
  await expect(page.getByText("Verified zero", { exact: true })).toBeVisible();
  await capture(page, "05-mixed-opening-result", 1440, 980);
  await page.getByRole("link", { name: "View opening posting" }).click();
  await expect(page.getByRole("table", { name: "Posting movements" }).getByRole("row")).toHaveCount(2);
  await expect(page.getByRole("table", { name: "Posting movements" })).toContainText("+5");
  await page.goto(balances);
  await page.getByRole("searchbox", { name: "Search stock balances" }).fill(data.tag);
  await expect(page.getByRole("row", { name: new RegExp(data.positive.code) })).toContainText("Low stock");
  await capture(page, "15-established-and-low-stock-desktop", 1440, 900);

  await page.goto(receive);
  await page.getByLabel("Delivery reference").fill("DN-" + data.tag);
  await pick(page, "Supplier", data.supplier.code, "suppliers");
  await page.getByRole("button", { name: "Material 1", exact: true }).click();
  const picker = page.getByRole("dialog", { name: "Choose material 1" });
  await picker.getByRole("searchbox").fill(data.pending.code);
  await expect(picker.getByText("No matching active records.")).toBeVisible();
  await picker.getByRole("searchbox").press("Escape");
  await expect(page.getByRole("button", { name: "Material 1", exact: true })).toBeFocused();
  await pick(page, "Material 1", data.positive.code, "materials");
  await page.getByLabel("Quantity 1").fill("1.5");
  await page.getByRole("button", { name: "Review receipt" }).click();
  await expect(page.getByText("Use a whole number for this material.")).toBeVisible();
  await capture(page, "16-receipt-validation-mobile", 390, 844);
  await verifyFormControlsFit(page);
  await page.getByLabel("Quantity 1").fill("2");
  await page.getByRole("button", { name: "Add material line" }).click();
  await pick(page, "Material 2", data.zero.code, "materials");
  await page.getByLabel("Quantity 2").fill("1.125");
  await page.getByRole("button", { name: "Add material line" }).click();
  await pick(page, "Material 3", data.positive.code, "materials");
  await page.getByLabel("Quantity 3").fill("1");
  await capture(page, "06-receipt-preparation-mobile", 390, 844);
  await verifyFormControlsFit(page);
  await page.evaluate(() => { document.documentElement.style.fontSize = "200%"; });
  await reflow(page, 390, 844);
  await verifyFormControlsFit(page);
  await page.evaluate(() => { document.documentElement.style.fontSize = ""; });
  await page.getByRole("button", { name: "Review receipt" }).click();
  await expect(page.getByRole("table", { name: "Receipt review lines" }).getByRole("row")).toHaveCount(4);
  await capture(page, "07-receipt-review-mobile", 390, 844);
  await page.getByRole("button", { name: "Post receipt", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Receipt committed" })).toBeVisible();
  await expect(page.getByRole("table", { name: "Committed balance snapshot" })).toContainText("1.125");
  await capture(page, "08-committed-receipt-desktop", 1440, 900);
  await page.getByRole("link", { name: "View posting" }).click();
  const postingTable = page.getByRole("table", { name: "Posting movements" });
  await expect(postingTable.getByRole("row").nth(1)).toContainText("+2");
  await expect(postingTable.getByRole("row").nth(2)).toContainText("+1.125");
  await expect(postingTable.getByRole("row").nth(3)).toContainText("+1");
  await expect(page.getByText(data.supplier.name, { exact: true })).toBeVisible();
  await expect(page.getByText("DN-" + data.tag, { exact: true })).toBeVisible();
  await capture(page, "09-receipt-posting-detail", 1440, 900);
  await page.goto(movements);
  await page.getByRole("searchbox", { name: "Search delivery reference" }).fill("DN-" + data.tag);
  await expect(page.getByRole("table", { name: "Stock movements" }).getByRole("row")).toHaveCount(4);
  await capture(page, "10-movement-history-desktop", 1440, 900);
  await page.goto(balances + "/" + data.positive.id);
  await expect(page.getByRole("heading", { name: data.positive.name })).toBeVisible();
  await expect(page.getByText("8", { exact: true })).toHaveCount(2);

  await switchUser(page, "ims-e2e-viewer");
  await page.goto(balances);
  await expect(page.getByRole("heading", { name: "Stock balances" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Receive stock" })).toHaveCount(0);
  await page.goto(receive);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await switchUser(page, "ims-e2e-inventory-admin");
  await page.goto(movements);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
});

test("stale opening drafts, independent rejection, verified zero and lost receipt response", async ({ page }) => {
  test.setTimeout(145_000);
  await signIn(page, "ims-e2e-dual");
  const data = await seed(page);
  const first = { baselineDate: observation, sourceReference: "Synthetic draft " + data.tag, lines: [line(data.pending, "3")] };
  const draft = await mutation<Batch>(page, batches, first);
  const draftPath = `${opening}/${draft.id}`;
  await page.goto(draftPath + "/edit");
  await expect(page.getByRole("heading", { name: "Edit opening draft" })).toBeVisible();
  await page.getByLabel("Source reference").fill("Reconciled count " + data.tag);
  await mutation(page, batches + "/" + draft.id, { ...first, sourceReference: "Updated source record", expectedVersion: draft.version }, "PUT");
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page.getByText("Opening draft changed", { exact: true })).toBeVisible();
  await expect(page.getByLabel("Source reference")).toHaveValue("Reconciled count " + data.tag);
  await capture(page, "11-stale-opening-draft", 1440, 980);
  await page.getByRole("button", { name: "Keep my edits and use current revision" }).click();
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page).toHaveURL(new RegExp(draftPath + "$"));
  await confirmation(page, "Submit for approval");
  await expect(page.getByText("Independent approval required")).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve opening" })).toHaveCount(0);
  const zero = await mutation<Batch>(page, batches, {
    baselineDate: observation, sourceReference: "Independent zero observation " + data.tag, lines: [line(data.zero, "0")],
  });
  await mutation(page, batches + "/" + zero.id + "/submit", { expectedVersion: zero.version });
  await switchUser(page, "ims-e2e-reviewer");
  await page.goto(draftPath);
  await page.getByLabel("Decision reason").fill("The attached count evidence needs reconciliation.");
  await confirmation(page, "Reject batch");
  await expect(page.getByText("Rejection recorded", { exact: true })).toBeVisible();
  await page.goto(opening + "/" + zero.id);
  await page.getByLabel("Decision reason").fill("Opening was independently verified at zero.");
  await page.getByLabel("Sign-off reference").fill("ZERO-SIGN-" + data.tag);
  await confirmation(page, "Approve opening");
  await expect(page.getByText("Verified zero established", { exact: true })).toBeVisible();
  await expect(page.getByRole("link", { name: "View opening posting" })).toHaveCount(0);
  await capture(page, "12-all-zero-opening-result", 1440, 900);

  await switchUser(page, "ims-e2e-operational");
  await page.goto(balances);
  await expect(page.getByRole("heading", { name: "Stock availability" })).toBeVisible();
  const lookUp = async (code: string) => {
    await page.getByRole("searchbox", { name: "Material code" }).fill(code);
    await page.getByRole("button", { name: "Check availability" }).click();
  };
  await lookUp(data.pending.code);
  await expect(page.getByText("Pending opening", { exact: true })).toBeVisible();
  await lookUp(data.zero.code);
  await expect(page.getByText("0", { exact: true })).toBeVisible();
  await expect(page.getByText(data.zero.id, { exact: true })).toHaveCount(0);
  await capture(page, "13-restricted-availability-mobile", 390, 844);
  for (const route of [balances + "/" + data.zero.id, movements, receive]) {
    await page.goto(route);
    await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  }

  await switchUser(page, "ims-e2e-reviewer");
  await page.goto(receive);
  await page.getByRole("combobox", { name: "Supplier arrangement" }).click();
  await page.getByRole("option", { name: "Supplier unavailable or not applicable" }).click();
  await page.getByLabel("Delivery reference").fill("EX-" + data.tag);
  await pick(page, "Material 1", data.zero.code, "materials");
  await page.getByLabel("Quantity 1").fill("2.250");
  await page.getByRole("button", { name: "Review receipt" }).click();
  await expect(page.getByText("Explain why a supplier is unavailable or does not apply.")).toBeVisible();
  await page.getByLabel("Supplier exception explanation").fill("Verified transfer from the synthetic commissioning stock.");
  await page.getByRole("button", { name: "Review receipt" }).click();
  let posts = 0;
  await page.route("**/api/v1/stock/receipts", async (route) => {
    posts++;
    const reply = await route.fetch();
    expect(reply.status()).toBe(201);
    await route.abort();
  });
  await page.getByRole("button", { name: "Post receipt", exact: true }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Post receipt", exact: true })).toBeDisabled();
  await capture(page, "14-uncertain-receipt-tablet", 768, 980);
  await page.getByRole("button", { name: "Check operation status" }).click();
  await expect(page.getByText("Committed receipt found", { exact: true })).toBeVisible();
  expect(posts).toBe(1);
  await page.getByRole("link", { name: "View posting" }).click();
  await expect(page.getByRole("table", { name: "Posting movements" }).getByRole("row")).toHaveCount(2);
  await expect(page.getByRole("table", { name: "Posting movements" })).toContainText("+2.250");
  await page.goto(balances + "/" + data.zero.id);
  await expect(page.getByText("2.250", { exact: true })).toHaveCount(2);
});
