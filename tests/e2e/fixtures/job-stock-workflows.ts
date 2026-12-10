import { randomUUID } from "node:crypto";
import { setTimeout as delay } from "node:timers/promises";
import { expect, test, type Page } from "@playwright/test";
import type { AllocationPlanDto, JobDetailDto, MaterialDto } from "../../../frontend/src/lib/api/generated/types.gen";
import {
  zGetJobReadinessResponse, zGetJobReservationsResponse, zGetJobResponse, zGetStockBalanceResponse, zPreviewJobAllocationPlanResponse,
} from "../../../frontend/src/lib/api/generated/zod.gen";

const jobs = "/api/v1/jobs";
const batches = "/api/v1/opening/batches";
const password = process.env.IMS_E2E_AUTH_PASSWORD!;

async function submitSignIn(page: Page, user: string) {
  await page.goto("/login");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password", { exact: true }).fill(password);
  const [response] = await Promise.all([
    page.waitForResponse((result) => result.request().method() === "POST"
      && new URL(result.url()).pathname === "/api/v1/auth/login"),
    page.getByRole("button", { name: "Sign in", exact: true }).click(),
  ]);
  return response;
}

export async function signIn(page: Page, user = "ims-e2e-manager") {
  let response = await submitSignIn(page, user);
  if (response.status() === 429) {
    const seconds = Number(response.headers()["retry-after"]);
    expect(Number.isInteger(seconds) && seconds >= 1 && seconds <= 60, "Sign-in Retry-After").toBe(true);
    const wait = seconds * 1_000;
    const currentTest = test.info();
    currentTest.setTimeout(currentTest.timeout + wait);
    await delay(wait);
    response = await submitSignIn(page, user);
  }
  expect(response.status(), "Staff sign-in").toBe(200);
  await expect(page).toHaveURL(/\/app(?:\/|$)/, { timeout: 15_000 });
}

export async function switchUser(page: Page, user: string) {
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(page.getByRole("heading", { name: "Staff sign in" })).toBeVisible();
  await signIn(page, user);
}

export async function postCommand(page: Page, path: string, data: object, key: string = randomUUID()) {
  const csrf = await page.request.get("/api/v1/auth/csrf");
  expect(csrf.status()).toBe(200);
  return page.request.post(path, { data, headers: {
    "X-CSRF-Token": (await csrf.json()).requestToken, "Idempotency-Key": key,
  } });
}

export async function write<T>(page: Page, path: string, data: object, status: 200 | 201 = 201) {
  const response = await postCommand(page, path, data);
  expect(response.status(), path).toBe(status);
  return await response.json() as T;
}

export async function read(page: Page, path: string) {
  const response = await page.request.get(path);
  expect(response.status(), path).toBe(200);
  return await response.json() as unknown;
}

export const reservations = async (page: Page, id: string) =>
  zGetJobReservationsResponse.parse(await read(page, jobs + "/" + id + "/reservations"));
export const readiness = async (page: Page, id: string) =>
  zGetJobReadinessResponse.parse(await read(page, jobs + "/" + id + "/readiness"));

export async function expectStock(page: Page, item: MaterialDto, onHand: string, reserved: string, available: string) {
  const value = zGetStockBalanceResponse.parse(await read(page, "/api/v1/stock/balances/" + item.id));
  expect(value).toMatchObject({ onHand, reserved, available });
  return value;
}

export async function pickMaterial(page: Page, label: string, material: MaterialDto) {
  await page.getByRole("button", { name: label, exact: true }).click();
  const picker = page.getByRole("dialog", { name: "Choose " + label.toLowerCase() });
  await picker.getByRole("searchbox", { name: "Search materials" }).fill(material.code);
  await picker.getByRole("button", { name: new RegExp(material.code) }).click();
}

export async function draft(page: Page, reference: string, title: string, lines: { material: MaterialDto; quantity: string }[] = []) {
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

export async function openActivation(page: Page, id: string, reason: string) {
  await page.goto("/app/jobs/" + id);
  await page.getByRole("link", { name: "Preview allocation" }).click();
  await page.getByLabel("Activation reason").fill(reason);
}

export async function materialSet(page: Page, reference: string, names: { name: string; quantity?: string; precision: 0 | 2 | 3 }[],
  openingReviewer = "ims-e2e-reviewer") {
  const category = await write<{ id: string }>(page, "/api/v1/categories", { code: "JOB-" + reference, name: "Job verification " + reference });
  const units = new Map<number, string>();
  const materials: MaterialDto[] = [];
  for (const [index, line] of names.entries()) {
    let unit = units.get(line.precision);
    if (!unit) {
      const prefix = line.precision === 0 ? "pc" : line.precision === 2 ? "m2" : "m";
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
      await signIn(approval, openingReviewer);
      await write(approval, batches + "/" + batch.id + "/approve", {
        expectedVersion: submitted.version, signOffReference: "COUNT-" + reference, reason: "Independent synthetic count verification.",
      }, 200);
    } finally {
      await reviewer.close();
    }
  }
  return materials;
}

export async function activateFixture(page: Page, reference: string, material: MaterialDto, quantity: string) {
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
