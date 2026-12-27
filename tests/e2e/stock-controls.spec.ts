import { randomBytes, randomUUID } from "node:crypto";
import { mkdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";
import {
  zApproveInStockWriteOffRequestResponse, zApprovePostIssueWasteRequestResponse,
  zCreateInStockWriteOffRequestResponse, zCreatePostIssueWasteRequestResponse, zGetInStockWriteOffRequestResponse,
  zGetIssueDispositionsResponse, zGetJobReadinessResponse, zGetPostIssueWasteRequestResponse,
  zGetPostIssueWasteSourceContextResponse, zGetStockBalanceResponse, zPostStockIssueResponse, zPostStockReceiptResponse,
  zListInStockWriteOffRequestsResponse, zListPostIssueWasteRequestsResponse, zRejectInStockWriteOffRequestResponse,
} from "../../frontend/src/lib/api/generated/zod.gen";
import { dispositionsPath, movementPath, postingPath } from "../../frontend/src/lib/navigation/inventory-paths";
import { postIssueWastePath, receiptCorrectionsPath, wasteRequestPath, writeOffPath, writeOffsPath } from "../../frontend/src/lib/navigation/reconciliation-paths";
import { jobPath } from "../../frontend/src/lib/navigation/job-paths";
import { activateFixture, expectStock, materialSet, postCommand, read, reservations, signIn, switchUser, write } from "./fixtures/job-stock-workflows";

const tag = process.env.IMS_E2E_STOCK_CONTROL_TAG ?? randomBytes(3).toString("hex").toUpperCase();
if (!/^[0-9A-F]{6}$/.test(tag)) throw new Error("Use a six-character stock control fixture tag.");
const operator = "ims-e2e-ctl-operator";
const reviewer = "ims-e2e-ctl-director";
const stock = "/api/v1/stock";
const writeOffs = stock + "/write-off-requests";
const waste = stock + "/post-issue-waste-requests";
const inspection = { kind: "inspection", reference: "PRIVATE-IMS022-" + tag };
const decisionReason = "Independently verified the recorded inspection.";

async function retainKeys(scenario: string, keys: Record<string, string>) {
  const folder = process.env.IMS_E2E_STOCK_CONTROL_EVIDENCE_DIR;
  if (!folder) return;
  await mkdir(folder, { recursive: true });
  await writeFile(join(folder, scenario + "-keys.json"), JSON.stringify(keys) + "\n");
}

async function requireBody(response: Awaited<ReturnType<typeof postCommand>>, status: number) {
  expect(response.status()).toBe(status);
  return response.json();
}

function approval(reviewed: { summary: { version: string }; reviewToken: string | null }) {
  expect(reviewed.reviewToken).toBeTruthy();
  return { expectedVersion: reviewed.summary.version, reviewToken: reviewed.reviewToken, reason: decisionReason };
}

test("posts one independent write-off and preserves a separate job reservation", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const [item] = await materialSet(page, tag + "WOF",
    [{ name: "Synthetic damaged workshop stock " + tag, quantity: "8", precision: 0 }], reviewer);
  const job = await activateFixture(page, "WRITE-OFF-" + tag, item, "2");
  const before = await expectStock(page, item, "8", "2", "6");
  const originalAllocation = (await reservations(page, job)).reservations;
  const payload = {
    materialId: item.id, expectedStockVersion: before.version, expectedPhysicalVersion: before.physicalVersion,
    inspectionNote: "Synthetic damaged stock was identified and segregated.", reason: "Verified workshop damage.",
    evidence: inspection,
  };
  const oversized = zCreateInStockWriteOffRequestResponse.parse(await write(page, writeOffs, { ...payload, quantity: "7" }));
  const allowed = zCreateInStockWriteOffRequestResponse.parse(await write(page, writeOffs, { ...payload, quantity: "1" }));
  expect(allowed.summary.status).toBe("pending");
  const own = zListInStockWriteOffRequestsResponse.parse(await read(page, writeOffs + "?scope=mine&status=pending"));
  expect(own.items.map((row) => row.id)).toContain(allowed.summary.id);
  await expectStock(page, item, "8", "2", "6");

  await switchUser(page, reviewer);
  const rejectedPath = writeOffs + "/" + oversized.summary.id;
  const reviewedOversized = zGetInStockWriteOffRequestResponse.parse(await read(page, rejectedPath));
  const unsafe = randomUUID();
  const denied = await postCommand(page, rejectedPath + "/approve", approval(reviewedOversized), unsafe);
  expect(await requireBody(denied, 409)).toMatchObject({ code: "stock.insufficientAvailable" });
  const rejection = await postCommand(page, rejectedPath + "/reject",
    { expectedVersion: reviewedOversized.summary.version, reason: "Requested quantity is above the available stock." });
  expect(zRejectInStockWriteOffRequestResponse.parse(await requireBody(rejection, 200)).summary.status).toBe("rejected");
  await expectStock(page, item, "8", "2", "6");

  const path = writeOffs + "/" + allowed.summary.id;
  const body = approval(zGetInStockWriteOffRequestResponse.parse(await read(page, path)));
  const replay = randomUUID();
  const committed = zApproveInStockWriteOffRequestResponse.parse(
    await requireBody(await postCommand(page, path + "/approve", body, replay), 200));
  const repeat = await postCommand(page, path + "/approve", body, replay);
  expect(repeat.headers()["idempotency-replayed"]).toBe("true");
  expect(await requireBody(repeat, 200)).toEqual(committed);
  expect(committed.effect).toMatchObject({ quantityDelta: "-1", onHand: "7", reserved: "2", available: "5" });
  const result = await expectStock(page, item, "7", "2", "5");
  expect(BigInt(result.physicalVersion)).toBe(BigInt(before.physicalVersion) + 1n);
  await page.goto(postingPath(committed.effect!.postingId));
  await expect(page.getByRole("heading", { name: "Posting details" })).toBeVisible();
  await expect(page.getByText("In-stock write-off", { exact: true }).first()).toBeVisible();
  await expect(page.getByText(inspection.reference, { exact: true })).toHaveCount(0);
  expect((await reservations(page, job)).reservations).toEqual(originalAllocation);
  await retainKeys("write-off", { unsafe, replay });
});

