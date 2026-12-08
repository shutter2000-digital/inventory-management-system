import { randomUUID } from "node:crypto";
import { expect, test, type Page } from "@playwright/test";

const verify = expect.configure({ timeout: 15_000 });
const newPassword = () => "Synthetic!Password1-" + randomUUID();

async function signIn(page: Page, username: string, password: string) {
  await page.goto("/login");
  await page.getByLabel("Username").fill(username);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
}

async function createLink(admin: Page) {
  await admin.getByRole("button", { name: "Create demo password link" }).click();
  const dialog = admin.getByRole("dialog", { name: "Create demo password link" });
  await dialog.getByRole("checkbox", { name: "I verified the synthetic staff identity" }).check();
  await dialog.getByRole("button", { name: "Create link" }).click();
  const link = await dialog.getByLabel("Demo password link").inputValue();
  await dialog.getByRole("button", { name: "Close" }).click();
  return link;
}

async function submitPassword(page: Page, link: string, password: string) {
  await page.goto(link);
  await page.getByLabel("New password", { exact: true }).fill(password);
  await page.getByLabel("Confirm new password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Save password" }).click();
}

async function completeTemporaryPassword(page: Page, username: string, temporary: string) {
  const password = newPassword();
  await signIn(page, username, temporary);
  await verify(page).toHaveURL(/\/app\/change-password$/);
  await page.getByLabel("Current password", { exact: true }).fill(temporary);
  await page.getByLabel("New password", { exact: true }).fill(password);
  await page.getByLabel("Confirm new password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Save password" }).click();
  await verify(page).toHaveURL(/\/login$/);
  await signIn(page, username, password);
  await verify(page).toHaveURL(/\/app$/);
}

async function approve(manager: Page, accountId: string, addRole: boolean) {
  await manager.goto("/app/demo/role-approval");
  await manager.getByLabel("Demo account ID").fill(accountId);
  await manager.getByRole("button", { name: "Review account" }).click();
  await verify(manager.getByRole("heading", { name: /Demo Staff/ })).toBeVisible();
  await manager.getByRole("checkbox", { name: "Staff Viewer", exact: true }).setChecked(addRole);
  await manager.getByLabel("Reason").fill(addRole ? "Demo approved catalogue access" : "Demo staff moved off inventory");
  await manager.getByRole("button", { name: "Approve role set" }).click();
  return manager.getByLabel("Role approval code").inputValue();
}

async function apply(page: Page, proof: string, label: string) {
  const dialog = page.getByRole("dialog", { name: "Apply demo role approval" });
  if (!(await dialog.isVisible())) await page.getByRole("button", { name: "Apply demo role approval" }).click();
  await dialog.getByLabel("Role approval code").fill(proof);
  await dialog.getByRole("button", { name: "Review approval" }).click();
  await verify(dialog.getByText("demo-approver", { exact: true })).toBeVisible();
  await verify(dialog.getByText(label, { exact: true })).toBeVisible();
  await dialog.getByRole("button", { name: "Apply approved roles" }).click();
  await verify(dialog).toBeHidden();
}

