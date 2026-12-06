import { randomBytes, randomUUID } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";
import {
  zGetMaterialResponse, zGetOpeningBatchResponse, zGetStockBalanceResponse, zGetStockPostingResponse,
  zGetSupplierResponse, zLookupStockAvailabilityResponse, zPageResponseOfUnitOfMeasureDto, zPostStockReceiptResponse,
} from "../../frontend/src/lib/api/generated/zod.gen";

const password = process.env.IMS_E2E_AUTH_PASSWORD!;
const balances = "/app/inventory/balances";
const movements = "/app/inventory/movements";
const receive = "/app/inventory/receive";
const opening = "/app/opening-stock";
const batches = "/api/v1/opening/batches";
const receipts = "/api/v1/stock/receipts";
const observation = "2026-06-10";
test.use({ actionTimeout: 15_000 });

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

async function write(page: Page, path: string, data: object, method = "POST", key: string = randomUUID()) {
  const csrf = await page.request.get("/api/v1/auth/csrf");
  expect(csrf.status()).toBe(200);
  return page.request.fetch(path, { method, data, headers: {
    "X-CSRF-Token": (await csrf.json()).requestToken, "Idempotency-Key": key,
  } });
}

async function mutation<T>(page: Page, path: string, data: object, method = "POST"): Promise<T> {
  const reply = await write(page, path, data, method);
  expect(reply.status(), path).toBe(method === "POST" && (path === batches || !path.startsWith(batches)) ? 201 : 200);
  return reply.json();
}

async function read(page: Page, path: string): Promise<unknown> {
  const reply = await page.request.get(path);
  expect(reply.status(), path).toBe(200);
  return reply.json();
}

async function choose(page: Page, label: string, option: string) {
  await page.getByRole("combobox", { name: label, exact: true }).click();
  await page.getByRole("option", { name: option, exact: true }).click();
}