test("records source-linked waste, reduces return capacity and displays the settlement blocker", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const [item] = await materialSet(page, tag + "WST",
    [{ name: "Synthetic job waste source " + tag, quantity: "0", precision: 0 }], reviewer);
  await write(page, stock + "/receipts", {
    deliveryReference: "IMS022-" + tag, notes: "Synthetic verified delivery.", lines: [{ materialId: item.id, quantity: "10" }],
  });
  await expectStock(page, item, "10", "0", "10");
  const job = await activateFixture(page, "WASTE-" + tag, item, "3");
  await expectStock(page, item, "10", "3", "7");
  const jobContext = await reservations(page, job);
  const allocation = jobContext.reservations.items[0];
  const issued = zPostStockIssueResponse.parse(await write(page, stock + "/issues", {
    lines: [{ kind: "reserved", materialId: item.id, quantity: "3", jobId: job,
      expectedJobVersion: jobContext.version, expectedApprovedRevision: jobContext.currentApprovedRevision,
      requirementId: allocation.requirementId, allocations: [{ reservationId: allocation.id,
        quantity: "3", expectedReservationVersion: allocation.version }] }],
  }));
  await expectStock(page, item, "7", "0", "7");
  const issue = issued.movementIds[0];
  const returnBody = (quantity: string) => ({ lines: [{ issueMovementId: issue, quantity, reason: "Synthetic reusable remnant." }] });
  await write(page, stock + "/returns", returnBody("1"));
  const before = await expectStock(page, item, "8", "0", "8");
  const context = zGetPostIssueWasteSourceContextResponse.parse(await read(page, waste + "/contexts/" + issue));
  expect(context.capacity.remainingDispositionCapacity).toBe("2");
  const request = zCreatePostIssueWasteRequestResponse.parse(await write(page, waste, {
    issueMovementId: issue, quantity: "1", expectedSourceToken: context.sourceToken, expectedJobVersion: context.jobVersion,
    verificationNote: "One synthetic piece could no longer be used after issue.", reason: "Verified physical waste.", evidence: inspection,
  }));

  await switchUser(page, reviewer);
  const queue = zListPostIssueWasteRequestsResponse.parse(await read(page, waste + "?scope=review&status=pending"));
  expect(queue.items.map((row) => row.id)).toContain(request.summary.id);
  const path = waste + "/" + request.summary.id;
  const body = approval(zGetPostIssueWasteRequestResponse.parse(await read(page, path)));
  const replay = randomUUID();
  const committed = zApprovePostIssueWasteRequestResponse.parse(
    await requireBody(await postCommand(page, path + "/approve", body, replay), 200));
  expect(committed.effect?.capacity).toMatchObject({
    issuedQuantity: "3", effectiveReturnedQuantity: "1", effectivePostIssueWasteQuantity: "1", remainingDispositionCapacity: "1",
  });
  expect(await requireBody(await postCommand(page, path + "/approve", body, replay), 200)).toEqual(committed);
  const after = zGetStockBalanceResponse.parse(await read(page, stock + "/balances/" + item.id));
  expect(after).toMatchObject({ onHand: "8", reserved: "0", available: "8", version: before.version, physicalVersion: before.physicalVersion });

  await switchUser(page, operator);
  const tooMany = randomUUID();
  const denied = await postCommand(page, stock + "/returns", returnBody("2"), tooMany);
  expect(await requireBody(denied, 409)).toMatchObject({ code: "stock.dispositionCapacity" });
  const history = zGetIssueDispositionsResponse.parse(await read(page, stock + "/issues/" + issue + "/dispositions"));
  expect(history.dispositions.items).toEqual(expect.arrayContaining([
    expect.objectContaining({ kind: "post_issue_waste", reason: null, returnMovementId: null, quantity: "1" }),
  ]));
  await page.goto(dispositionsPath(issue));
  await expect(page.getByRole("table", { name: "Recorded dispositions" }).getByText("Post-issue waste")).toBeVisible();
  await expect(page.getByText(inspection.reference, { exact: true })).toHaveCount(0);

  const readiness = zGetJobReadinessResponse.parse(await read(page, "/api/v1/jobs/" + job + "/readiness"));
  expect(readiness).toMatchObject({ completionBlocker: "job.wasteSettlementRequired", canComplete: false, canCancel: false });
  expect(readiness.requirements[0]).toMatchObject({ effectiveNetIssued: "2", effectivePostIssueWaste: "1", nonWasteNetIssued: "1" });
  await page.goto(jobPath(job));
  await expect(page.getByText("Recorded waste requires an authorized settlement before the job can be completed or cancelled.")).toBeVisible();
  await retainKeys("waste", { tooMany, replay });
});

