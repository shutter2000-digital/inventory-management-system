import { randomBytes, randomUUID } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Locator, type Page } from "@playwright/test";
import type { AllocationPlanDto, JobDetailDto, MaterialDto } from "../../frontend/src/lib/api/generated/types.gen";
import {
  zGetJobReadinessResponse, zGetJobReservationsResponse, zGetJobResponse, zGetStockBalanceResponse, zListJobReservationEventsResponse,
  zPostStockIssueResponse, zPreviewJobAllocationPlanResponse,
} from "../../frontend/src/lib/api/generated/zod.gen";

const jobs = "/api/v1/jobs";
const batches = "/api/v1/opening/batches";
const password = process.env.IMS_E2E_AUTH_PASSWORD!;
const tag = () => randomBytes(3).toString("hex").toUpperCase();
const jobPage = (id: string) => "/app/jobs/" + id;

async function signIn(page: Page, user = "ims-e2e-manager") {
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

async function write<T>(page: Page, path: string, data: object, status: 200 | 201 = 201) {
  const csrf = await page.request.get("/api/v1/auth/csrf");
  expect(csrf.status()).toBe(200);
  const response = await page.request.post(path, { data, headers: {
    "X-CSRF-Token": (await csrf.json()).requestToken, "Idempotency-Key": randomUUID(),
  } });
  expect(response.status(), path).toBe(status);
  return await response.json() as T;
}

async function read(page: Page, path: string) {
  const response = await page.request.get(path);
  expect(response.status(), path).toBe(200);
  return await response.json() as unknown;
}

const reservations = async (page: Page, id: string) =>
  zGetJobReservationsResponse.parse(await read(page, jobs + "/" + id + "/reservations"));
const readiness = async (page: Page, id: string) =>
  zGetJobReadinessResponse.parse(await read(page, jobs + "/" + id + "/readiness"));

async function expectStock(page: Page, item: MaterialDto, onHand: string, reserved: string, available: string) {
  const value = zGetStockBalanceResponse.parse(await read(page, "/api/v1/stock/balances/" + item.id));
  expect(value).toMatchObject({ onHand, reserved, available });
  return value;
}

async function materialSet(page: Page, reference: string, names: { name: string; quantity?: string; precision: 0 | 3 }[]) {
  const category = await write<{ id: string }>(page, "/api/v1/categories", { code: "JOB-" + reference, name: "Job verification " + reference });
  const units = new Map<number, string>();
  const materials: MaterialDto[] = [];
  for (const [index, line] of names.entries()) {
    let unit = units.get(line.precision);
    if (!unit) {
      const prefix = line.precision === 0 ? "pc" : "m";
      const record = await write<{ id: string }>(page, "/api/v1/units", {
        code: prefix + "-" + reference, symbol: prefix + "-" + reference, name: prefix + " verification " + reference, precision: line.precision,
      });
      unit = record.id;
      units.set(line.precision, unit);
    }
    materials.push(await write<MaterialDto>(page, "/api/v1/materials", {
      code: "JM-" + reference + "-" + index, name: line.name, categoryId: category.id, baseUnitId: unit, quantityPrecision: line.precision,
    }));
  }
  const lines = names.flatMap((line, index) => line.quantity === undefined ? [] : [{
    materialId: materials[index].id, baseUnitId: materials[index].baseUnitId, quantity: line.quantity,
  }]);
  if (lines.length) {
    const batch = await write<{ id: string; version: string }>(page, batches, {
      baselineDate: "2026-06-10", sourceReference: "Job test count " + reference, lines,
    });
    const submitted = await write<{ version: string }>(page, batches + "/" + batch.id + "/submit", { expectedVersion: batch.version }, 200);
    const reviewer = await page.context().browser()!.newContext({ baseURL: test.info().project.use.baseURL });
    try {
      const approval = await reviewer.newPage();
      await signIn(approval, "ims-e2e-reviewer");
      await write(approval, batches + "/" + batch.id + "/approve", {
        expectedVersion: submitted.version, signOffReference: "COUNT-" + reference, reason: "Independent synthetic count verification.",
      }, 200);
    } finally {
      await reviewer.close();
    }
  }
  return materials;
}

async function pickMaterial(page: Page, label: string, material: MaterialDto) {
  await page.getByRole("button", { name: label, exact: true }).click();
  const picker = page.getByRole("dialog", { name: "Choose " + label.toLowerCase() });
  await picker.getByRole("searchbox", { name: "Search materials" }).fill(material.code);
  await picker.getByRole("button", { name: new RegExp(material.code) }).click();
}

async function capture(page: Page, name: string, width: number, height: number, fullPage = true) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  await expect.poll(() => page.locator("#main-content form input, #main-content form textarea, #main-content form button[aria-haspopup]")
    .evaluateAll((controls) => controls.every((control) => {
      const card = control.closest('[data-slot="card"]');
      return !card || control.getBoundingClientRect().right <= card.getBoundingClientRect().right;
    }))).toBe(true);
  await page.evaluate(() => window.scrollTo(0, 0));
  const folder = join(test.info().config.rootDir, "test-results", "ims-024-visual");
  await mkdir(folder, { recursive: true });
  await page.screenshot({ path: join(folder, name + ".png"), fullPage, animations: "disabled" });
}

