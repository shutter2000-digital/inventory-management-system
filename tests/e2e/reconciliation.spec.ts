import { randomBytes, randomUUID } from "node:crypto";
import { mkdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";
import type { MaterialDto } from "../../frontend/src/lib/api/generated/types.gen";
import {
  zGetStockAdjustmentResponse, zGetStockBalanceResponse, zGetStockCountResponse, zGetStockPostingResponse,
  zListStockMovementsResponse,
} from "../../frontend/src/lib/api/generated/zod.gen";
import { activateFixture, materialSet, pickMaterial, postCommand, read, reservations, signIn, switchUser, write } from "./fixtures/job-stock-workflows";

const api = "/api/v1/stock";
const counts = api + "/counts";
const adjustments = api + "/adjustments";
const countsScreen = "/app/reconciliation/counts";
const adjustmentsScreen = "/app/reconciliation/adjustments";
const tag = process.env.IMS_E2E_RECONCILIATION_TAG ?? randomBytes(3).toString("hex").toUpperCase();
if (!/^[0-9A-F]{6}$/.test(tag)) throw new Error("IMS_E2E_RECONCILIATION_TAG must be six uppercase hexadecimal characters.");
const operator = "ims-e2e-recon-operator";
const reviewer = "ims-e2e-recon-reviewer";
const dualRoleOperator = "ims-e2e-recon-dual";

const countRecord = async (page: Page, id: string) => zGetStockCountResponse.parse(await read(page, counts + "/" + id));
const adjustmentRecord = async (page: Page, id: string) => zGetStockAdjustmentResponse.parse(await read(page, adjustments + "/" + id));
const canonical = (quantity: string) => quantity.includes(".") ? quantity.replace(/0+$/, "").replace(/\.$/, "") : quantity;

async function fixture(page: Page, scenario: string, quantity: string, precision: 0 | 2 = 0) {
  const [material] = await materialSet(page, tag + "RC" + scenario,
    [{ name: "Synthetic reconciliation " + scenario + " " + tag, quantity, precision }], reviewer);
  return material;
}

async function expectBalance(page: Page, item: MaterialDto, onHand: string, reserved: string, available: string) {
  const balance = zGetStockBalanceResponse.parse(await read(page, api + "/balances/" + item.id));
  expect([balance.onHand, balance.reserved, balance.available].map(canonical)).toEqual([onHand, reserved, available]);
  return balance;
}

async function expectMovements(page: Page, item: MaterialDto, total: number) {
  const history = zListStockMovementsResponse.parse(await read(page, api + "/movements?materialId=" + item.id));
  expect(history.totalCount).toBe(total);
}

async function expectAdjustmentMovement(page: Page, postingId: string | null, amount: string) {
  expect(postingId).toBeTruthy();
  const posting = zGetStockPostingResponse.parse(await read(page, api + "/postings/" + postingId));
  expect(posting.movements).toHaveLength(1);
  expect(posting.movements[0].kind).toBe("adjustment");
  expect(canonical(posting.movements[0].quantityDelta)).toBe(amount);
}

async function expectDialogFits(page: Page) {
  const dialog = page.getByRole("alertdialog");
  await expect.poll(() => dialog.evaluate((box) => box.scrollWidth <= box.clientWidth && box.clientHeight <= window.innerHeight)).toBe(true);
}

function maximumLengthEvidence(prefix: string) {
  return (prefix + "\n" + "evidence".repeat(125)).slice(0, 1000);
}

async function capture(page: Page, name: string, width: number, height: number) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  const dialog = page.getByRole("alertdialog");
  const confirming = await dialog.isVisible();
  if (confirming) await expect.poll(async () => Math.ceil((await dialog.boundingBox())!.width)).toBeLessThan(width);
  await page.evaluate(() => window.scrollTo(0, 0));
  const directory = join(test.info().config.rootDir, "test-results", "ims-031-visual");
  await mkdir(directory, { recursive: true });
  await page.screenshot({ path: join(directory, name + ".png"), fullPage: !confirming, animations: "disabled" });
}