async function requestWriteOffFromScreen(page: Page, materialCode: string, quantity: string) {
  await page.goto(writeOffsPath);
  await page.getByRole("link", { name: "New write-off request" }).click();
  await page.getByRole("button", { name: "Material", exact: true }).click();
  await page.getByLabel("Search materials").fill(materialCode);
  await page.getByRole("list", { name: "Available options" }).getByRole("button", { name: new RegExp(materialCode) }).click();
  await page.getByRole("textbox", { name: /Damaged quantity/ }).fill(quantity);
  await page.getByLabel("Inspection reference").fill(inspection.reference);
  await page.getByLabel("Inspection note").fill("Damaged pieces isolated from usable inventory.");
  await page.getByLabel("Request reason").fill("Verified synthetic workshop damage.");
  await page.getByRole("button", { name: "Review write-off request" }).click();
  const reply = page.waitForResponse((response) => new URL(response.url()).pathname === writeOffs && response.request().method() === "POST");
  await page.getByRole("alertdialog").getByRole("button", { name: "Submit request" }).click();
  const response = await reply;
  expect(response.status()).toBe(201);
  const request = zCreateInStockWriteOffRequestResponse.parse(await response.json());
  await expect(page.getByRole("heading", { name: "Write-off evidence" })).toBeVisible();
  return request;
}

test("submits and independently approves an in-stock write-off through the staff screens", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const [item] = await materialSet(page, tag + "UIW",
    [{ name: "Synthetic staff-screen workshop damage " + tag, quantity: "8", precision: 0 }], reviewer);
  const requested = await requestWriteOffFromScreen(page, item.code, "1");
  await expect(page.getByRole("button", { name: "Approve write-off" })).toHaveCount(0);
  await expectStock(page, item, "8", "0", "8");

  await switchUser(page, "ims-e2e-manager");
  await page.goto(writeOffPath(requested.summary.id));
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await expect(page.getByText(inspection.reference, { exact: true })).toHaveCount(0);

  await switchUser(page, reviewer);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(writeOffsPath);
  await page.getByRole("link", { name: new RegExp(item.code) }).click();
  await expect(page.getByText(inspection.reference, { exact: true })).toBeVisible();
  await page.getByLabel("Decision reason").fill(decisionReason);
  await page.getByRole("button", { name: "Approve write-off", exact: true }).click();
  const dialog = page.getByRole("alertdialog");
  await expect(dialog.getByRole("button", { name: "Cancel" })).toBeFocused();
  await dialog.getByRole("button", { name: "Confirm approval" }).click();
  await expect(page.getByText("Approved and posted", { exact: true })).toBeVisible();
  await expectStock(page, item, "7", "0", "7");
  await page.getByRole("link", { name: "View stock posting" }).click();
  await expect(page.getByRole("heading", { name: "Posting details" })).toBeVisible();
  await expect(page.getByText(inspection.reference, { exact: true })).toHaveCount(0);
});

