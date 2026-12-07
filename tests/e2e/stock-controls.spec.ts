import { randomBytes, randomUUID } from "node:crypto";
import { mkdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";
import {
  zApproveInStockWriteOffRequestResponse, zApprovePostIssueWasteRequestResponse,
  zCreateInStockWriteOffRequestResponse, zCreatePostIssueWasteRequestResponse, zGetInStockWriteOffRequestResponse,
  zGetIssueDispositionsResponse, zGetJobReadinessResponse, zGetPostIssueWasteRequestResponse,
  zGetPostIssueWasteSourceContextResponse, zGetStockBalanceResponse, zPostStockIssueResponse,
  zListInStockWriteOffRequestsResponse, zListPostIssueWasteRequestsResponse, zRejectInStockWriteOffRequestResponse,
} from "../../frontend/src/lib/api/generated/zod.gen";
import { dispositionsPath, postingPath } from "../../frontend/src/lib/navigation/inventory-paths";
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