async function keys(scenario: string, values: Record<string, string>) {
  const directory = process.env.IMS_E2E_RECONCILIATION_EVIDENCE_DIR;
  if (!directory) return;
  await mkdir(directory, { recursive: true });
  await writeFile(join(directory, scenario + "-keys.json"), JSON.stringify(values) + "\n");
}

function afterPost(page: Page, path: string) {
  return page.waitForResponse((response) => new URL(response.url()).pathname === path && response.request().method() === "POST");
}

async function record(page: Page, item: MaterialDto, quantity: string, options: { visual?: boolean; notes?: string } = {}) {
  await page.goto(countsScreen);
  await page.getByRole("link", { name: "New count" }).click();
  await pickMaterial(page, "Material", item);
  await page.getByRole("button", { name: "Begin physical count" }).click();
  await page.getByRole("textbox", { name: "Counted stock" }).fill(quantity);
  await page.getByRole("textbox", { name: "Observation notes" }).fill(options.notes ?? "Verified synthetic physical stock.");
  if (options.visual) await capture(page, "01-count-observation", 1280, 900);
  await page.getByRole("button", { name: "Review count", exact: true }).click();
  const reply = afterPost(page, counts);
  await page.getByRole("alertdialog").getByRole("button", { name: "Record count", exact: true }).click();
  const response = await reply;
  expect(response.status()).toBe(201);
  const count = zGetStockCountResponse.parse(await response.json());
  await expect(page).toHaveURL(new RegExp(countsScreen + "/" + count.id + "$"));
  await expect(page.getByRole("heading", { name: "Recorded observation" })).toBeVisible();
  await expect(page.getByText("The observation was recorded. On-hand stock and reservations were unchanged.")).toBeVisible();
  return count;
}

async function request(page: Page, reason = "Synthetic discrepancy reviewed against the physical count.") {
  await page.getByRole("link", { name: "Request adjustment", exact: true }).click();
  await page.getByRole("textbox", { name: "Request reason" }).fill(reason);
  await page.getByRole("button", { name: "Review request", exact: true }).click();
  await expectDialogFits(page);
  const reply = afterPost(page, adjustments);
  await page.getByRole("alertdialog").getByRole("button", { name: "Submit request", exact: true }).click();
  const response = await reply;
  expect(response.status()).toBe(201);
  const adjustment = zGetStockAdjustmentResponse.parse(await response.json());
  expect(adjustment.status).toBe("pending");
  await expect(page).toHaveURL(new RegExp(adjustmentsScreen + "/" + adjustment.id + "$"));
  await expect(page.getByRole("heading", { name: "Recorded observation and request" })).toBeVisible();
  return adjustment;
}

async function review(page: Page, decision: "Approve" | "Reject", reason: string) {
  await page.getByRole("textbox", { name: "Decision reason" }).fill(reason);
  await page.getByRole("button", { name: decision + " adjustment", exact: true }).click();
  const dialog = page.getByRole("alertdialog");
  await expect(dialog.getByRole("button", { name: "Cancel", exact: true })).toBeFocused();
  await expectDialogFits(page);
  return dialog.getByRole("button", { name: decision + " adjustment", exact: true });
}

async function decide(page: Page, id: string, decision: "Approve" | "Reject", reason: string) {
  const button = await review(page, decision, reason);
  const reply = afterPost(page, adjustments + "/" + id + "/" + decision.toLowerCase());
  await button.click();
  return reply;
}