test("shows stale inspection evidence and allows rejection without another deduction", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const [item] = await materialSet(page, tag + "UIS",
    [{ name: "Synthetic stale write-off inspection " + tag, quantity: "8", precision: 0 }], reviewer);
  const requested = await requestWriteOffFromScreen(page, item.code, "1");
  await write(page, stock + "/receipts", {
    deliveryReference: "WRITEOFF-UI-" + tag, notes: "Synthetic verified delivery after the inspection.", lines: [{ materialId: item.id, quantity: "2" }],
  });
  const before = await expectStock(page, item, "10", "0", "10");

  await switchUser(page, reviewer);
  await page.goto(writeOffPath(requested.summary.id));
  await expect(page.getByText("Approval blocked", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve write-off" })).toBeDisabled();
  await page.getByLabel("Decision reason").fill("The position changed after the recorded inspection.");
  await page.getByRole("button", { name: "Reject request", exact: true }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: "Confirm rejection" }).click();
  await expect(page.getByText("Stock unchanged", { exact: true })).toBeVisible();
  const after = await expectStock(page, item, "10", "0", "10");
  expect(after.physicalVersion).toBe(before.physicalVersion);
  await switchUser(page, operator);
  await page.goto(writeOffPath(requested.summary.id));
  await page.getByRole("link", { name: "New request after fresh inspection" }).click();
  await expect(page.getByText("This request supersedes an earlier rejected request.")).toBeVisible();
});

async function requestWasteFromScreen(page: Page, issueId: string, checkCapacity = false) {
  await page.goto(dispositionsPath(issueId));
  await page.getByRole("link", { name: "Request post-issue waste" }).click();
  await expect(page.getByRole("heading", { name: "New post-issue waste request" })).toBeVisible();
  const quantity = page.getByRole("textbox", { name: /Waste quantity/ });
  await quantity.fill(checkCapacity ? "3" : "1");
  await page.getByLabel("Inspection reference").fill(inspection.reference);
  await page.getByLabel("Verification note").fill("One issued piece could no longer be used on the synthetic job.");
  await page.getByLabel("Request reason").fill("Verified workshop waste after issue.");
  const review = page.getByRole("button", { name: "Review waste request" });
  if (checkCapacity) {
    await review.click();
    await expect(page.getByText("Quantity exceeds the original issue's remaining disposition capacity.")).toBeVisible();
    await quantity.fill("1");
  }
  await review.click();
  const reply = page.waitForResponse((response) => new URL(response.url()).pathname === waste && response.request().method() === "POST");
  await page.getByRole("alertdialog").getByRole("button", { name: "Submit request" }).click();
  const response = await reply;
  expect(response.status()).toBe(201);
  const request = zCreatePostIssueWasteRequestResponse.parse(await response.json());
  await expect(page.getByRole("heading", { name: "Post-issue waste evidence" })).toBeVisible();
  return request;
}

test("reviews original job issue waste on mobile and rejects a stale second request", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const [item] = await materialSet(page, tag + "UIJ",
    [{ name: "Synthetic source for staff waste request " + tag, quantity: "8", precision: 0 }], reviewer);
  const job = await activateFixture(page, "WASTE-UI-" + tag, item, "3");
  const jobContext = await reservations(page, job);
  const allocation = jobContext.reservations.items[0];
  const issued = zPostStockIssueResponse.parse(await write(page, stock + "/issues", {
    lines: [{ kind: "reserved", materialId: item.id, quantity: "3", jobId: job,
      expectedJobVersion: jobContext.version, expectedApprovedRevision: jobContext.currentApprovedRevision,
      requirementId: allocation.requirementId, allocations: [{ reservationId: allocation.id,
        quantity: "3", expectedReservationVersion: allocation.version }] }],
  }));
  const issue = issued.movementIds[0];
  await write(page, stock + "/returns", { lines: [{ issueMovementId: issue, quantity: "1", reason: "Reusable remnant." }] });
  const before = await expectStock(page, item, "6", "0", "6");
  const pending = await requestWasteFromScreen(page, issue, true);
  const stale = await requestWasteFromScreen(page, issue);
  await expect(page.getByRole("button", { name: "Approve waste" })).toHaveCount(0);

  await switchUser(page, "ims-e2e-manager");
  await page.goto(wasteRequestPath(pending.summary.id));
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();

  await switchUser(page, reviewer);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(postIssueWastePath);
  const queue = page.getByRole("table", { name: "Post-issue waste requests" });
  await expect(queue.getByText("WASTE-UI-" + tag, { exact: true })).toHaveCount(2);
  await page.goto(wasteRequestPath(pending.summary.id));
  await expect(page.getByRole("link", { name: "View original issue and dispositions" })).toHaveAttribute("href", dispositionsPath(issue));
  await expect(page.getByText(inspection.reference, { exact: true })).toBeVisible();
  await page.getByLabel("Decision reason").fill(decisionReason);
  await page.getByRole("button", { name: "Approve waste" }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: "Confirm approval" }).click();
  await expect(page.getByText("Approved and posted", { exact: true })).toBeVisible();
  await expect(page.getByText("Physical stock unchanged")).toBeVisible();
  const approved = zGetPostIssueWasteRequestResponse.parse(await read(page, waste + "/" + pending.summary.id));
  expect(approved.effect?.capacity.remainingDispositionCapacity).toBe("1");
  const after = await expectStock(page, item, "6", "0", "6");
  expect(after.physicalVersion).toBe(before.physicalVersion);

  await page.goto(wasteRequestPath(stale.summary.id));
  await expect(page.getByText("Approval blocked", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve waste" })).toBeDisabled();
  await page.getByLabel("Decision reason").fill("Another approval changed the reviewed disposition capacity.");
  await page.getByRole("button", { name: "Reject request" }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: "Confirm rejection" }).click();
  await expect(page.getByText("Rejected", { exact: true })).toBeVisible();
  const rejected = zGetPostIssueWasteRequestResponse.parse(await read(page, waste + "/" + stale.summary.id));
  expect(rejected.effect).toBeNull();

  await switchUser(page, operator);
  await page.goto(wasteRequestPath(stale.summary.id));
  await page.getByRole("link", { name: "New request after fresh verification" }).click();
  await expect(page.getByText("This request supersedes an earlier rejected request.")).toBeVisible();
});