test("a synthetic account enrolls, receives independent role changes, and resets", async ({ page, browser }) => {
  test.setTimeout(90_000);
  const administrator = process.env.IMS_E2E_AUTH_USERNAME!;
  const temporary = process.env.IMS_E2E_AUTH_PASSWORD!;
  await completeTemporaryPassword(page, administrator, temporary);

  const username = "demo-" + randomUUID().slice(0, 8);
  await page.goto("/app/admin/users");
  await page.getByRole("button", { name: "Create account", exact: true }).click();
  const create = page.getByRole("dialog", { name: "Create account" });
  await create.getByLabel("Username").fill(username);
  await create.getByLabel("Display name").fill("Demo Staff");
  await create.getByLabel("Reason").fill("Synthetic staff record");
  await create.getByRole("button", { name: "Confirm create account" }).click();
  await verify(page.getByRole("heading", { name: "Demo Staff" })).toBeVisible();

  const staffContext = await browser.newContext({ baseURL: process.env.IMS_E2E_BASE_URL });
  const managerContext = await browser.newContext({ baseURL: process.env.IMS_E2E_BASE_URL });
  try {
    const manager = await managerContext.newPage();
    await completeTemporaryPassword(manager, "demo-approver", temporary);
    const staff = await staffContext.newPage();
    const enrolledPassword = newPassword();
    await submitPassword(staff, await createLink(page), enrolledPassword);
    await verify(staff.getByRole("status")).toContainText("Password saved");
    await page.getByRole("button", { name: "Refresh" }).click();
    await verify(page.getByText("No change required")).toBeVisible();
    await page.getByRole("button", { name: "Activate account" }).click();
    const status = page.getByRole("dialog", { name: "Activate account" });
    await status.getByLabel("Reason").fill("Synthetic credential enrolled");
    await status.getByRole("button", { name: "Confirm activate account" }).click();
    await verify(page.getByText("Active", { exact: true })).toBeVisible();

    await signIn(staff, username, enrolledPassword);
    await verify(staff).toHaveURL(/\/app$/);
    await page.getByRole("button", { name: "Apply demo role approval" }).click();
    const approval = page.getByRole("dialog", { name: "Apply demo role approval" });
    const accountId = await approval.getByLabel("Demo account ID").inputValue();
    await approval.getByLabel("Role approval code").fill("forged-code");
    await approval.getByRole("button", { name: "Review approval" }).click();
    await verify(approval.getByText("A current independent approval for this account is required.")).toBeVisible();

    const adminCsrf = await page.request.get("/api/v1/auth/csrf");
    const { requestToken: adminToken } = await adminCsrf.json();
    const selfApproved = await page.request.post(`/api/v1/auth/demo-roles/${accountId}/approve`, {
      headers: { "X-CSRF-Token": adminToken },
      data: { expectedVersion: "1", roleCodes: ["STAFF_VIEWER"], reason: "Attempt without Management Approver authority" },
    });
    verify(selfApproved.status()).toBe(403);

    const added = await approve(manager, accountId, true);
    const stale = await approve(manager, accountId, true);
    const managerAccount = await manager.request.get("/api/v1/auth/me");
    const { userId: managerId } = await managerAccount.json();
    const attemptedOperatorReset = await page.request.post(`/api/v1/auth/demo-credentials/${managerId}/issue`, {
      headers: { "X-CSRF-Token": adminToken }, data: { identityVerified: true },
    });
    verify(attemptedOperatorReset.status()).toBe(404);
    const managerCsrf = await manager.request.get("/api/v1/auth/csrf");
    const { requestToken: managerToken } = await managerCsrf.json();
    const selfApplied = await manager.request.post(`/api/v1/auth/demo-roles/${accountId}/apply`, {
      headers: { "X-CSRF-Token": managerToken }, data: { proof: added },
    });
    verify(selfApplied.status()).toBe(403);
    await apply(page, added, "Staff Viewer");
    await verify(page.getByRole("list", { name: "Assigned roles" })).toContainText("Staff Viewer");
    const roleSession = await staff.request.get("/api/v1/auth/me");
    verify(roleSession.status()).toBe(401);
    const staleApply = await page.request.post(`/api/v1/auth/demo-roles/${accountId}/apply`, {
      headers: { "X-CSRF-Token": adminToken }, data: { proof: stale },
    });
    verify(staleApply.status()).toBe(409);
    const retried = await page.request.post(`/api/v1/auth/demo-roles/${accountId}/apply`, {
      headers: { "X-CSRF-Token": adminToken }, data: { proof: added },
    });
    verify(retried.status()).toBe(200);
    verify(retried.headers()["idempotency-replayed"]).toBe("true");
    await signIn(staff, username, enrolledPassword);
    await verify(staff).toHaveURL(/\/app$/);
    await apply(page, await approve(manager, accountId, false), "No roles");
    await verify(page.getByText("No roles assigned")).toBeVisible();
    const removedSession = await staff.request.get("/api/v1/auth/me");
    verify(removedSession.status()).toBe(401);
    await signIn(staff, username, enrolledPassword);
    await verify(staff).toHaveURL(/\/app$/);

    const reset = await createLink(page);
    const recoveredPassword = newPassword();
    await submitPassword(staff, reset, recoveredPassword);
    await verify(staff.getByRole("status")).toContainText("Password saved");
    await staff.goto("/login");
    await submitPassword(staff, reset, newPassword());
    await verify(staff.getByText("This credential link is invalid or expired.")).toBeVisible();
    await signIn(staff, username, recoveredPassword);
    await verify(staff).toHaveURL(/\/app$/);
  } finally {
    await staffContext.close();
    await managerContext.close();
  }
});