test("records a physical discrepancy and posts one positive adjustment through an independent reviewer", async ({ page }) => {
  test.setTimeout(100_000);
  await signIn(page, dualRoleOperator);
  const item = await fixture(page, "A", "10");
  await expectBalance(page, item, "10", "0", "10");
  const count = await record(page, item, "12", { visual: true });
  expect(count).toMatchObject({ observedQuantity: "12", expectedOnHand: "10", difference: "2" });
  await expect(page.getByRole("definition").filter({ hasText: /^\+2(?:\s|$)/ })).toBeVisible();
  await capture(page, "02-recorded-discrepancy", 820, 1080);
  await expectBalance(page, item, "10", "0", "10");
  await expectMovements(page, item, 1);
  const adjustment = await request(page);
  expect(adjustment).toMatchObject({ countId: count.id, quantityDelta: "2", postingId: null });
  await expect(page.getByText("Independent reviewer required")).toBeVisible();
  for (const action of ["Approve", "Reject"]) await expect(page.getByRole("button", { name: action + " adjustment", exact: true })).toHaveCount(0);
  const self = randomUUID();
  const denied = await postCommand(page, adjustments + "/" + adjustment.id + "/approve",
    { expectedVersion: adjustment.version, reason: "Synthetic self decision must fail." }, self);
  expect(denied.status()).toBe(403);
  expect(await denied.json()).toMatchObject({ code: "approval.selfApproval" });
  await keys("positive", { self });
  await expectBalance(page, item, "10", "0", "10");
  await expectMovements(page, item, 1);
  await switchUser(page, reviewer);
  await page.goto(adjustmentsScreen + "?materialId=" + item.id);
  const queue = page.getByRole("table", { name: "Stock adjustments" });
  await expect(queue.getByText("Awaiting approval")).toBeVisible();
  await capture(page, "03-pending-queue", 1280, 900);
  await queue.getByRole("link", { name: new RegExp(item.code) }).click();
  await review(page, "Approve", "Reviewed both physical stock and evidence.");
  await page.keyboard.press("Escape");
  await expect(page.getByRole("button", { name: "Approve adjustment", exact: true })).toBeFocused();
  // UX-T20. Re-open from the restored trigger and make the independent decision without a pointer.
  await page.keyboard.press("Enter");
  const dialog = page.getByRole("alertdialog");
  await expect(dialog.getByRole("button", { name: "Cancel", exact: true })).toBeFocused();
  const approval = dialog.getByRole("button", { name: "Approve adjustment", exact: true });
  await capture(page, "04-independent-approval-mobile", 390, 844);
  const reply = afterPost(page, adjustments + "/" + adjustment.id + "/approve");
  await page.keyboard.press("Tab");
  await expect(approval).toBeFocused();
  await page.keyboard.press("Enter");
  expect((await reply).status()).toBe(200);
  await expect(page.getByRole("heading", { name: "Recorded decision" })).toBeVisible();
  const posted = await adjustmentRecord(page, adjustment.id);
  expect(posted.status).toBe("posted");
  expect(posted.decidedBy).not.toBe(posted.requestedBy);
  await expectBalance(page, item, "12", "0", "12");
  await expectAdjustmentMovement(page, posted.postingId, "2");
  await expectMovements(page, item, 2);
  expect(await countRecord(page, count.id)).toEqual(count);
  await capture(page, "06-posted-evidence", 820, 1080);
  await page.getByRole("link", { name: "View stock posting and movement" }).click();
  await expect(page.getByRole("heading", { name: "Posting details" })).toBeVisible();
});