async function draft(page: Page, reference: string, title: string, lines: { material: MaterialDto; quantity: string }[] = []) {
  await page.goto("/app/jobs");
  await page.getByRole("link", { name: "New job draft" }).click();
  await page.getByLabel("Job reference").fill(reference);
  await page.getByLabel("Job title").fill(title);
  for (const [index, line] of lines.entries()) {
    await page.getByRole("button", { name: "Add material" }).click();
    await pickMaterial(page, "Material " + (index + 1), line.material);
    await page.getByLabel(/Required quantity/).nth(index).fill(line.quantity);
  }
  return async () => {
    await page.getByRole("button", { name: "Save draft" }).click();
    await expect(page).toHaveURL(/\/app\/jobs\/[a-f0-9-]{36}$/);
    await expect(page.getByRole("heading", { name: title, exact: true })).toBeFocused();
    return zGetJobResponse.parse(await read(page, new URL(page.url()).pathname.replace("/app", "/api/v1")));
  };
}

async function openActivation(page: Page, id: string, reason: string) {
  await page.goto(jobPage(id));
  await page.getByRole("link", { name: "Preview allocation" }).click();
  await page.getByLabel("Activation reason").fill(reason);
}

const activationTable = (page: Page) => page.getByRole("table", { name: "Allocation by material" });
const commitment = (page: Page, material: MaterialDto) =>
  page.getByRole("table", { name: "Commitments by material" }).getByRole("row", { name: new RegExp(material.code) });
const reservationRow = (page: Page, material: MaterialDto) =>
  page.getByRole("table", { name: "Reservations", exact: true }).getByRole("row", { name: new RegExp(material.code) });
const readinessRow = (page: Page, material: MaterialDto) =>
  page.getByRole("table", { name: "Readiness by material" }).getByRole("row", { name: new RegExp(material.code) });
const reviewedQuantity = (dialog: Locator, material: MaterialDto, label: string) =>
  dialog.getByRole("listitem").filter({ hasText: material.code }).getByText(label, { exact: true }).locator("..").locator("dd");

async function review(page: Page, action: string, focusTest = false): Promise<Locator> {
  const button = page.getByRole("button", { name: action, exact: true });
  await button.click();
  const dialog = page.getByRole("alertdialog");
  await expect(dialog).toBeVisible();
  if (focusTest) {
    await expect(dialog.getByRole("button", { name: "Back to form" })).toBeFocused();
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    await expect(button).toBeFocused();
    await page.keyboard.press("Enter");
    await expect(dialog).toBeVisible();
  }
  return dialog;
}

