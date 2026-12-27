import { randomBytes, randomUUID } from "node:crypto";
import { mkdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Locator, type Page } from "@playwright/test";
import type { JobDetailDto, MaterialDto, StockIssueResultDto } from "../../frontend/src/lib/api/generated/types.gen";
import {
  zGetIssueDispositionsResponse, zGetJobRequirementRevisionResponse, zGetJobResponse,
  zGetStockBalanceResponse, zPostStockIssueResponse,
} from "../../frontend/src/lib/api/generated/zod.gen";
import {
  activateFixture, draft as newDraft, materialSet, openActivation, pickMaterial, postCommand,
  read, readiness, reservations, signIn, switchUser, write,
} from "./fixtures/job-stock-workflows";

const jobs = "/api/v1/jobs";
const issues = "/api/v1/stock/issues";
const returns = "/api/v1/stock/returns";
const issueScreen = "/app/inventory/issue";
const jobPath = (id: string) => "/app/jobs/" + id;
const dispositions = (id: string) => "/app/inventory/movements/" + id + "/dispositions";
const returnScreen = (id: string) => "/app/inventory/returns/" + id;
const tag = () => randomBytes(3).toString("hex").toUpperCase();
const canonical = (value: string) => value.includes(".") ? value.replace(/0+$/, "").replace(/\.$/, "") : value;
const stockRoute = "/api/v1/stock";
const gateTag = process.env.IMS_E2E_GATE2_TAG;
if (gateTag && !/^[0-9A-F]{6}$/.test(gateTag)) throw new Error("IMS_E2E_GATE2_TAG must be six uppercase hexadecimal characters.");
const runTag = (suffix = "") => (gateTag ?? tag()) + suffix;
const gateVisual = "ims-026-visual";

async function recordKeys(caseName: string, keys: Record<string, string>) {
  const directory = process.env.IMS_E2E_GATE2_EVIDENCE_DIR;
  if (!directory) return;
  await mkdir(directory, { recursive: true });
  await writeFile(join(directory, caseName + "-keys.json"), JSON.stringify(keys, null, 2) + "\n");
}

async function balance(page: Page, material: MaterialDto, expected: [string, string, string]) {
  const value = zGetStockBalanceResponse.parse(await read(page, "/api/v1/stock/balances/" + material.id));
  expect([value.onHand, value.reserved, value.available].map(canonical), material.code).toEqual(expected);
  return value;
}

async function sourceCapacity(page: Page, id: string, expected: string) {
  const source = zGetIssueDispositionsResponse.parse(await read(page, issues + "/" + id + "/dispositions?page=1&pageSize=1"));
  expect(canonical(source.remainingDispositionCapacity)).toBe(expected);
  return source;
}

function line(page: Page, operation: "Issue" | "Return", index: number) {
  return page.getByRole("region", { name: operation + " line " + index, exact: true });
}

async function chooseRequirement(row: Locator, material: MaterialDto) {
  await row.getByRole("combobox", { name: "Requirement" }).click();
  await row.page().getByRole("option", { name: new RegExp(material.code) }).click();
}

async function reserved(page: Page, row: Locator, item: MaterialDto, issueQuantity: string, allocationQuantity = issueQuantity) {
  await chooseRequirement(row, item);
  await row.getByRole("textbox", { name: /Issue quantity/ }).fill(issueQuantity);
  await row.getByRole("button", { name: "Add reservation" }).click();
  await row.getByRole("button", { name: "Reservation 1", exact: true }).click();
  await page.getByRole("dialog", { name: "Choose reservation" }).getByRole("button", { name: /remaining/ }).first().click();
  await row.getByRole("textbox", { name: /Reservation quantity/ }).fill(allocationQuantity);
}

async function unreserved(page: Page, row: Locator, item: MaterialDto, quantity: string) {
  await row.getByRole("combobox", { name: "Issue source" }).click();
  await page.getByRole("option", { name: "Unreserved for job", exact: true }).click();
  await chooseRequirement(row, item);
  await row.getByRole("textbox", { name: /Issue quantity/ }).fill(quantity);
  await expect(row.getByText("Unallocated demand", { exact: true })).toBeVisible();
}

async function nonJob(page: Page, row: Locator, item: MaterialDto, quantity: string) {
  await row.getByRole("button", { name: "Material", exact: true }).click();
  const picker = page.getByRole("dialog", { name: "Choose material" });
  await picker.getByRole("searchbox", { name: "Search materials" }).fill(item.code);
  await picker.getByRole("button", { name: new RegExp(item.code) }).click();
  await row.getByRole("textbox", { name: /Issue quantity/ }).fill(quantity);
  await row.getByRole("textbox", { name: "Internal purpose" }).fill("Synthetic workshop test rig maintenance.");
}

async function review(page: Page, buttonName: string) {
  await page.getByRole("button", { name: buttonName, exact: true }).click();
  const dialog = page.getByRole("alertdialog");
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Back to form" })).toBeFocused();
  return dialog;
}