test("blocks a deduction below reserved stock and allows approval after an authorized release", async ({ page }) => {
  test.setTimeout(100_000);
  await signIn(page, operator);
  const [item, protectedItem] = await materialSet(page, tag + "RCB", [
    { name: "Synthetic reconciliation B " + tag, quantity: "12", precision: 0 },
    { name: "Synthetic unrelated allocation " + tag, quantity: "3", precision: 0 },
  ], reviewer);
  const jobId = await activateFixture(page, "RECON-B-" + tag, item, "5");
  const otherJob = await activateFixture(page, "RECON-B-OTHER-" + tag, protectedItem, "1");
  const otherReservation = (await reservations(page, otherJob)).reservations;
  await expectBalance(page, item, "12", "5", "7");
  const count = await record(page, item, "4");
  const requestRow = await request(page);
  expect(requestRow.quantityDelta).toBe("-8");
  await expectBalance(page, item, "12", "5", "7");
  await expectMovements(page, item, 1);
  await switchUser(page, reviewer);
  await page.goto(adjustmentsScreen + "/" + requestRow.id);
  const denied = await decide(page, requestRow.id, "Approve", "Reviewed the physical shortage.");
  expect(denied.status()).toBe(409);
  expect(await denied.json()).toMatchObject({ code: "adjustment.reservedConflict" });
  await expect(page.getByText("Reservation conflict", { exact: true })).toBeVisible();
  await capture(page, "05-below-reserved-conflict", 820, 1080);
  await keys("reserved", { conflict: denied.request().headers()["idempotency-key"] });
  expect(await adjustmentRecord(page, requestRow.id)).toMatchObject({ status: "pending", postingId: null });
  await expectMovements(page, item, 1);
  await expectBalance(page, item, "12", "5", "7");

  await switchUser(page, operator);
  await page.goto("/app/jobs/" + jobId + "/reservations");
  await page.getByRole("row", { name: new RegExp(item.code) })
    .filter({ has: page.getByRole("button", { name: "Release", exact: true }) }).getByRole("button", { name: "Release", exact: true }).click();
  await page.getByLabel(/Quantity/).fill("2");
  await page.getByRole("textbox", { name: "Reason", exact: true }).fill("Resolve the synthetic allocation conflict.");
  await page.getByRole("button", { name: "Review release" }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: "Release reservation", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original release result" })).toBeVisible();
  const released = await expectBalance(page, item, "12", "3", "9");
  expect(released.physicalVersion).toBe(count.physicalVersionAtCount);
  await switchUser(page, reviewer);
  await page.goto(adjustmentsScreen + "/" + requestRow.id);
  expect((await decide(page, requestRow.id, "Approve", "Verified the authorized release and physical count.")).status()).toBe(200);
  await expect(page.getByRole("heading", { name: "Recorded decision" })).toBeVisible();
  await expectBalance(page, item, "4", "3", "1");
  await expectAdjustmentMovement(page, (await adjustmentRecord(page, requestRow.id)).postingId, "-8");
  expect(await countRecord(page, count.id)).toEqual(count);
  await switchUser(page, operator);
  await expectBalance(page, protectedItem, "3", "1", "2");
  expect((await reservations(page, otherJob)).reservations).toEqual(otherReservation);
});

test("requires a fresh observation after offsetting movements and independently rejects the stale request", async ({ page }) => {
  test.setTimeout(100_000);
  await signIn(page, operator);
  const item = await fixture(page, "C", "6");
  const count = await record(page, item, "5");
  const requestRow = await request(page);
  await write(page, api + "/receipts", { deliveryReference: "RECON-C-" + tag, notes: "Synthetic verified unlinked delivery.",
    lines: [{ materialId: item.id, quantity: "1" }] });
  const afterReceipt = await expectBalance(page, item, "7", "0", "7");
  await write(page, api + "/issues", { lines: [{ kind: "unreservedNonJob", materialId: item.id,
    purpose: "Synthetic workshop maintenance.", quantity: "1", expectedStockVersion: afterReceipt.version }] });
  const offset = await expectBalance(page, item, "6", "0", "6");
  expect(offset.physicalVersion).not.toBe(count.physicalVersionAtCount);
  await switchUser(page, reviewer);
  await page.goto(adjustmentsScreen + "/" + requestRow.id);
  const stale = await decide(page, requestRow.id, "Approve", "Attempted to review the original observation.");
  expect(stale.status()).toBe(409);
  expect(await stale.json()).toMatchObject({ code: "count.stale" });
  await keys("stale", { stale: stale.request().headers()["idempotency-key"] });
  await expect(page.getByText(/Perform a fresh physical count/)).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve adjustment", exact: true })).toBeDisabled();
  expect((await decide(page, requestRow.id, "Reject", "Physical stock changed after the observation.")).status()).toBe(200);
  await expect(page.getByRole("heading", { name: "Recorded decision" })).toBeVisible();
  expect(await adjustmentRecord(page, requestRow.id)).toMatchObject({ status: "rejected", postingId: null });
  await expectMovements(page, item, 3);
  await expectBalance(page, item, "6", "0", "6");
  expect(await countRecord(page, count.id)).toEqual(count);
  await capture(page, "07-rejected-stale-request", 390, 844);
});

test("records both matching stock and a genuine zero observation as evidence only", async ({ page }) => {
  test.setTimeout(75_000);
  await signIn(page, operator);
  const item = await fixture(page, "D", "4");
  const matched = await record(page, item, "4");
  expect(matched).toMatchObject({ observedQuantity: "4", expectedOnHand: "4", difference: "0" });
  await expect(page.getByRole("link", { name: "Request adjustment" })).toHaveCount(0);
  await page.setViewportSize({ width: 390, height: 844 });
  const notes = maximumLengthEvidence("Verified synthetic zero observation.");
  const zero = await record(page, item, "0", { notes });
  expect(zero).toMatchObject({ observedQuantity: "0", expectedOnHand: "4", difference: "-4", notes });
  const evidence = page.getByRole("definition").filter({ hasText: "Verified synthetic zero observation." });
  await expect(evidence).toBeVisible();
  expect(await evidence.textContent()).toBe(notes);
  expect(await evidence.evaluate((box) => box.scrollWidth <= box.clientWidth)).toBe(true);
  await expectBalance(page, item, "4", "0", "4");
  await expectMovements(page, item, 1);
});

test("replays an exact decimal approval after a lost committed response without posting twice", async ({ page }) => {
  test.setTimeout(100_000);
  await signIn(page, operator);
  const item = await fixture(page, "E", "10.50", 2);
  const jobId = await activateFixture(page, "RECON-E-" + tag, item, "2.00");
  const initial = await reservations(page, jobId);
  await expectBalance(page, item, "10.5", "2", "8.5");
  const count = await record(page, item, "9.75");
  await page.setViewportSize({ width: 390, height: 844 });
  const requestReason = maximumLengthEvidence("Synthetic length discrepancy reviewed.");
  const requestRow = await request(page, requestReason);
  expect(requestRow).toMatchObject({ quantityDelta: "-0.75", reason: requestReason });
  await switchUser(page, reviewer);
  await page.goto(adjustmentsScreen + "/" + requestRow.id);
  const path = adjustments + "/" + requestRow.id + "/approve";
  const attempts: { key: string; body: string | null }[] = [];
  await page.route("**" + path, async (route) => {
    const sent = route.request();
    attempts.push({ key: sent.headers()["idempotency-key"], body: sent.postData() });
    const reply = await route.fetch();
    expect(reply.status()).toBe(200);
    if (attempts.length === 1) await route.abort();
    else {
      expect(reply.headers()["idempotency-replayed"]).toBe("true");
      await route.fulfill({ response: reply });
    }
  });
  const decisionReason = maximumLengthEvidence("Verified the measured decimal count.");
  await (await review(page, "Approve", decisionReason)).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  const key = attempts[0].key;
  const operation = await read(page, "/api/v1/operations/" + key);
  expect(operation).toMatchObject({ operationId: key, operation: "ApproveStockAdjustment", status: "committed",
    resultReferences: expect.arrayContaining([{ type: "adjustment_request", id: requestRow.id }]) });
  await expect(page.getByRole("button", { name: "Copy operation reference" })).toBeVisible();
  await page.getByRole("button", { name: "Retry same request" }).click();
  await expect(page.getByText("Original adjustment result confirmed")).toBeVisible();
  expect(attempts).toHaveLength(2);
  expect(attempts[1]).toEqual(attempts[0]);
  const changed = await postCommand(page, path, { expectedVersion: requestRow.version, reason: "Changed reason." }, key);
  expect(changed.status()).toBe(409);
  expect(await changed.json()).toMatchObject({ code: "operation.keyConflict" });
  await keys("decimal", { replay: key });
  await expectBalance(page, item, "9.75", "2", "7.75");
  await expectMovements(page, item, 2);
  const posted = await adjustmentRecord(page, requestRow.id);
  expect(posted.decisionReason).toBe(decisionReason);
  await expectAdjustmentMovement(page, posted.postingId, "-0.75");
  expect(await countRecord(page, count.id)).toEqual(count);
  await switchUser(page, operator);
  expect((await reservations(page, jobId)).reservations).toEqual(initial.reservations);
  expect((await page.request.get("/api/v1/operations/" + key)).status()).toBe(404);
});
