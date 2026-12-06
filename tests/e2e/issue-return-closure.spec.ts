import { randomBytes } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Locator, type Page } from "@playwright/test";
import type { JobDetailDto, MaterialDto, StockIssueResultDto } from "../../frontend/src/lib/api/generated/types.gen";
import { zGetIssueDispositionsResponse, zGetStockBalanceResponse, zPostStockIssueResponse } from "../../frontend/src/lib/api/generated/zod.gen";
import { activateFixture, materialSet, read, readiness, reservations, signIn, switchUser, write } from "./fixtures/job-stock-workflows";

const jobs = "/api/v1/jobs";
const issues = "/api/v1/stock/issues";
const returns = "/api/v1/stock/returns";
const issueScreen = "/app/inventory/issue";
const jobPath = (id: string) => "/app/jobs/" + id;
const dispositions = (id: string) => "/app/inventory/movements/" + id + "/dispositions";
const returnScreen = (id: string) => "/app/inventory/returns/" + id;
const tag = () => randomBytes(3).toString("hex").toUpperCase();
const canonical = (value: string) => value.includes(".") ? value.replace(/0+$/, "").replace(/\.$/, "") : value;

async function balance(page: Page, material: MaterialDto, expected: [string, string, string]) {
  const value = zGetStockBalanceResponse.parse(await read(page, "/api/v1/stock/balances/" + material.id));
  expect([value.onHand, value.reserved, value.available].map(canonical)).toEqual(expected);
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

async function postReturn(page: Page, id: string, quantity: string) {
  await page.goto(returnScreen(id));
  await returnForm(page, quantity);
  const dialog = await review(page, "Review return");
  await dialog.getByRole("button", { name: "Post return", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Reusable return posted" })).toBeVisible();
}

async function capture(page: Page, name: string, width: number, height: number, fullPage = true) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  const dialog = page.getByRole("alertdialog");
  if (await dialog.count()) {
    await expect.poll(async () => Math.ceil((await dialog.boundingBox())!.width)).toBeLessThan(width);
  }
  await page.evaluate(() => window.scrollTo(0, 0));
  const folder = join(test.info().config.rootDir, "test-results", "ims-025-visual");
  await mkdir(folder, { recursive: true });
  await page.screenshot({ path: join(folder, name + ".png"), fullPage, animations: "disabled" });
}

test("two-decimal mixed issues, reusable returns and ordinary job closure reconcile through the staff UI", async ({ page }) => {
  test.setTimeout(150_000);
  const key = tag();
  await signIn(page);
  const [item] = await materialSet(page, key, [{ name: "Galvanized guide rail for loading-bay shutters", quantity: "2.00", precision: 2 }]);
  const supplier = await write<{ id: string }>(page, "/api/v1/suppliers", { code: "FUL-" + key, name: "Synthetic Fulfillment Supplier " + key });
  const receive = (quantity: string, suffix: string) => write(page, "/api/v1/stock/receipts", {
    supplierId: supplier.id, deliveryReference: "FUL-" + key + "-" + suffix, lines: [{ materialId: item.id, quantity }],
  });
  await receive("2.00", "A");
  await balance(page, item, ["4", "0", "4"]);
  const first = await activateFixture(page, "FUL-A-" + key, item, "10.00");
  const activated = (await readiness(page, first)).requirements[0];
  expect([activated.approvedQuantity, activated.outstandingReserved, activated.unallocatedDemand].map((v) => canonical(v!))).toEqual(["10", "4", "6"]);
  await receive("8.00", "B");
  await balance(page, item, ["12", "4", "8"]);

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
  await balance(page, item, ["12", "4", "8"]);
  await line(page, "Issue", 1).getByRole("textbox", { name: /Reservation quantity/ }).fill("3.00");
  const draft = await review(page, "Review issue");
  await expect(draft.getByText("Reserved for job · FUL-A-" + key, { exact: true })).toBeVisible();
  await expect(draft.getByText("Unreserved for job · FUL-A-" + key, { exact: true })).toBeVisible();
  await capture(page, "01-mixed-issue-review-desktop", 1440, 980, false);
  const issued = await postIssue(page, draft);
  expect(issued.lines.map(({ kind, issuedQuantity }) => [kind, canonical(issuedQuantity)])).toEqual([["reserved", "3"], ["unreservedJob", "4"]]);
  expect(issued.consumedReservations).toHaveLength(1);
  expect(attempted).toBe(1);
  await balance(page, item, ["5", "1", "4"]);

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
  await balance(page, item, ["6", "1", "5"]);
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
  await balance(page, item, ["2", "0", "2"]);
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
  await balance(page, item, ["2", "0", "2"]);

  const second = await activateFixture(page, "FUL-B-" + key, item, "3.00");
  await balance(page, item, ["2", "2", "0"]);
  await page.goto(jobPath(second));
  await page.getByRole("link", { name: "Cancel job", exact: true }).click();
  await page.getByRole("textbox", { name: "Cancellation reason" }).fill("Synthetic order withdrawn before work started.");
  await (await review(page, "Review cancellation")).getByRole("button", { name: "Cancel job", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Original closure evidence" })).toBeVisible();
  await expect(page.getByRole("table", { name: "Reservations released at closure" })).toBeVisible();
  const unused = (await reservations(page, second)).reservations.items[0];
  expect([unused.releasedQuantity, unused.remainingQuantity].map(canonical)).toEqual(["2", "0"]);
  await balance(page, item, ["2", "0", "2"]);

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
});

test("stock-only staff issue and return without job reads, review capacity conflicts and recover the same command", async ({ page }) => {
  test.setTimeout(120_000);
  const key = tag();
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
  await stale.getByRole("button", { name: "Post return" }).click();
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
    const reply = await route.fetch();
    expect(reply.status()).toBe(201);
    if (attempts.length === 1) await route.abort();
    else {
      expect(reply.headers()["idempotency-replayed"]).toBe("true");
      await route.fulfill({ response: reply });
    }
  });
  await (await review(page, "Review return")).getByRole("button", { name: "Post return" }).click();
  await expect(page.getByText("Outcome unknown", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Retry same request" }).click();
  await expect(page.getByRole("heading", { name: "Original stock posting confirmed" })).toBeVisible();
  expect(attempts).toEqual([attempts[0], attempts[0]]);
  expect(JSON.parse(attempts[0].body!)).toEqual({ lines: [{ issueMovementId: original, quantity: "1", reason: "Usable parts passed the condition check." }] });
  await balance(page, item, ["3", "0", "3"]);
  expect((await sourceCapacity(page, original, "0")).dispositions.totalCount).toBe(2);
  expect(jobReads).toEqual([]);

  await switchUser(page, "ims-e2e-viewer");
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
  const key = tag();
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
  await nowStale.getByRole("button", { name: "Cancel job", exact: true }).click();
  await expect(page.getByText(/Job quantities changed during review/)).toBeVisible();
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