test("job UI creates and approves drafts, releases, reserves and atomically reallocates stock", async ({ page }) => {
  test.setTimeout(120_000);
  const key = tag();
  await signIn(page);
  const [item] = await materialSet(page, key, [{ name: "Reinforced shutter corner bracket assembly", quantity: "10", precision: 0 }]);
  await expectStock(page, item, "10", "0", "10");

  const createA = await draft(page, "JOB-A-" + key, "South loading bay installation", [{ material: item, quantity: "7" }]);
  const a = (await createA()).job.id;
  await page.getByRole("link", { name: /Update/ }).click();
  await page.getByLabel(/Required quantity/).fill("8");
  await page.getByLabel("Reason for change").fill("Adjust the count for the revised mounting layout.");
  await page.getByRole("button", { name: "Save requirement" }).click();
  await expect(page).toHaveURL(new RegExp(jobPage(a) + "$"));
  const changed = zGetJobResponse.parse(await read(page, jobs + "/" + a));
  expect(changed.requirementRevision.lines[0].requiredQuantity).toBe("8");
  await openActivation(page, a, "Approved material takeoff for the south loading bay.");
  await page.getByLabel("External sign-off reference (optional)").fill("FAB-SIGN-" + key);
  await expect(activationTable(page).getByRole("row", { name: new RegExp(item.code) }).getByRole("cell").nth(3))
    .toHaveText("8 " + item.unit.symbol);
  await capture(page, "01-full-allocation-desktop", 1440, 960);
  await (await review(page, "Review activation", true)).getByRole("button", { name: "Activate job" }).click();
  await expect(page.getByRole("heading", { name: "Original activation result" })).toBeVisible();
  await expectStock(page, item, "10", "8", "2");
  const initialA = await reservations(page, a);
  expect(initialA.reservations.items).toHaveLength(1);
  const source = initialA.reservations.items[0];
  expect(source.remainingQuantity).toBe("8");
  await page.getByRole("link", { name: "Job details" }).click();
  await expect(page.getByText("FAB-SIGN-" + key)).toBeVisible();
  await expect(readinessRow(page, item)).toContainText("Covered");
  await expect(readinessRow(page, item)).toContainText("Net issue incomplete");
  await page.getByLabel("Revision number").fill(changed.job.currentRequirementRevision);
  await page.getByRole("button", { name: "View revision" }).click();
  await expect(page.getByRole("heading", { name: "Draft snapshot" })).toBeVisible();

  const createB = await draft(page, "JOB-B-" + key, "North service door installation");
  const b = (await createB()).job.id;
  await page.getByRole("link", { name: "Add requirement" }).click();
  await pickMaterial(page, "Material", item);
  await page.getByLabel(/Required quantity/).fill("7");
  await page.getByLabel("Reason for change").fill("Record the mounting hardware requirement.");
  await page.getByRole("button", { name: "Save requirement" }).click();
  await expect(page).toHaveURL(new RegExp(jobPage(b) + "$"));
  await openActivation(page, b, "Approved material takeoff for the north service door.");
  const partial = activationTable(page).getByRole("row", { name: new RegExp(item.code) });
  await expect(partial.getByRole("cell").nth(3)).toHaveText("2 " + item.unit.symbol);
  await expect(partial.getByRole("cell").nth(4)).toHaveText("5 " + item.unit.symbol);
  const requests: { key: string; body: string | null }[] = [];
  await page.route("**" + jobs + "/" + b + "/activate", async (route) => {
    requests.push({ key: route.request().headers()["idempotency-key"], body: route.request().postData() });
    const reply = await route.fetch();
    expect(reply.status()).toBe(200);
    if (requests.length === 1) await route.abort();
    else {
      expect(reply.headers()["idempotency-replayed"]).toBe("true");
      await route.fulfill({ response: reply });
    }
  });
  await (await review(page, "Review activation")).getByRole("button", { name: "Activate job" }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Review activation" })).toBeDisabled();
  expect(JSON.parse(requests[0].body!).signOffReference).toBeNull();
  await page.getByRole("button", { name: "Retry same request" }).click();
  await expect(page.getByRole("heading", { name: "Original activation result" })).toBeVisible();
  expect(requests).toEqual([requests[0], requests[0]]);
  await expectStock(page, item, "10", "10", "0");
  const initialB = await reservations(page, b);
  expect(initialB.reservations.items).toHaveLength(1);
  expect(initialB.requirements[0]).toMatchObject({ allocatedTotal: "2", outstandingReserved: "2", unallocatedDemand: "5" });
  expect((await readiness(page, b)).requirements[0]).toMatchObject({ unallocatedDemand: "5", coverage: "partiallyCovered" });

  await page.goto(jobPage(a) + "/reservations");
  await reservationRow(page, item).getByRole("button", { name: "Release", exact: true }).click();
  await page.getByRole("button", { name: "Use full remaining quantity" }).click();
  await expect(page.getByLabel(/Quantity/)).toHaveValue("8");
  await page.getByLabel(/Quantity/).fill("2");
  await page.getByRole("button", { name: "Review release" }).click();
  await expect(page.getByText("Enter a reason.", { exact: true })).toBeVisible();
  await expect(page.getByRole("textbox", { name: "Reason", exact: true })).toBeFocused();
  await page.getByRole("textbox", { name: "Reason", exact: true }).fill("Release two brackets for another active installation.");
  await (await review(page, "Review release")).getByRole("button", { name: "Release reservation" }).click();
  await expect(page.getByRole("heading", { name: "Original release result" })).toBeVisible();
  await expectStock(page, item, "10", "8", "2");
  expect((await reservations(page, a)).reservations.items[0]).toMatchObject({ remainingQuantity: "6", releasedQuantity: "2" });

  await page.goto(jobPage(b) + "/reservations");
  await commitment(page, item).getByRole("button", { name: "Reserve stock" }).click();
  await page.getByLabel(/Quantity/).fill("1");
  await (await review(page, "Review reservation")).getByRole("button", { name: "Reserve stock" }).click();
  await expect(page.getByRole("heading", { name: "Original reservation result" })).toBeVisible();
  const beforeTransfer = await expectStock(page, item, "10", "9", "1");
  expect((await reservations(page, b)).requirements[0]).toMatchObject({ allocatedTotal: "3", outstandingReserved: "3", unallocatedDemand: "4" });

  await page.goto(jobPage(a) + "/reservations");
  await reservationRow(page, item).getByRole("button", { name: "Reallocate" }).click();
  await page.getByRole("button", { name: "Destination job" }).click();
  const picker = page.getByRole("dialog", { name: "Choose destination job" });
  await picker.getByRole("searchbox", { name: "Search active jobs" }).fill("JOB-B-" + key);
  await picker.getByRole("button", { name: new RegExp("JOB-B-" + key) }).click();
  await expect(page.getByText(/Destination unallocated demand/)).toContainText("4 " + item.unit.symbol);
  await page.getByLabel(/Quantity/).fill("2");
  await page.getByRole("button", { name: "Review reallocation" }).click();
  await expect(page.getByText("Enter a reason.", { exact: true })).toBeVisible();
  await page.getByRole("textbox", { name: "Reason", exact: true }).fill("Move two brackets to the higher priority north service door.");
  const transfer = await review(page, "Review reallocation");
  await expect(transfer).toContainText("JOB-A-" + key);
  await expect(transfer).toContainText("JOB-B-" + key);
  const request = page.waitForRequest((request) => request.url().endsWith(jobs + "/reservations/reallocate") && request.method() === "POST");
  await transfer.getByRole("button", { name: "Reallocate reservation" }).click();
  expect((await request).postDataJSON()).toMatchObject({ sourceJobId: a, destinationJobId: b,
    lines: [{ sourceReservationId: source.id, materialId: item.id, quantity: "2" }] });
  await expect(page.getByRole("heading", { name: "Original reallocation result" })).toBeVisible();
  expect((await expectStock(page, item, "10", "9", "1")).physicalVersion).toBe(beforeTransfer.physicalVersion);
  expect((await reservations(page, a)).reservations.items[0]).toMatchObject({ remainingQuantity: "4", releasedQuantity: "4" });
  expect((await reservations(page, b)).requirements[0]).toMatchObject({ allocatedTotal: "5", outstandingReserved: "5", unallocatedDemand: "2" });
  expect((await readiness(page, b)).requirements[0]).toMatchObject({ outstandingReserved: "5", unallocatedDemand: "2", remainingIssueDemand: "7" });
  await reservationRow(page, item).getByRole("button", { name: "View events" }).click();
  const events = page.getByRole("table", { name: "Reservation event history" });
  await expect(events.getByRole("row")).toHaveCount(4);
  await expect(events.getByText("Synthetic Factory Manager").first()).toBeVisible();
  const persisted = zListJobReservationEventsResponse.parse(await read(page, jobs + "/" + a + "/reservations/" + source.id + "/events"));
  expect(persisted.items.map((event) => [event.kind, event.quantity])).toEqual([["allocated", "8"], ["released", "2"], ["released", "2"]]);
  await capture(page, "02-reallocation-events-tablet", 820, 1080);

  await switchUser(page, "ims-e2e-viewer");
  await page.goto(jobPage(a) + "/reservations");
  await expect(commitment(page, item)).toBeVisible();
  for (const name of ["Reserve stock", "Release", "Reallocate"]) await expect(page.getByRole("button", { name, exact: true })).toHaveCount(0);
  await page.goto(jobPage(a) + "/requirements/new");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await page.goto("/app/jobs/new");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await switchUser(page, "ims-e2e-operational");
  const protectedRequests: string[] = [];
  page.on("request", (request) => { if (new URL(request.url()).pathname.startsWith(jobs)) protectedRequests.push(request.url()); });
  await page.goto(jobPage(a) + "/allocation");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Primary navigation" }).getByRole("link", { name: "Jobs", exact: true })).toHaveCount(0);
  expect(protectedRequests).toEqual([]);
});

test("decimal and zero previews hold exact values and a stale plan needs renewed confirmation", async ({ page }) => {
  test.setTimeout(120_000);
  const key = tag();
  await signIn(page);
  const [metre, zero, pending] = await materialSet(page, key, [
    { name: "Heavy gauge aluminium guide rail for wide warehouse shutters", quantity: "3.125", precision: 3 },
    { name: "Weather seal with a verified zero count", quantity: "0", precision: 3 },
    { name: "Uncounted perimeter channel from the insulated panel catalogue", precision: 3 },
  ]);
  const pendingSave = await draft(page, "PENDING-" + key, "Pending opening review", [{ material: pending, quantity: "1.125" }]);
  const pendingJob = await pendingSave();
  await page.getByRole("link", { name: "Preview allocation" }).click();
  await expect(activationTable(page).getByText("Pending opening")).toBeVisible();
  await expect(activationTable(page).getByText("Opening required")).toBeVisible();
  await expect(page.getByRole("button", { name: "Review activation" })).toHaveCount(0);
  expect((await readiness(page, pendingJob.job.id)).requirements).toEqual([]);

  const save = await draft(page, "DEC-" + key, "Guide rail and seal refit", [
    { material: metre, quantity: "4.125" }, { material: zero, quantity: "2.5" },
  ]);
  await capture(page, "03-draft-mobile", 390, 844);
  const job = (await save()).job.id;
  await openActivation(page, job, "Confirm measured lengths for the refit.");
  const dialog = await review(page, "Review activation");
  await expect(reviewedQuantity(dialog, metre, "Proposed allocation")).toHaveText("3.125 " + metre.unit.symbol);
  await expect(reviewedQuantity(dialog, zero, "Available")).toHaveText("0 " + zero.unit.symbol);
  await capture(page, "04-activation-confirmation-mobile", 390, 844, false);
  await write(page, "/api/v1/stock/issues", { lines: [{ kind: "unreservedNonJob", materialId: metre.id,
    quantity: "0.25", purpose: "Synthetic upkeep of the test rig" }] });
  const writes: string[] = [];
  page.on("request", (request) => {
    if (request.url().endsWith(jobs + "/" + job + "/activate")) writes.push(request.headers()["idempotency-key"]);
  });
  await dialog.getByRole("button", { name: "Activate job" }).click();
  await expect(page.getByText(/Stock or requirements changed during review/)).toBeVisible();
  await expect(activationTable(page).getByRole("row", { name: new RegExp(metre.code) }).getByRole("cell").nth(3)).toHaveText("2.875 " + metre.unit.symbol);
  await expect(page.getByLabel("Activation reason")).toHaveValue("Confirm measured lengths for the refit.");
  expect((await reservations(page, job)).reservations.items).toEqual([]);
  expect(writes).toHaveLength(1);
  const refreshed = await review(page, "Review activation");
  await expect(reviewedQuantity(refreshed, metre, "Proposed allocation")).toHaveText("2.875 " + metre.unit.symbol);
  await refreshed.getByRole("button", { name: "Activate job" }).click();
  await expect(page.getByRole("heading", { name: "Original activation result" })).toBeVisible();
  expect(writes).toHaveLength(2);
  expect(writes[0]).not.toBe(writes[1]);
  await expectStock(page, metre, "2.875", "2.875", "0.000");
  await expectStock(page, zero, "0", "0", "0");
  const result = await reservations(page, job);
  expect(result.reservations.items).toHaveLength(1);
  expect(result.requirements.find((line) => line.material.materialId === zero.id)).toMatchObject({
    approvedQuantity: "2.5", unallocatedDemand: "2.5", outstandingReserved: "0",
  });
});

async function activateFixture(page: Page, reference: string, material: MaterialDto, quantity: string) {
  const draft = await write<JobDetailDto>(page, jobs, {
    jobCardReference: reference, title: "Synthetic " + reference, requirements: [{ materialId: material.id, requiredQuantity: quantity }],
  });
  const path = jobs + "/" + draft.job.id;
  const plan: AllocationPlanDto = zPreviewJobAllocationPlanResponse.parse(await read(page, path + "/allocation-plan"));
  expect(plan.canActivate).toBe(true);
  await write(page, path + "/activate", {
    expectedJobVersion: plan.jobVersion, expectedRequirementRevision: plan.requirementRevision,
    reason: "Synthetic material approval.", allocations: plan.lines.map((line) => ({
      requirementId: line.requirementId, materialId: material.id, requiredQuantity: line.requiredQuantity,
      proposedAllocation: line.proposedAllocation, expectedStockVersion: line.stockVersion,
    })),
  }, 200);
  return draft.job.id;
}

test("completed and cancelled jobs show closure evidence and later reusable returns as history", async ({ page }) => {
  const key = tag();
  await signIn(page);
  const [item] = await materialSet(page, key, [{ name: "Reinforced linkage assembly", quantity: "10", precision: 0 }]);
  const completeId = await activateFixture(page, "COMPLETE-" + key, item, "5");
  const before = await reservations(page, completeId);
  const line = before.reservations.items[0];
  const issue = zPostStockIssueResponse.parse(await write(page, "/api/v1/stock/issues", { lines: [{
    kind: "reserved", materialId: item.id, jobId: completeId, requirementId: line.requirementId,
    expectedJobVersion: before.version, expectedApprovedRevision: before.currentApprovedRevision,
    quantity: "5", allocations: [{ reservationId: line.id, expectedReservationVersion: line.version, quantity: "5" }],
  }] }));
  const ready = await readiness(page, completeId);
  expect(ready.canComplete).toBe(true);
  await write(page, jobs + "/" + completeId + "/complete", {
    expectedApprovedRevision: ready.currentApprovedRevision, expectedJobVersion: ready.jobVersion, reviewToken: ready.reviewToken,
    reason: "Installation and material reconciliation recorded.", supervisorConfirmation: "Synthetic supervisor check verified.",
    installationConfirmed: true, customerHandoverConfirmed: true, materialReconciliationConfirmed: true,
    externalHandoverReference: "HANDOVER-" + key,
  }, 200);
  const closed = (await readiness(page, completeId)).closure;
  expect(closed?.reviewedMaterials[0]).toMatchObject({ grossIssued: "5", reusableReturned: "0", effectiveNetIssued: "5" });
  await write(page, "/api/v1/stock/returns", { lines: [{ issueMovementId: issue.movementIds[0], quantity: "1", reason: "Unused reusable bracket verified." }] });
  const current = await readiness(page, completeId);
  expect(current.closure).toEqual(closed);
  expect(current.materialObligationsActionable).toBe(false);
  expect(current.requirements[0]).toMatchObject({ grossIssued: "5", reusableReturned: "1", effectiveNetIssued: "4" });
  await page.goto(jobPage(completeId));
  await expect(page.getByRole("heading", { name: "Current material history" })).toBeVisible();
  await expect(readinessRow(page, item).getByRole("cell").nth(6)).toHaveText("4 " + item.unit.symbol);
  const original = page.getByRole("table", { name: "Quantities at closure" }).getByRole("row", { name: new RegExp(item.code) });
  await expect(original.getByRole("cell").nth(5)).toHaveText("5 " + item.unit.symbol);
  await expect(page.getByText("HANDOVER-" + key)).toBeVisible();
  await expect(page.getByText("Synthetic supervisor check verified.")).toBeVisible();
  await expect(page.getByText(closed!.reviewedStateToken)).toHaveCount(0);
  await capture(page, "05-historical-return-desktop", 1440, 960);

  const cancelId = await activateFixture(page, "CANCEL-" + key, item, "2");
  const review = await readiness(page, cancelId);
  await write(page, jobs + "/" + cancelId + "/cancel", {
    expectedJobVersion: review.jobVersion, expectedApprovedRevision: review.currentApprovedRevision, reviewToken: review.reviewToken,
    reason: "Synthetic job card withdrawn before issue.",
  }, 200);
  expect((await reservations(page, cancelId)).reservations.items[0]).toMatchObject({ releasedQuantity: "2", remainingQuantity: "0" });
  await page.goto(jobPage(cancelId));
  await expect(page.getByRole("heading", { name: "Original closure evidence" })).toBeVisible();
  await expect(page.getByText("Synthetic job card withdrawn before issue.")).toBeVisible();
  await expect(page.getByRole("button", { name: /cancel job|complete job|issue stock|record return/i })).toHaveCount(0);
});