async function postIssue(page: Page, dialog: Locator): Promise<StockIssueResultDto> {
  const response = page.waitForResponse((entry) => entry.url().endsWith(issues) && entry.request().method() === "POST");
  await dialog.getByRole("button", { name: "Post issue", exact: true }).click();
  const reply = await response;
  expect(reply.status()).toBe(201);
  await expect(page.getByRole("heading", { name: "Stock issue posted" })).toBeVisible();
  await expect(page.getByRole("table", { name: "Committed balance snapshot" })).toBeVisible();
  return zPostStockIssueResponse.parse(await reply.json());
}

async function returnForm(page: Page, quantity: string, reason = "Checked condition and verified reusable fit.") {
  await line(page, "Return", 1).getByRole("textbox", { name: /Return quantity \(/ }).fill(quantity);
  await line(page, "Return", 1).getByRole("textbox", { name: "Return reason" }).fill(reason);
  await page.getByRole("checkbox", { name: /physically verified/ }).check();
}

async function printedRecord(page: Page, button: string) {
  await page.evaluate(() => {
    window.print = () => {
      const record = document.querySelector("[data-ims-print]");
      document.body.dataset.paper = record?.textContent ?? "";
    };
  });
  await page.getByRole("button", { name: button, exact: true }).click();
  const copy = await page.locator("body").getAttribute("data-paper");
  await expect(page.locator("[data-ims-print]")).toHaveCount(0);
  expect(copy).toContain("Colombo");
  return copy;
}

async function postReturn(page: Page, id: string, quantity: string) {
  await page.goto(returnScreen(id));
  await returnForm(page, quantity);
  const dialog = await review(page, "Review return");
  await dialog.getByRole("button", { name: "Post return", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Reusable return posted" })).toBeVisible();
}

async function capture(page: Page, name: string, width: number, height: number, fullPage = true, gallery = "ims-025-visual") {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  const dialog = page.getByRole("alertdialog");
  if (await dialog.count()) {
    await expect.poll(async () => Math.ceil((await dialog.boundingBox())!.width)).toBeLessThan(width);
  }
  await page.evaluate(() => window.scrollTo(0, 0));
  const folder = join(test.info().config.rootDir, "test-results", gallery);
  await mkdir(folder, { recursive: true });
  await page.screenshot({ path: join(folder, name + ".png"), fullPage, animations: "disabled" });
}

async function receive(page: Page, item: MaterialDto, quantity: string, supplierCode: string, reference: string) {
  await page.goto("/app/inventory/receive");
  await page.getByLabel("Delivery reference").fill(reference);
  await page.getByRole("button", { name: "Supplier", exact: true }).click();
  const picker = page.getByRole("dialog", { name: "Choose supplier" });
  await picker.getByRole("searchbox").fill(supplierCode);
  await picker.getByRole("button", { name: new RegExp(supplierCode) }).click();
  await pickMaterial(page, "Material 1", item);
  await page.getByLabel("Quantity 1").fill(quantity);
  await page.getByRole("button", { name: "Review receipt", exact: true }).click();
  await expect(page.getByRole("table", { name: "Receipt review lines" })).toBeVisible();
  const committed = page.waitForResponse((reply) => reply.url().endsWith(stockRoute + "/receipts") && reply.request().method() === "POST");
  await page.getByRole("button", { name: "Post receipt", exact: true }).click();
  expect((await committed).status()).toBe(201);
  await expect(page.getByText("Stock posted", { exact: true })).toBeVisible();
}

async function activateInUi(page: Page, id: string, material: MaterialDto, allocation: string, shortage: string, screenshot?: string) {
  await openActivation(page, id, "Synthetic reviewed material takeoff.");
  const row = page.getByRole("table", { name: "Allocation by material" }).getByRole("row", { name: new RegExp(material.code) });
  await expect(row).toBeVisible();
  const rendered = (await row.getByRole("cell").allTextContents()).slice(3, 5);
  expect(rendered.map((value) => value.split(" ")).map(([quantity, unit]) => [canonical(quantity), unit]))
    .toEqual([[canonical(allocation), material.unit.symbol], [canonical(shortage), material.unit.symbol]]);
  if (screenshot) await capture(page, screenshot, 1440, 980, true, gateVisual);
  await (await review(page, "Review activation")).getByRole("button", { name: "Activate job", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original activation result" })).toBeVisible();
  expect((await readiness(page, id)).status).toBe("active");
}

test("Gate 2 two-decimal fulfillment preserves stock, allocations and original closure evidence", async ({ page }) => {
  test.setTimeout(180_000);
  const key = runTag();
  const firstRef = "FUL-A-" + key;
  const secondRef = "FUL-B-" + key;
  await signIn(page);
  const [item] = await materialSet(page, key, [{ name: "Galvanized guide rail for loading-bay shutters", quantity: "2.00", precision: 2 }]);
  const supplier = await write<{ code: string }>(page, "/api/v1/suppliers", { code: "FUL-" + key, name: "Synthetic Fulfillment Supplier " + key });
  await receive(page, item, "2.00", supplier.code, supplier.code + "-A");
  await balance(page, item, ["4", "0", "4"]);
  await page.goto("/app/inventory/balances/" + item.id);
  await expect(page.getByText(item.code, { exact: true })).toBeVisible();
  await capture(page, "01-stock-before-allocation", 1440, 980, true, gateVisual);

  const createA = await newDraft(page, firstRef, "Synthetic south loading bay", [{ material: item, quantity: "9.00" }]);
  const draftA = await createA();
  const first = draftA.job.id;
  await page.getByRole("link", { name: /Update/ }).click();
  await page.getByLabel(/Required quantity/).fill("10.00");
  await page.getByLabel("Reason for change").fill("Include the extra length from the revised installation drawing.");
  await page.getByRole("button", { name: "Save requirement" }).click();
  await expect(page).toHaveURL(new RegExp(jobPath(first) + "$"));
  const revised = zGetJobResponse.parse(await read(page, jobs + "/" + first));
  expect(canonical(revised.requirementRevision.lines[0].requiredQuantity)).toBe("10");
  const firstSnapshot = zGetJobRequirementRevisionResponse.parse(
    await read(page, jobs + "/" + first + "/requirement-revisions/" + draftA.job.currentRequirementRevision),
  );
  expect(canonical(firstSnapshot.lines[0].requiredQuantity)).toBe("9");
  await page.getByLabel("Revision number").fill(draftA.job.currentRequirementRevision);
  await page.getByRole("button", { name: "View revision" }).click();
  await expect(page.getByRole("heading", { name: "Draft snapshot" })).toBeVisible();
  await capture(page, "02-draft-immutable-requirements", 1440, 980, true, gateVisual);
  await activateInUi(page, first, item, "4.00", "6.00", "03-partial-allocation");
  await balance(page, item, ["4", "4", "0"]);
  const activated = (await readiness(page, first)).requirements[0];
  expect([activated.approvedQuantity, activated.outstandingReserved, activated.unallocatedDemand].map((v) => canonical(v!))).toEqual(["10", "4", "6"]);

  const createB = await newDraft(page, secondRef, "Synthetic north service door", [{ material: item, quantity: "3.00" }]);
  const second = (await createB()).job.id;
  await activateInUi(page, second, item, "0.00", "3.00", "04-zero-allocation");
  expect((await reservations(page, second)).reservations.totalCount).toBe(0);
  await balance(page, item, ["4", "4", "0"]);
  await receive(page, item, "8.00", supplier.code, supplier.code + "-B");
  await balance(page, item, ["12", "4", "8"]);
  expect((await reservations(page, second)).reservations.totalCount).toBe(0);
  expect(canonical((await readiness(page, first)).requirements[0].outstandingReserved)).toBe("4");

  await page.goto(jobPath(second) + "/reservations");
  await page.getByRole("table", { name: "Commitments by material" }).getByRole("button", { name: "Reserve stock" }).click();
  await page.getByLabel(/Quantity/).fill("2.00");
  await (await review(page, "Review reservation")).getByRole("button", { name: "Reserve stock", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original reservation result" })).toBeVisible();
  const beforeTransfer = await balance(page, item, ["12", "6", "6"]);
  expect(canonical((await readiness(page, second)).requirements[0].outstandingReserved)).toBe("2");

  const reservationTable = () => page.getByRole("table", { name: "Reservations", exact: true });
  await page.goto(jobPath(second) + "/reservations");
  await reservationTable().getByRole("button", { name: "Reallocate" }).click();
  await page.getByRole("button", { name: "Destination job" }).click();
  const destination = page.getByRole("dialog", { name: "Choose destination job" });
  await destination.getByRole("searchbox", { name: "Search active jobs" }).fill(firstRef);
  await destination.getByRole("button", { name: new RegExp(firstRef) }).click();
  await page.getByLabel(/Quantity/).fill("1.00");
  await page.getByRole("textbox", { name: "Reason", exact: true }).fill("Transfer one verified length to the earlier installation.");
  await (await review(page, "Review reallocation")).getByRole("button", { name: "Reallocate reservation", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original reallocation result" })).toBeVisible();
  expect((await balance(page, item, ["12", "6", "6"])).physicalVersion).toBe(beforeTransfer.physicalVersion);
  expect(canonical((await readiness(page, first)).requirements[0].outstandingReserved)).toBe("5");
  expect(canonical((await readiness(page, second)).requirements[0].outstandingReserved)).toBe("1");

  await page.goto(jobPath(first) + "/reservations");
  const transferred = reservationTable().getByRole("row").filter({
    has: page.getByRole("cell", { name: "1.00 " + item.unit.symbol, exact: true }),
  });
  await transferred.getByRole("button", { name: "Release", exact: true }).click();
  await page.getByLabel(/Quantity/).fill("1.00");
  await page.getByRole("textbox", { name: "Reason", exact: true }).fill("Return the temporary allocation to available stock.");
  await (await review(page, "Review release")).getByRole("button", { name: "Release reservation", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original release result" })).toBeVisible();
  const beforeIssue = await balance(page, item, ["12", "5", "7"]);
  expect(beforeIssue.physicalVersion).toBe(beforeTransfer.physicalVersion);
  await page.goto(jobPath(first) + "/reservations");
  await expect(reservationTable()).toBeVisible();
  await capture(page, "05-active-reservations", 820, 1080, true, gateVisual);

  // The server must reject the entire batch after a valid reserved line.
  const planned = await reservations(page, first);
  const held = planned.reservations.items.find((entry) => canonical(entry.remainingQuantity) === "4")!;
  const issueBasis = { materialId: item.id, jobId: first, requirementId: held.requirementId,
    expectedStockVersion: beforeIssue.version, expectedJobVersion: planned.version, expectedApprovedRevision: planned.currentApprovedRevision };
  const rejectedKey = randomUUID();
  const rejected = await postCommand(page, issues, { reference: "REJECTED-" + key, lines: [
    { ...issueBasis, kind: "reserved", quantity: "3.00",
      allocations: [{ reservationId: held.id, quantity: "3.00", expectedReservationVersion: held.version }] },
    { ...issueBasis, kind: "unreservedJob", quantity: "8.00" },
  ] }, rejectedKey);
  expect(rejected.status()).toBe(409);
  expect(await rejected.json()).toMatchObject({ code: "stock.insufficientAvailable" });
  expect((await page.request.get("/api/v1/operations/" + rejectedKey)).status()).toBe(404);
  await recordKeys("mixed-issue", { rejected: rejectedKey });
  expect((await balance(page, item, ["12", "5", "7"])).physicalVersion).toBe(beforeIssue.physicalVersion);
  expect((await reservations(page, first)).reservations.items).toEqual(planned.reservations.items);

  await page.goto(jobPath(first));
  await page.getByRole("link", { name: "Issue stock", exact: true }).click();
  await page.getByRole("textbox", { name: "Issue reference (optional)" }).fill("ISS-" + key);
  await reserved(page, line(page, "Issue", 1), item, "3.00", "2.00");
  await page.getByRole("button", { name: "Add issue line" }).click();
  await unreserved(page, line(page, "Issue", 2), item, "4.00");
  let attempted = 0;
  page.on("request", (request) => { if (request.url().endsWith(issues) && request.method() === "POST") attempted++; });
  await page.getByRole("button", { name: "Review issue" }).click();
  await expect(page.getByText("Reservation quantities must add up exactly to the issue quantity.")).toBeVisible();
  expect(attempted).toBe(0);
  await balance(page, item, ["12", "5", "7"]);
  await line(page, "Issue", 1).getByRole("textbox", { name: /Reservation quantity/ }).fill("3.00");
  const draft = await review(page, "Review issue");
  await expect(draft.getByText("Reserved for job · FUL-A-" + key, { exact: true })).toBeVisible();
  await expect(draft.getByText("Unreserved for job · FUL-A-" + key, { exact: true })).toBeVisible();
  await capture(page, "01-mixed-issue-review-desktop", 1440, 980, false);
  const issued = await postIssue(page, draft);
  expect(issued.lines.map(({ kind, issuedQuantity }) => [kind, canonical(issuedQuantity)])).toEqual([["reserved", "3"], ["unreservedJob", "4"]]);
  expect(issued.consumedReservations).toHaveLength(1);
  expect(attempted).toBe(1);
  await balance(page, item, ["5", "2", "3"]);
  expect(canonical((await readiness(page, second)).requirements[0].outstandingReserved)).toBe("1");
  await capture(page, "06-mixed-issue-result", 1440, 980, true, gateVisual);

  const original = issued.lines[1].movementId;
  await page.goto(dispositions(original));
  await expect(page.getByRole("link", { name: "Record reusable return" })).toBeVisible();
  await capture(page, "02-return-capacity-tablet", 820, 1080);
  await page.getByRole("link", { name: "Record reusable return" }).click();
  await returnForm(page, "1.00");
  const returned = await review(page, "Review return");
  await capture(page, "03-return-review-mobile", 390, 844, false);
  await returned.getByRole("button", { name: "Post return" }).click();
  await expect(page.getByRole("heading", { name: "Reusable return posted" })).toBeVisible();
  await balance(page, item, ["6", "2", "4"]);
  expect((await sourceCapacity(page, original, "3")).dispositions.totalCount).toBe(1);
  const afterReturn = (await readiness(page, first)).requirements[0];
  expect([afterReturn.approvedQuantity, afterReturn.grossIssued, afterReturn.reusableReturned, afterReturn.effectiveNetIssued,
    afterReturn.outstandingReserved, afterReturn.unallocatedDemand, afterReturn.remainingIssueDemand].map((v) => canonical(v!)))
    .toEqual(["10", "7", "1", "6", "1", "3", "4"]);

  await page.setViewportSize({ width: 1440, height: 960 });
  await page.goto(jobPath(first) + "/issue");
  await reserved(page, line(page, "Issue", 1), item, "1.00");
  await page.getByRole("button", { name: "Add issue line" }).click();
  await unreserved(page, line(page, "Issue", 2), item, "3.00");
  await postIssue(page, await review(page, "Review issue"));
  await balance(page, item, ["2", "1", "1"]);
  await page.goto(jobPath(first));
  await page.getByRole("link", { name: "Complete job", exact: true }).click();
  await page.getByRole("textbox", { name: "Completion reason" }).fill("Installation and material handover verified.");
  const installation = page.getByRole("checkbox", { name: "Installation is complete" });
  await expect(installation).not.toBeChecked();
  await page.getByRole("button", { name: "Review completion" }).click();
  await expect(installation).toBeFocused();
  await installation.check();
  await page.getByRole("checkbox", { name: "Customer handover took place" }).check();
  await page.getByRole("checkbox", { name: /Material issues and reusable returns/ }).check();
  await page.getByRole("textbox", { name: "Supervisor confirmation" }).fill("Synthetic supervisor inspected the fitted rail and recorded the handover.");
  const closing = await review(page, "Review completion");
  await capture(page, "04-completion-confirmation-desktop", 1440, 960, false);
  await closing.getByRole("button", { name: "Complete job", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original closure evidence" })).toBeVisible();
  const closed = await readiness(page, first);
  expect(closed.status).toBe("completed");
  expect(canonical(closed.closure!.reviewedMaterials[0].effectiveNetIssued)).toBe("10");
  expect(closed.closure?.confirmation?.externalHandoverReference).toBeNull();
  const beforeCancel = await balance(page, item, ["2", "1", "1"]);
  await capture(page, "07-original-closure-result", 1440, 980, true, gateVisual);

  await page.goto(jobPath(second));
  await page.getByRole("link", { name: "Cancel job", exact: true }).click();
  await page.getByRole("textbox", { name: "Cancellation reason" }).fill("Synthetic order withdrawn before work started.");
  await (await review(page, "Review cancellation")).getByRole("button", { name: "Cancel job", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original closure evidence" })).toBeVisible();
  await expect(page.getByRole("table", { name: "Reservations released at closure" })).toBeVisible();
  const unused = (await reservations(page, second)).reservations.items[0];
  expect([unused.releasedQuantity, unused.remainingQuantity].map(canonical)).toEqual(["2", "0"]);
  expect((await readiness(page, second)).status).toBe("cancelled");
  expect((await balance(page, item, ["2", "0", "2"])).physicalVersion).toBe(beforeCancel.physicalVersion);
  await capture(page, "08-cancelled-job-release", 820, 1080, true, gateVisual);

  await page.goto(jobPath(first) + "/issue");
  await expect(page.getByRole("heading", { name: "Job is unavailable for issuing" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Review issue", exact: true })).toHaveCount(0);
  await postReturn(page, issued.lines[0].movementId, "1.00");
  await balance(page, item, ["3", "0", "3"]);
  const history = await readiness(page, first);
  expect(history.status).toBe("completed");
  expect(history.closure).toEqual(closed.closure);
  expect(canonical(history.requirements[0].effectiveNetIssued)).toBe("9");
  await page.goto(jobPath(first));
  await expect(page.getByRole("heading", { name: "Current material history" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Original closure evidence" })).toBeVisible();
  await expect(page.getByText("Synthetic Factory Manager (you)", { exact: true }).first()).toBeVisible();
  await expect(page.getByText(closed.closure!.actorId, { exact: true })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Complete job", exact: true })).toHaveCount(0);
  await capture(page, "05-terminal-return-history-tablet", 820, 1080);

  await switchUser(page, "ims-e2e-non-job");
  const concealed: string[] = [];
  page.on("request", (request) => {
    const path = new URL(request.url()).pathname;
    if (path.startsWith(issues + "/") && path.endsWith("/dispositions")) concealed.push(request.url());
  });
  await page.goto(dispositions(original));
  await expect(page.getByText("Record unavailable", { exact: true })).toBeVisible();
  expect(concealed).toEqual([]);
  await page.goto("/app/inventory/movements/postings/" + issued.postingId);
  await expect(page.getByRole("heading", { name: "Recorded movements" })).toBeVisible();
  await expect(page.getByText("ISS-" + key, { exact: true })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "FUL-A-" + key })).toHaveCount(0);

  await page.goto(issueScreen);
  await nonJob(page, line(page, "Issue", 1), item, "1.00");
  const internal = await postIssue(page, await review(page, "Review issue"));
  expect(internal.lines[0]).toMatchObject({ kind: "unreservedNonJob", jobId: null });
  await balance(page, item, ["2", "0", "2"]);
  await postReturn(page, internal.lines[0].movementId, "1.00");
  await balance(page, item, ["3", "0", "3"]);
});

test("issue 26 receipt, full allocation, reserved issue and reusable return reconcile a verified zero opening", async ({ page }) => {
  test.setTimeout(120_000);
  const key = runTag("P");
  await signIn(page);
  const [parts] = await materialSet(page, key, [{ name: "Synthetic roller shutter retaining clips", quantity: "0", precision: 0 }]);
  expect(await balance(page, parts, ["0", "0", "0"])).toMatchObject({ openingEstablished: true, physicalVersion: "0" });
  const supplier = await write<{ code: string }>(page, "/api/v1/suppliers", { code: "FUL-" + key, name: "Synthetic Clip Supplier " + key });
  await receive(page, parts, "10", supplier.code, supplier.code + "-A");
  await balance(page, parts, ["10", "0", "10"]);

  const create = await newDraft(page, "FUL-INT-" + key, "Synthetic clip fitting", [{ material: parts, quantity: "3" }]);
  const id = (await create()).job.id;
  await activateInUi(page, id, parts, "3", "0");
  await balance(page, parts, ["10", "3", "7"]);
  const covered = await readiness(page, id);
  expect(covered.requirements[0]).toMatchObject({ coverage: "covered", effectiveNetIssued: "0", outstandingReserved: "3" });
  expect(covered.canComplete).toBe(false);
  await page.goto(jobPath(id));
  await expect(page.getByRole("link", { name: "Complete job", exact: true })).toHaveCount(0);
  const summary = await printedRecord(page, "Print job material summary");
  expect(summary).toContain("FUL-INT-" + key);
  expect(summary).toContain(parts.code);
  expect(summary).toContain("Outstanding reserved3");

  await page.goto(jobPath(id) + "/issue");
  await page.getByRole("textbox", { name: "Issue reference (optional)" }).fill("ISS-" + key);
  await reserved(page, line(page, "Issue", 1), parts, "3");
  const issued = await postIssue(page, await review(page, "Review issue"));
  const movementId = issued.lines[0].movementId;
  expect(issued.consumedReservations).toEqual([expect.objectContaining({
    jobId: id, movementId, consumedQuantity: "3", previousRemainingQuantity: "3", remainingQuantity: "0",
  })]);
  await balance(page, parts, ["7", "0", "7"]);
  expect(await sourceCapacity(page, movementId, "3")).toMatchObject({
    issueMovementId: movementId, issuedQuantity: "3", jobId: id, baseUnitId: parts.baseUnitId,
  });
  expect((await readiness(page, id)).canComplete).toBe(true);
  await page.getByRole("link", { name: "View committed posting" }).click();
  const slip = await printedRecord(page, "Print issue slip");
  expect(slip).toContain("ISS-" + key);
  expect(slip).toContain("FUL-INT-" + key);
  expect(slip).toContain(parts.code);
  expect(slip).toContain("3 " + parts.unit.symbol);
  await postReturn(page, movementId, "1");
  await balance(page, parts, ["8", "0", "8"]);
  const source = await sourceCapacity(page, movementId, "2");
  expect(source).toMatchObject({ effectiveReturnedQuantity: "1", effectivePostIssueWasteQuantity: "0",
    dispositions: { totalCount: 1, items: [{ kind: "reusable_return", quantity: "1" }] } });
  const open = await readiness(page, id);
  expect(open).toMatchObject({ status: "active", canComplete: false, completionBlocker: "job.closureReconciliation" });
  expect(open.requirements[0]).toMatchObject({ approvedQuantity: "3", grossIssued: "3", reusableReturned: "1",
    effectiveNetIssued: "2", outstandingReserved: "0", remainingIssueDemand: "1", unallocatedDemand: "1" });
  expect((await reservations(page, id)).reservations.items).toEqual([expect.objectContaining({
    allocatedQuantity: "3", consumedQuantity: "3", remainingQuantity: "0",
  })]);
  await page.goto(jobPath(id) + "/complete");
  await expect(page.getByText(/Normal completion requires/)).toBeVisible();
  await expect(page.getByRole("button", { name: "Review completion", exact: true })).toHaveCount(0);
  await page.goto(dispositions(movementId));
  await expect(page.getByRole("heading", { name: "Disposition history" })).toBeVisible();
  await expect(page.getByText("Checked condition and verified reusable fit.")).toBeVisible();
  await expect(page.getByRole("button", { name: /record waste|write.off/i })).toHaveCount(0);
  await expect(page.getByRole("link", { name: /record waste|write.off/i })).toHaveCount(0);
  await capture(page, "09-original-issue-disposition", 820, 1080, true, gateVisual);
});

test("stock-only staff issue and return without job reads, review capacity conflicts and recover the same command", async ({ page }) => {
  test.setTimeout(120_000);
  const key = runTag("R");
  await signIn(page);
  const [item] = await materialSet(page, key, [{ name: "Synthetic stock-only test rig parts " + key, quantity: "4", precision: 0 }]);
  await switchUser(page, "ims-e2e-non-job");
  const profile = await read(page, "/api/v1/auth/me") as { permissions: string[] };
  expect(profile.permissions).toContain("stock.issue.post");
  expect(profile.permissions).not.toContain("jobs.read");
  const jobReads: string[] = [];
  page.on("request", (request) => { if (new URL(request.url()).pathname.startsWith(jobs)) jobReads.push(request.url()); });
  await page.goto(issueScreen);
  await expect(page.getByRole("combobox", { name: "Issue source" })).toHaveCount(0);
  await nonJob(page, line(page, "Issue", 1), item, "2");
  await page.getByRole("button", { name: "Add issue line" }).click();
  await nonJob(page, line(page, "Issue", 2), item, "1");
  const sent = page.waitForRequest((request) => request.url().endsWith(issues) && request.method() === "POST");
  const posted = await postIssue(page, await review(page, "Review issue"));
  const payload = (await sent).postDataJSON();
  expect(Object.keys(payload)).toEqual(["lines"]);
  for (const row of payload.lines) expect(Object.keys(row).sort()).toEqual(["expectedStockVersion", "kind", "materialId", "purpose", "quantity"]);
  expect(posted.lines.map((row) => row.kind)).toEqual(["unreservedNonJob", "unreservedNonJob"]);
  await balance(page, item, ["1", "0", "1"]);

  const original = posted.lines[0].movementId;
  const sourceRequests: URL[] = [];
  page.on("request", (request) => {
    const url = new URL(request.url());
    if (url.pathname === "/api/v1/stock/movements") sourceRequests.push(url);
  });
  await page.goto("/app/inventory/returns");
  await page.getByRole("button", { name: "Original issue", exact: true }).click();
  const picker = page.getByRole("dialog", { name: "Choose original issue" });
  await expect(picker.getByRole("button", { name: "Filter by job" })).toHaveCount(0);
  await picker.getByRole("button", { name: "Filter by material" }).click();
  await page.getByRole("dialog", { name: "Choose filter by material" }).getByRole("searchbox", { name: "Search materials" }).fill(item.code);
  await page.getByRole("dialog", { name: "Choose filter by material" }).getByRole("button", { name: new RegExp(item.code) }).click();
  const row = picker.getByRole("row", { name: new RegExp(item.code + ".*Line 1") });
  await row.getByRole("button", { name: "Select issue" }).click();
  expect(sourceRequests.some((url) => url.searchParams.get("type") === "issue" && url.searchParams.get("materialId") === item.id)).toBe(true);
  for (const query of sourceRequests) for (const name of ["jobId", "search", "supplierId", "issueSource"]) expect(query.searchParams.has(name)).toBe(false);
  await returnForm(page, "2", "Usable parts passed the condition check.");
  const stale = await review(page, "Review return");
  await write(page, returns, { lines: [{ issueMovementId: original, quantity: "1", reason: "Competing verified return fixture." }] });
  const rejected = page.waitForRequest((request) => request.url().endsWith(returns) && request.method() === "POST");
  await stale.getByRole("button", { name: "Post return" }).click();
  const rejectedKey = (await rejected).headers()["idempotency-key"];
  await expect(page.getByText(/The return capacity changed/)).toBeVisible();
  await expect(line(page, "Return", 1).getByRole("textbox", { name: /Return quantity/ })).toHaveValue("2");
  await expect(line(page, "Return", 1).getByRole("textbox", { name: "Return reason" })).toHaveValue("Usable parts passed the condition check.");
  await balance(page, item, ["2", "0", "2"]);
  await sourceCapacity(page, original, "1");
  await line(page, "Return", 1).getByRole("textbox", { name: /Return quantity/ }).fill("1");
  const attempts: { key: string; body: string | null }[] = [];
  await page.route("**" + returns, async (route) => {
    if (route.request().method() !== "POST") { await route.continue(); return; }
    attempts.push({ key: route.request().headers()["idempotency-key"], body: route.request().postData() });
    if (attempts.length === 1) { await route.abort(); return; }
    const reply = await route.fetch();
    expect(reply.status()).toBe(201);
    if (attempts.length === 2) await route.abort();
    else {
      expect(reply.headers()["idempotency-replayed"]).toBe("true");
      await route.fulfill({ response: reply });
    }
  });
  await (await review(page, "Review return")).getByRole("button", { name: "Post return" }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Check operation status" }).click();
  await expect(page.getByText(/outcome is still unknown/)).toBeVisible();
  expect(attempts).toHaveLength(1);
  await page.getByRole("button", { name: "Retry same request" }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  const operationUrl = "/api/v1/operations/" + attempts[0].key;
  expect((await page.request.get(operationUrl)).status()).toBe(200);
  await expect(page.getByRole("button", { name: "Copy operation reference" })).toBeVisible();
  await expect(page.getByText(attempts[0].key)).toHaveCount(0);
  await capture(page, "10-return-recovery-mobile", 390, 844, true, gateVisual);
  await page.getByRole("button", { name: "Retry same request" }).click();
  await expect(page.getByRole("heading", { name: "Original stock posting confirmed" })).toBeVisible();
  expect(attempts).toEqual([attempts[0], attempts[0], attempts[0]]);
  const replayed = { lines: [{ issueMovementId: original, quantity: "1", reason: "Usable parts passed the condition check." }] };
  expect(JSON.parse(attempts[0].body!)).toEqual(replayed);
  const modified = await postCommand(page, returns, { lines: [{ ...replayed.lines[0], reason: "Different synthetic condition." }] }, attempts[0].key);
  expect(modified.status()).toBe(409);
  expect(await modified.json()).toMatchObject({ code: "operation.keyConflict" });
  await recordKeys("return", { rejected: rejectedKey, replayed: attempts[0].key });
  await balance(page, item, ["3", "0", "3"]);
  expect((await sourceCapacity(page, original, "0")).dispositions.totalCount).toBe(2);
  expect(jobReads).toEqual([]);

  await switchUser(page, "ims-e2e-viewer");
  expect((await page.request.get(operationUrl)).status()).toBe(404);
  expect((await postCommand(page, returns, replayed, attempts[0].key)).status()).toBe(403);
  await page.goto(dispositions(posted.lines[1].movementId));
  await expect(page.getByRole("heading", { name: "Disposition history" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Record reusable return" })).toHaveCount(0);
  await page.goto(issueScreen);
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await page.goto(returnScreen(posted.lines[1].movementId));
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
});

test("cancellation waits for verified net issues to clear and reconfirms changed release quantities", async ({ page }) => {
  test.setTimeout(120_000);
  const key = runTag("C");
  await signIn(page);
  const [item] = await materialSet(page, key, [{ name: "Synthetic release review fitting", quantity: "4", precision: 0 }]);
  const id = await activateFixture(page, "CANCEL-REVIEW-" + key, item, "3");
  await page.goto(jobPath(id) + "/issue");
  await reserved(page, line(page, "Issue", 1), item, "1");
  const post = await postIssue(page, await review(page, "Review issue"));
  await page.goto(jobPath(id));
  await expect(page.getByText(/Cancellation requires zero net issued stock/)).toBeVisible();
  await expect(page.getByRole("link", { name: "Cancel job", exact: true })).toHaveCount(0);
  await page.getByRole("link", { name: "View original issues" }).click();
  await expect(page.getByRole("button", { name: "Filter by job" })).toContainText("CANCEL-REVIEW-" + key);
  await postReturn(page, post.lines[0].movementId, "1");
  await page.goto(jobPath(id));
  await page.getByRole("link", { name: "Cancel job", exact: true }).click();
  await page.getByRole("textbox", { name: "Cancellation reason" }).fill("All issued parts were physically returned.");
  const nowStale = await review(page, "Review cancellation");
  const before = await reservations(page, id);
  const allocation = before.reservations.items[0];
  await write(page, jobs + "/" + id + "/reservations/release", {
    expectedJobVersion: before.version, reason: "Competing synthetic reservation release.",
    lines: [{ reservationId: allocation.id, expectedReservationVersion: allocation.version,
      requirementId: allocation.requirementId, materialId: item.id, quantity: "1" }],
  }, 200);
  const staleRequest = page.waitForRequest((request) => request.url().endsWith(jobs + "/" + id + "/cancel") && request.method() === "POST");
  await nowStale.getByRole("button", { name: "Cancel job", exact: true }).click();
  const rejectedKey = (await staleRequest).headers()["idempotency-key"];
  await expect(page.getByText(/Job quantities changed during review/)).toBeVisible();
  await recordKeys("closure", { rejected: rejectedKey });
  expect((await readiness(page, id)).status).toBe("active");
  await expect(page.getByRole("textbox", { name: "Cancellation reason" })).toHaveValue("All issued parts were physically returned.");
  const latest = await review(page, "Review cancellation");
  await expect(latest.getByText("Reservation to release")).toBeVisible();
  await latest.getByRole("button", { name: "Cancel job", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original closure evidence" })).toBeVisible();
  expect((await readiness(page, id)).status).toBe("cancelled");
  await balance(page, item, ["4", "0", "4"]);

  const empty = await write<JobDetailDto>(page, jobs, { jobCardReference: "DRAFT-CANCEL-" + key, title: "Unused draft", requirements: [] });
  await page.goto(jobPath(empty.job.id));
  await page.getByRole("link", { name: "Cancel job", exact: true }).click();
  await page.getByRole("textbox", { name: "Cancellation reason" }).fill("Draft was opened in error.");
  const recorded = page.waitForRequest((request) => request.url().endsWith(jobs + "/" + empty.job.id + "/cancel") && request.method() === "POST");
  await (await review(page, "Review cancellation")).getByRole("button", { name: "Cancel job", exact: true }).click();
  expect(Object.keys((await recorded).postDataJSON()).sort()).toEqual(["expectedJobVersion", "reason", "reviewToken"]);
  await expect(page.getByRole("heading", { name: "Original closure evidence" })).toBeVisible();
  expect((await readiness(page, empty.job.id)).status).toBe("cancelled");
});