test("submits receipt corrections and independently decides them without changing the original receipt", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const [item] = await materialSet(page, tag + "C1",
    [{ name: "Synthetic receipt correction " + tag, quantity: "0", precision: 0 }], reviewer);
  const receipt = zPostStockReceiptResponse.parse(await write(page, stock + "/receipts", {
    deliveryReference: "C1-" + tag, notes: "Synthetic verified delivery.", lines: [{ materialId: item.id, quantity: "8" }],
  }));
  const original = receipt.movementIds[0];
  const privateEvidence = "PRIVATE-C1-" + tag;

  async function submit(quantity: string, testLimit = false) {
    await page.goto(movementPath(original));
    await page.getByRole("link", { name: "Request receipt correction" }).click();
    await expect(page.getByRole("heading", { name: "New receipt correction" })).toBeVisible();
    const field = page.getByRole("textbox", { name: /Correction quantity/ });
    await field.fill(testLimit ? "9" : quantity);
    await page.getByRole("textbox", { name: "Delivery evidence reference" }).fill(privateEvidence);
    await page.getByRole("textbox", { name: "Physical reconciliation reference" }).fill("COUNT-C1-" + tag);
    await page.getByRole("textbox", { name: "Request reason" }).fill("Verified receipt overstatement.");
    const review = page.getByRole("button", { name: "Review receipt correction" });
    if (testLimit) {
      await review.click();
      await expect(page.getByText("The correction exceeds the remaining uncorrected receipt quantity.")).toBeVisible();
      await field.fill(quantity);
    }
    await review.click();
    await page.getByRole("button", { name: "Submit request" }).click();
    await expect(page.getByRole("heading", { name: "Receipt correction evidence" })).toBeVisible();
    await expect(page.getByText("Awaiting approval", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Approve receipt correction" })).toHaveCount(0);
    return new URL(page.url()).pathname;
  }

  const first = await submit("2", true);
  const second = await submit("1");
  await expectStock(page, item, "8", "0", "8");
  await page.goto(receiptCorrectionsPath);
  await expect(page.getByRole("table", { name: "Receipt correction requests" }).getByRole("link")).toHaveCount(2);

  await switchUser(page, "ims-e2e-viewer");
  await page.goto(first);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await expect(page.getByText(privateEvidence, { exact: true })).toHaveCount(0);

  await switchUser(page, reviewer);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(receiptCorrectionsPath);
  await expect(page.getByRole("table", { name: "Receipt correction requests" }).getByRole("link")).toHaveCount(2);
  await page.goto(first);
  await expect(page.getByText(privateEvidence, { exact: true })).toBeVisible();
  await page.getByRole("textbox", { name: "Decision reason" }).fill("Verified the original delivery and reconciliation records.");
  await page.getByRole("button", { name: "Approve receipt correction" }).click();
  await page.getByRole("button", { name: "Confirm approval" }).click();
  await expect(page.getByText("Approved and posted", { exact: true })).toBeVisible();
  const corrected = await expectStock(page, item, "6", "0", "6");

  await page.getByRole("link", { name: "View correction movement" }).click();
  await expect(page.getByRole("heading", { name: "Movement details" })).toBeVisible();
  await expect(page.getByText(privateEvidence, { exact: true })).toHaveCount(0);
  const source = await read(page, stock + "/movements/" + original);
  expect(source).toMatchObject({ kind: "receipt", quantityDelta: "8" });

  await page.goto(second);
  await expect(page.getByText("Approval blocked", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve receipt correction" })).toBeDisabled();
  await page.getByRole("textbox", { name: "Decision reason" }).fill("Stock changed after the original request.");
  await page.getByRole("button", { name: "Reject request" }).click();
  await page.getByRole("button", { name: "Confirm rejection" }).click();
  await expect(page.getByText("Rejected", { exact: true })).toBeVisible();
  const unchanged = await expectStock(page, item, "6", "0", "6");
  expect(unchanged.physicalVersion).toBe(corrected.physicalVersion);
});

test("requests and independently decides an exact job requirement reduction through the staff screens", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const name = "Synthetic reduction material " + tag;
  const [item] = await materialSet(page, tag + "RED", [{ name, quantity: "0", precision: 2 }], reviewer);
  const job = await activateFixture(page, "REDUCE-" + tag, item, "3.00");
  const evidence = "PRIVATE-REDUCE-" + tag;

  async function submit(quantity: string, checkPrecision = false) {
    await page.goto(jobPath(job));
    await page.getByRole("link", { name: "Request reduction for " + name }).click();
    await expect(page.getByRole("heading", { name: "Request requirement reduction" })).toBeVisible();
    const amount = page.getByRole("textbox", { name: /New approved quantity/ });
    await amount.fill(checkPrecision ? "2.125" : quantity);
    await page.getByRole("textbox", { name: "Revised scope or drawing reference" }).fill(evidence);
    await page.getByRole("textbox", { name: "Request reason" }).fill("Verified new workshop dimensions.");
    const review = page.getByRole("button", { name: "Review reduction request" });
    if (checkPrecision) {
      await review.click();
      await expect(page.getByText("Use at most 2 decimal places for this material.")).toBeVisible();
      await amount.fill(quantity);
      await review.click();
      await expect(page.getByText("Confirm the documented change in scope.", { exact: true })).toBeVisible();
    }
    await page.getByRole("checkbox", { name: "I confirm the documented change in scope." }).check();
    await review.click();
    if (!checkPrecision) {
      await page.route("**/api/v1/jobs/" + job + "/requirement-reduction-requests", async (route) => {
        const committed = await route.fetch();
        expect(committed.status()).toBe(201);
        await route.abort();
      }, { times: 1 });
    }
    await page.getByRole("button", { name: "Submit request" }).click();
    if (!checkPrecision) {
      await page.getByRole("button", { name: "Check operation status" }).click();
      await page.getByRole("link", { name: "View current record" }).click();
    }
    await expect(page.getByRole("heading", { name: "Requirement reduction evidence" })).toBeVisible();
    await expect(page.getByText("Awaiting approval", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Copy request link" })).toBeVisible();
    await expect(page.getByRole("button", { name: "Approve reduction" })).toHaveCount(0);
    return new URL(page.url()).pathname;
  }

  const first = await submit("2.25", true);
  const second = await submit("2.00");
  await switchUser(page, "ims-e2e-viewer");
  await page.goto(first);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await expect(page.getByText(evidence, { exact: true })).toHaveCount(0);

  await switchUser(page, reviewer);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(first);
  await expect(page.getByText(evidence, { exact: true })).toBeVisible();
  await page.getByRole("textbox", { name: "Decision reason" }).fill("Verified the revised scope and exact commitments.");
  await page.getByRole("button", { name: "Approve reduction" }).click();
  await page.getByRole("button", { name: "Confirm approval" }).click();
  await expect(page.getByText("Approved", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "Approved BOM revision 3" }).click();
  await expect(page.getByRole("table", { name: "Recorded requirements" }).getByRole("cell").last()).toHaveText(/^2\.25\s/);
  await page.goto(first);
  await page.getByRole("link", { name: "Original BOM revision 2" }).click();
  await expect(page.getByRole("table", { name: "Recorded requirements" }).getByRole("cell").last()).toHaveText(/^3(?:\.0+)?\s/);

  await page.goto(second);
  await expect(page.getByText("Approval blocked", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve reduction" })).toBeDisabled();
  await page.getByRole("textbox", { name: "Decision reason" }).fill("An independent approval already changed the BOM.");
  await page.getByRole("button", { name: "Reject request" }).click();
  await page.getByRole("button", { name: "Confirm rejection" }).click();
  await expect(page.getByText("Rejected", { exact: true })).toBeVisible();
  const current = zGetJobReadinessResponse.parse(await read(page, "/api/v1/jobs/" + job + "/readiness"));
  expect(current).toMatchObject({ originalApprovedRevision: "2", currentApprovedRevision: "3" });
  await expectStock(page, item, "0", "0", "0");
});

test("requests a waste replacement and posts only the independently approved quantity", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const [item] = await materialSet(page, tag + "RPL",
    [{ name: "Synthetic replacement material " + tag, quantity: "0", precision: 0 }], reviewer);
  const job = await activateFixture(page, "REPLACE-" + tag, item, "3");
  await write(page, stock + "/receipts", {
    deliveryReference: "REPLACE-" + tag, notes: "Synthetic verified delivery.", lines: [{ materialId: item.id, quantity: "8" }],
  });
  const readinessPath = "/api/v1/jobs/" + job + "/readiness";
  const original = zGetJobReadinessResponse.parse(await read(page, readinessPath));
  const issued = zPostStockIssueResponse.parse(await write(page, stock + "/issues", {
    lines: [{ kind: "unreservedJob", materialId: item.id, jobId: job, quantity: "3",
      requirementId: original.requirements[0].requirementId, expectedJobVersion: original.jobVersion,
      expectedApprovedRevision: original.currentApprovedRevision }],
  }));
  const issue = issued.movementIds[0];
  const context = zGetPostIssueWasteSourceContextResponse.parse(await read(page, waste + "/contexts/" + issue));
  const recorded = zCreatePostIssueWasteRequestResponse.parse(await write(page, waste, {
    issueMovementId: issue, quantity: "1", expectedSourceToken: context.sourceToken, expectedJobVersion: context.jobVersion,
    verificationNote: "One synthetic piece was unusable after issue.", reason: "Verified damaged material.", evidence: inspection,
  }));
  const wasteDetail = waste + "/" + recorded.summary.id;
  await switchUser(page, reviewer);
  const wasteDecision = await postCommand(page, wasteDetail + "/approve",
    approval(zGetPostIssueWasteRequestResponse.parse(await read(page, wasteDetail))));
  expect(wasteDecision.status()).toBe(200);

  await switchUser(page, operator);
  const privateReason = "Verified replacement need " + tag;
  async function request(checkCapacity: boolean) {
    await page.goto(wasteRequestPath(recorded.summary.id));
    await page.getByRole("link", { name: "Request replacement", exact: true }).click();
    await expect(page.getByRole("heading", { name: "Request waste replacement" })).toBeVisible();
    const amount = page.getByRole("textbox", { name: /Replacement quantity/ });
    await amount.fill(checkCapacity ? "2" : "1");
    await page.getByRole("textbox", { name: "Replacement reason" }).fill(privateReason);
    const review = page.getByRole("button", { name: "Review replacement request" });
    if (checkCapacity) {
      await review.click();
      await expect(page.getByText("The replacement exceeds unused waste capacity or remaining usable demand.")).toBeVisible();
      await amount.fill("1");
    }
    await review.click();
    await page.getByRole("button", { name: "Submit request" }).click();
    await expect(page.getByRole("heading", { name: "Waste replacement evidence" })).toBeVisible();
    await expect(page.getByText("Awaiting approval", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Copy request link" })).toBeVisible();
    await expect(page.getByRole("button", { name: "Approve replacement" })).toHaveCount(0);
    return new URL(page.url()).pathname;
  }
  const first = await request(true);
  const second = await request(false);
  await expectStock(page, item, "5", "0", "5");

  await switchUser(page, "ims-e2e-viewer");
  await page.goto(first);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await expect(page.getByText(privateReason, { exact: true })).toHaveCount(0);

  await switchUser(page, reviewer);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(first);
  await expect(page.getByText(privateReason, { exact: true })).toBeVisible();
  await page.getByRole("textbox", { name: "Decision reason" }).fill("Independently verified the approved waste and available stock.");
  await page.getByRole("button", { name: "Approve replacement" }).click();
  await page.getByRole("button", { name: "Confirm approval" }).click();
  await expect(page.getByText("Approved and posted", { exact: true })).toBeVisible();
  await page.getByRole("link", { name: "View replacement movement" }).click();
  await expect(page.getByRole("heading", { name: "Movement details" })).toBeVisible();
  await expectStock(page, item, "4", "0", "4");

  await page.goto(second);
  await expect(page.getByText("Approval blocked", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve replacement" })).toBeDisabled();
  await page.getByRole("textbox", { name: "Decision reason" }).fill("The first decision used the reviewed waste capacity.");
  await page.getByRole("button", { name: "Reject request" }).click();
  await page.getByRole("button", { name: "Confirm rejection" }).click();
  await expect(page.getByText("Rejected", { exact: true })).toBeVisible();
  await expectStock(page, item, "4", "0", "4");

  await page.goto(jobPath(job));
  await expect(page.getByRole("columnheader", { name: "Effective replacement issued" })).toBeVisible();
  const final = zGetJobReadinessResponse.parse(await read(page, readinessPath));
  expect(final.originalApprovedRevision).toBe(original.originalApprovedRevision);
  expect(final.currentApprovedRevision).toBe(original.currentApprovedRevision);
  expect(final.requirements[0]).toMatchObject({ effectiveNetIssued: "3", effectiveWasteReplacement: "1" });
});

test("approves an exact overrun and settlement through the staff screens", async ({ page }) => {
  test.setTimeout(90_000);
  await signIn(page, operator);
  const name = "Synthetic overrun material " + tag;
  const [item] = await materialSet(page, tag + "OVR", [{ name, quantity: "0", precision: 0 }], reviewer);
  const job = await activateFixture(page, "OVERRUN-" + tag, item, "3");
  await write(page, stock + "/receipts", { deliveryReference: "OVERRUN-" + tag, notes: "Verified synthetic delivery.",
    lines: [{ materialId: item.id, quantity: "8" }] });
  const readinessPath = "/api/v1/jobs/" + job + "/readiness";
  const original = zGetJobReadinessResponse.parse(await read(page, readinessPath));
  await write(page, stock + "/issues", {
    lines: [{ kind: "unreservedJob", materialId: item.id, jobId: job, quantity: "3",
      requirementId: original.requirements[0].requirementId, expectedJobVersion: original.jobVersion,
      expectedApprovedRevision: original.currentApprovedRevision }],
  });

  await page.goto(jobPath(job));
  await page.getByRole("link", { name: "Request overrun for " + name }).click();
  await page.getByRole("textbox", { name: /Overrun quantity/ }).fill("1");
  await page.getByRole("textbox", { name: "Additional consumption on existing scope" }).fill("One extra piece was needed to fit the existing design.");
  await page.getByRole("button", { name: "Review overrun request" }).click();
  await page.getByRole("button", { name: "Submit request" }).click();
  await expect(page.getByRole("heading", { name: "Material overrun evidence" })).toBeVisible();
  const overrun = new URL(page.url()).pathname;
  await expect(page.getByRole("button", { name: "Approve overrun" })).toHaveCount(0);

  await switchUser(page, "ims-e2e-viewer");
  await page.goto(overrun);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await switchUser(page, reviewer);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(overrun);
  await page.getByRole("textbox", { name: "Decision reason" }).fill("Verified independent exact overrun on approved scope.");
  await page.getByRole("button", { name: "Approve overrun" }).click();
  await page.getByRole("button", { name: "Confirm approval" }).click();
  await expect(page.getByRole("link", { name: "View overrun movement" })).toBeVisible();
  await expectStock(page, item, "4", "0", "4");

  await switchUser(page, operator);
  await page.goto(jobPath(job));
  await page.getByRole("link", { name: "Request exceptional closure" }).click();
  await page.getByLabel("Closure type").selectOption("completeWithSettlement");
  await page.getByRole("textbox", { name: /Verified installed quantity/ }).fill("4");
  await page.getByRole("textbox", { name: "Installation evidence reference" }).fill("Synthetic handover record 32, line 1");
  await page.getByRole("checkbox", { name: "Installation is complete" }).check();
  await page.getByRole("checkbox", { name: "Customer handover took place" }).check();
  await page.getByRole("checkbox", { name: "Issued material, reusable returns and waste are reconciled" }).check();
  await page.getByRole("textbox", { name: "Supervisor confirmation" }).fill("Supervisor verified four units at installation.");
  await page.getByRole("textbox", { name: "Closure reason" }).fill("Finished installation and settled the issued material.");
  await page.getByRole("button", { name: "Review closure request" }).click();
  await page.getByRole("button", { name: "Submit request" }).click();
  await expect(page.getByRole("heading", { name: "Exceptional closure evidence" })).toBeVisible();
  const settlement = new URL(page.url()).pathname;
  await expect(page.getByRole("button", { name: "Approve closure" })).toHaveCount(0);

  await switchUser(page, reviewer);
  await page.goto(settlement);
  await expect(page.getByText("Synthetic handover record 32, line 1", { exact: true })).toBeVisible();
  await page.getByRole("textbox", { name: "Decision reason" }).fill("Verified four installed units and the original approvals.");
  await page.getByRole("button", { name: "Approve closure" }).click();
  await page.getByRole("button", { name: "Confirm approval" }).click();
  await expect(page.getByRole("link", { name: "View closed job" })).toBeVisible();
  await switchUser(page, operator);
  await page.goto(jobPath(job));
  await expect(page.getByRole("table", { name: "Readiness by material" })).toBeVisible();
  await expect(page.getByRole("link", { name: /Request overrun|Request exceptional closure|Request reduction/ })).toHaveCount(0);
  await expectStock(page, item, "4", "0", "4");
  expect(zGetJobReadinessResponse.parse(await read(page, readinessPath))).toMatchObject({
    status: "completed", originalApprovedRevision: original.originalApprovedRevision,
    currentApprovedRevision: original.currentApprovedRevision,
  });
});