async function createCatalogue(page: Page) {
  const tag = process.env.IMS_E2E_GATE1_TAG ?? randomBytes(3).toString("hex").toUpperCase();
  expect(tag).toMatch(/^[0-9A-F]{6}$/);
  const category = "DEMO-CAT-" + tag;
  await page.getByRole("navigation", { name: "Primary navigation" }).getByRole("link", { name: "Categories and units" }).click();
  await page.getByRole("link", { name: "Add category" }).click();
  await page.getByLabel("Category code").fill(category);
  await page.getByLabel("Category name").fill("Synthetic commissioning materials " + tag);
  await page.getByRole("button", { name: "Create category" }).click();
  await expect(page).toHaveURL(/\/app\/catalogue\/categories\/[a-f0-9-]{36}$/);

  for (const unit of [
    { code: "DEMO-PCS", name: "Demonstration piece", symbol: "pcs", precision: 0 },
    { code: "DEMO-M", name: "Demonstration metre", symbol: "m", precision: 3 },
    { code: "DEMO-L", name: "Demonstration litre", symbol: "L", precision: 3 },
  ]) {
    const result = zPageResponseOfUnitOfMeasureDto.parse(await read(page, "/api/v1/units?search=" + unit.code));
    const existing = result.items.find((item) => item.code === unit.code);
    if (existing) expect(existing).toMatchObject({ symbol: unit.symbol, precision: unit.precision, active: true });
    else await mutation(page, "/api/v1/units", unit);
  }

  async function createMaterial(code: string, name: string, unit: string, precision: string, threshold?: string) {
    await page.goto("/app/materials");
    await page.getByRole("link", { name: "Add material" }).click();
    await page.getByLabel("Material code").fill(code);
    await page.getByLabel("Material name").fill(name);
    await pick(page, "Category", category, "categories");
    await pick(page, "Base unit", unit, "units");
    await choose(page, "Quantity precision", precision);
    if (threshold !== undefined) await page.getByLabel(/Low-stock threshold/).fill(threshold);
    await page.getByRole("button", { name: "Create material" }).click();
    await expect(page).toHaveURL(/\/app\/materials\/[a-f0-9-]{36}$/);
    await expect(page.getByText("Pending opening", { exact: true })).toBeVisible();
    return zGetMaterialResponse.parse(await read(page, new URL(page.url()).pathname.replace("/app", "/api/v1")));
  }

  const motor = await createMaterial("DEMO-MOT-" + tag, "Heavy-duty roller shutter motor assembly", "DEMO-PCS", "0 · Whole quantities", "10");
  const slat = await createMaterial("DEMO-SLT-" + tag, "Reinforced aluminium slat for wide service entrances", "DEMO-M", "3 decimal places");
  const paint = await createMaterial("DEMO-PNT-" + tag, "Industrial paint", "DEMO-L", "3 decimal places", "0");
  const pending = await createMaterial("DEMO-RAL-" + tag, "Galvanized guide rail", "DEMO-M", "3 decimal places");
  expect([motor.quantityPrecision, slat.quantityPrecision, paint.quantityPrecision, pending.quantityPrecision]).toEqual([0, 3, 3, 3]);

  const supplierCode = "DEMO-SUP-" + tag;
  await page.goto("/app/suppliers");
  await page.getByRole("link", { name: "Add supplier" }).click();
  await page.getByLabel("Supplier code").fill(supplierCode);
  await page.getByLabel("Supplier name").fill("Demonstration Materials Supplier for Synthetic Shutter Deliveries");
  await page.getByLabel("Email").fill("gate-verification@example.test");
  await page.getByRole("button", { name: "Create supplier" }).click();
  await expect(page).toHaveURL(/\/app\/suppliers\/[a-f0-9-]{36}$/);
  const supplier = zGetSupplierResponse.parse(await read(page, new URL(page.url()).pathname.replace("/app", "/api/v1")));
  await page.getByRole("link", { name: "Back to suppliers", exact: true }).click();
  await page.getByRole("searchbox", { name: "Search suppliers" }).fill(supplierCode);
  await expect(page.getByRole("link", { name: supplier.name, exact: true })).toBeVisible();

  return { tag, motor, slat, paint, pending, supplier };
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

async function pick(page: Page, label: string, code: string, kind: "materials" | "suppliers" | "categories" | "units") {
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

test("Gate 1 catalogue, independent opening, verified delivery and read-only history", async ({ page }) => {
  test.setTimeout(145_000);
  await signIn(page, "ims-e2e-manager");
  const data = await createCatalogue(page);
  const balance = async (material: Material) =>
    zGetStockBalanceResponse.parse(await read(page, "/api/v1/stock/balances/" + material.id));
  for (const material of [data.motor, data.slat, data.paint, data.pending]) {
    expect(await balance(material)).toMatchObject({ openingEstablished: false, physicalVersion: "0", version: "0" });
  }
  await page.goto(opening);
  await expect(page.getByRole("heading", { name: "Opening stock" })).toBeVisible();
  await page.getByRole("link", { name: "New opening batch" }).click();
  await page.getByLabel("Observation date").fill(observation);
  await page.getByLabel("Source reference").fill("Synthetic opening sheet " + data.tag);
  await pick(page, "Material 1", data.motor.code, "materials");
  await page.getByLabel("Quantity 1").fill("10");
  await page.getByRole("button", { name: "Add material line" }).click();
  await pick(page, "Material 2", data.slat.code, "materials");
  await page.getByLabel("Quantity 2").fill("250.500");
  await page.getByLabel("Source row 2").fill("Count sheet row 2");
  await page.getByRole("button", { name: "Add material line" }).click();
  await pick(page, "Material 3", data.paint.code, "materials");
  await page.getByLabel("Quantity 3").fill("0.000");
  await capture(page, "01-opening-draft-tablet", 768, 980);
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page).toHaveURL(/\/app\/opening-stock\/[a-f0-9-]{36}$/);
  const batchPath = new URL(page.url()).pathname;
  const batchApi = batches + "/" + batchPath.split("/").at(-1);
  const draft = zGetOpeningBatchResponse.parse(await read(page, batchApi));
  expect(draft).toMatchObject({ status: "draft", baselineDate: observation, sourceReference: "Synthetic opening sheet " + data.tag });
  expect(draft.lines[1]).toMatchObject({ materialId: data.slat.id, baseUnitId: data.slat.baseUnitId, sourceRowReference: "Count sheet row 2" });
  await confirmation(page, "Submit for approval");
  await expect(page.getByText("Pending approval", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve opening" })).toHaveCount(0);
  const submitted = zGetOpeningBatchResponse.parse(await read(page, batchApi));
  expect(submitted.version).not.toBe(draft.version);
  expect(await balance(data.motor)).toMatchObject({ openingEstablished: false, physicalVersion: "0", version: "0" });
  await page.goto(balances);
  await page.getByRole("searchbox", { name: "Search stock balances" }).fill(data.tag);
  const pendingRow = page.getByRole("row", { name: new RegExp(data.motor.code) });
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
  await expect(page.getByRole("table", { name: "Posting movements" }).getByRole("row")).toHaveCount(3);
  await expect(page.getByRole("table", { name: "Posting movements" })).toContainText("+10");
  expect(await balance(data.motor)).toMatchObject({
    openingEstablished: true, onHand: "10", reserved: "0", available: "10", physicalVersion: "1", version: "1",
  });
  expect(await balance(data.paint)).toMatchObject({
    openingEstablished: true, onHand: "0", reserved: "0", available: "0", physicalVersion: "0", version: "1",
  });
  await page.goto(balances);
  await page.getByRole("searchbox", { name: "Search stock balances" }).fill(data.tag);
  await expect(page.getByRole("row", { name: new RegExp(data.motor.code) })).toContainText("Low stock");
  await capture(page, "15-established-and-low-stock-desktop", 1440, 900);

  await switchUser(page, "ims-e2e-manager");
  await page.goto(receive);
  await page.getByLabel("Delivery reference").fill("DN-" + data.tag);
  await pick(page, "Supplier", data.supplier.code, "suppliers");
  await page.getByRole("button", { name: "Material 1", exact: true }).click();
  const picker = page.getByRole("dialog", { name: "Choose material 1" });
  await picker.getByRole("searchbox").fill(data.pending.code);
  await expect(picker.getByText("No matching active records.")).toBeVisible();
  await picker.getByRole("searchbox").press("Escape");
  await expect(page.getByRole("button", { name: "Material 1", exact: true })).toBeFocused();
  await pick(page, "Material 1", data.motor.code, "materials");
  await page.getByLabel("Quantity 1").fill("1.5");
  await page.getByRole("button", { name: "Review receipt" }).click();
  await expect(page.getByText("Use a whole number for this material.")).toBeVisible();
  await capture(page, "16-receipt-validation-mobile", 390, 844);
  await verifyFormControlsFit(page);
  await page.getByLabel("Quantity 1").fill("5");
  await page.getByRole("button", { name: "Add material line" }).click();
  await pick(page, "Material 2", data.slat.code, "materials");
  await page.getByLabel("Quantity 2").fill("100.250");
  await page.getByRole("button", { name: "Add material line" }).click();
  await pick(page, "Material 3", data.paint.code, "materials");
  await page.getByLabel("Quantity 3").fill("2.500");
  await capture(page, "06-receipt-preparation-mobile", 390, 844);
  await verifyFormControlsFit(page);
  await page.evaluate(() => { document.documentElement.style.fontSize = "200%"; });
  await reflow(page, 390, 844);
  await verifyFormControlsFit(page);
  await page.evaluate(() => { document.documentElement.style.fontSize = ""; });
  await page.getByRole("button", { name: "Review receipt" }).click();
  await expect(page.getByRole("table", { name: "Receipt review lines" }).getByRole("row")).toHaveCount(4);
  await capture(page, "07-receipt-review-mobile", 390, 844);
  const receiptUrl = "**" + receipts;
  // Send one otherwise valid request with invalid precision on line two.
  await page.route(receiptUrl, async (route) => {
    const body = route.request().postDataJSON();
    body.lines[1].quantity = "100.2501";
    await route.continue({ postData: JSON.stringify(body) });
  }, { times: 1 });
  const rejected = page.waitForResponse((reply) => new URL(reply.url()).pathname === receipts);
  await page.getByRole("button", { name: "Post receipt", exact: true }).click();
  const failed = await rejected;
  expect(failed.status()).toBe(422);
  expect(await failed.json()).toMatchObject({ code: "quantity.precision", errors: [{ path: "lines[1].quantity" }] });
  await expect(page.getByLabel("Quantity 2")).toHaveAccessibleDescription(/approved material precision/i);
  await expect(page.getByLabel("Quantity 2")).toHaveValue("100.250");
  await expect(page.getByLabel("Quantity 1")).toHaveValue("5");
  expect(await balance(data.motor)).toMatchObject({ onHand: "10", physicalVersion: "1", version: "1" });
  const failedKey = failed.request().headers()["idempotency-key"];
  expect((await page.request.get("/api/v1/operations/" + failedKey)).status()).toBe(404);
  await capture(page, "17-receipt-server-line-error-mobile", 390, 844);

  await page.getByRole("button", { name: "Review receipt" }).click();
  const committed = page.waitForResponse((reply) => new URL(reply.url()).pathname === receipts);
  await page.getByRole("button", { name: "Post receipt", exact: true }).click();
  const first = await committed;
  expect(first.status()).toBe(201);
  const original = zPostStockReceiptResponse.parse(await first.json());
  const originalKey = first.request().headers()["idempotency-key"];
  const payload = first.request().postDataJSON();
  expect(original.operationId).toBe(originalKey);
  expect(original.movementIds).toHaveLength(3);
  const replay = await write(page, receipts, payload, "POST", originalKey);
  expect(replay.status()).toBe(201);
  expect(replay.headers()["idempotency-replayed"]).toBe("true");
  expect(await replay.json()).toEqual(await first.json());
  const conflict = await write(page, receipts, { ...payload, lines: [{ materialId: data.motor.id, quantity: "6" }] }, "POST", originalKey);
  expect(conflict.status()).toBe(409);
  expect(await conflict.json()).toMatchObject({ code: "operation.keyConflict" });
  expect((await write(page, batches, { baselineDate: observation, sourceReference: "Synthetic replay check",
    lines: [line(data.pending, "0")] }, "POST", originalKey)).status()).toBe(409);
  await expect(page.getByRole("heading", { name: "Receipt committed" })).toBeVisible();
  await expect(page.getByRole("table", { name: "Committed balance snapshot" })).toContainText("350.750");
  for (const [material, quantity, physicalVersion] of [
    [data.motor, "15", "2"], [data.slat, "350.750", "2"], [data.paint, "2.500", "1"],
  ] as const) {
    expect(await balance(material)).toMatchObject({ openingEstablished: true, onHand: quantity, reserved: "0",
      available: quantity, physicalVersion, version: "2" });
  }
  const posting = zGetStockPostingResponse.parse(await read(page, "/api/v1/stock/postings/" + original.postingId));
  expect(posting).toMatchObject({ deliveryReference: payload.deliveryReference, supplierId: data.supplier.id,
    actor: { displayName: "Synthetic Factory Manager" } });
  expect(posting.recordedAt).toMatch(/Z$/);
  expect(original.committedAt).toMatch(/Z$/);
  expect(Date.parse(posting.recordedAt)).toBeLessThanOrEqual(Date.parse(original.committedAt));
  const colombo = new Intl.DateTimeFormat("en-CA", { dateStyle: "short", timeZone: "Asia/Colombo" });
  expect(posting.effectiveDate).toBe(colombo.format(new Date(posting.recordedAt)));
  expect(posting.movements.map(({ lineNo, materialId, quantityDelta }) => [lineNo, materialId, quantityDelta])).toEqual([
    [1, data.motor.id, "5"], [2, data.slat.id, "100.250"], [3, data.paint.id, "2.500"],
  ]);
  await capture(page, "08-committed-receipt-desktop", 1440, 900);
  await page.getByRole("link", { name: "View posting" }).click();
  const postingTable = page.getByRole("table", { name: "Posting movements" });
  await expect(postingTable.getByRole("row").nth(1)).toContainText("+5");
  await expect(postingTable.getByRole("row").nth(2)).toContainText("+100.250");
  await expect(postingTable.getByRole("row").nth(3)).toContainText("+2.500");
  await expect(page.getByText(data.supplier.name, { exact: true })).toBeVisible();
  await expect(page.getByText("DN-" + data.tag, { exact: true })).toBeVisible();
  await capture(page, "09-receipt-posting-detail", 1440, 900);
  await page.goto(movements);
  await page.getByRole("searchbox", { name: "Search delivery reference" }).fill("DN-" + data.tag);
  await expect(page.getByRole("table", { name: "Stock movements" }).getByRole("row")).toHaveCount(4);
  await capture(page, "10-movement-history-desktop", 1440, 900);
  await page.goto(balances + "/" + data.motor.id);
  await expect(page.getByRole("heading", { name: data.motor.name })).toBeVisible();
  await expect(page.getByText("15", { exact: true })).toHaveCount(2);

  await switchUser(page, "ims-e2e-viewer");
  await page.goto(balances);
  await expect(page.getByRole("heading", { name: "Stock balances" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Receive stock" })).toHaveCount(0);
  expect((await write(page, receipts, payload)).status()).toBe(403);
  expect((await write(page, "/api/v1/materials", {
    code: "DENIED-" + data.tag, name: "Synthetic denied write", categoryId: data.motor.categoryId,
    baseUnitId: data.motor.baseUnitId, quantityPrecision: 0,
  })).status()).toBe(403);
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
  const approvalRequests: { key: string; body: string | null }[] = [];
  await page.route("**" + batches + "/" + zero.id + "/approve", async (route) => {
    approvalRequests.push({ key: route.request().headers()["idempotency-key"], body: route.request().postData() });
    const reply = await route.fetch();
    expect(reply.status()).toBe(200);
    if (approvalRequests.length === 1) {
      await route.abort();
    } else {
      expect(reply.headers()["idempotency-replayed"]).toBe("true");
      await route.fulfill({ response: reply });
    }
  });
  await confirmation(page, "Approve opening");
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Retry same request" }).click();
  await expect(page.getByText("Verified zero established", { exact: true })).toBeVisible();
  expect(approvalRequests).toEqual([approvalRequests[0], approvalRequests[0]]);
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
  const pendingAvailability = await read(page, "/api/v1/stock/lookup?code=" + data.pending.code);
  expect(pendingAvailability).toEqual({ code: data.pending.code, name: data.pending.name,
    unit: zLookupStockAvailabilityResponse.parse(pendingAvailability).unit, available: null });
  await lookUp(data.zero.code);
  await expect(page.getByText("0", { exact: true })).toBeVisible();
  expect(zLookupStockAvailabilityResponse.parse(await read(page, "/api/v1/stock/lookup?code=" + data.zero.code)).available).toBe("0");
  await expect(page.getByText(data.zero.id, { exact: true })).toHaveCount(0);
  await capture(page, "13-restricted-availability-mobile", 390, 844);
  for (const route of [balances + "/" + data.zero.id, movements, receive]) {
    await page.goto(route);
    await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  }
  for (const path of ["/api/v1/stock/balances", "/api/v1/stock/movements", "/api/v1/suppliers", batches]) {
    expect((await page.request.get(path)).status(), path).toBe(403);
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
  const receiptRequests: typeof approvalRequests = [];
  await page.route("**" + receipts, async (route) => {
    receiptRequests.push({ key: route.request().headers()["idempotency-key"], body: route.request().postData() });
    if (receiptRequests.length === 2) {
      const reply = await route.fetch();
      expect(reply.status()).toBe(201);
    }
    await route.abort();
  });
  await page.getByRole("button", { name: "Post receipt", exact: true }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Post receipt", exact: true })).toBeDisabled();
  await page.getByRole("button", { name: "Check operation status" }).click();
  await expect(page.getByText("The operation has no visible committed result yet. Its outcome is still unknown.")).toBeVisible();
  expect(receiptRequests).toHaveLength(1);
  await page.getByRole("button", { name: "Retry same request" }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  expect(receiptRequests).toEqual([receiptRequests[0], receiptRequests[0]]);
  const { key } = receiptRequests[0];
  await capture(page, "14-uncertain-receipt-tablet", 768, 980);
  await page.getByRole("main").getByRole("link", { name: "Stock balances", exact: true }).click();
  await expect(page.getByRole("button", { name: "Copy operation reference" })).toBeVisible();
  await expect(page.getByText(key)).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole("button", { name: "Copy operation reference" })).toBeVisible();
  await expect(page.getByText(key)).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Retry same request" })).toHaveCount(0);
  const reminder = await page.evaluate((id) => Object.keys(sessionStorage)
    .filter((name) => name.startsWith("ims-pending-business-operation:"))
    .map((name) => JSON.parse(sessionStorage.getItem(name)!)).find((value) => value.id === id), key);
  expect(reminder).toEqual({ id: key, action: "PostStockReceipt", userId: expect.any(String) });

  await switchUser(page, "ims-e2e-viewer");
  await expect(page.getByText("Outcome unknown")).toHaveCount(0);
  expect((await page.request.get("/api/v1/operations/" + key)).status()).toBe(404);
  await switchUser(page, "ims-e2e-reviewer");
  await page.goto(receive);
  await expect(page.getByRole("button", { name: "Copy operation reference" })).toBeVisible();
  await expect(page.getByText(key)).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Retry same request" })).toHaveCount(0);
  await page.getByRole("button", { name: "Check operation status" }).click();
  await expect(page.getByText("Committed receipt found", { exact: true })).toBeVisible();
  expect(receiptRequests).toHaveLength(2);
  await page.getByRole("link", { name: "View posting" }).click();
  await expect(page.getByRole("table", { name: "Posting movements" }).getByRole("row")).toHaveCount(2);
  await expect(page.getByRole("table", { name: "Posting movements" })).toContainText("+2.250");
  await page.goto(balances + "/" + data.zero.id);
  await expect(page.getByText("2.250", { exact: true })).toHaveCount(2);
});
