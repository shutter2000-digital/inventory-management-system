import { randomUUID } from "node:crypto";
import { expect, test } from "@playwright/test";

test("administrator creates an inactive account while role editing and recovery are unavailable", async ({ page }) => {
  const username = "ims-e2e-draft-" + randomUUID().slice(0, 8);
  const displayName = "Synthetic staff draft " + username.slice(-8);

  await page.goto("/login");
  await page.getByLabel("Username").fill("ims-e2e-inventory-admin");
  await page.getByLabel("Password", { exact: true }).fill(process.env.IMS_E2E_AUTH_PASSWORD!);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await expect(page).toHaveURL(/\/app$/);
  await page.goto("/app/admin/users");
  await page.getByRole("button", { name: "Create account", exact: true }).click();
  const create = page.getByRole("dialog", { name: "Create account" });
  await create.getByLabel("Username").fill(username);
  await create.getByLabel("Display name").fill(displayName);
  await create.getByLabel("Reason").fill("Synthetic approved staff record");
  await create.getByRole("button", { name: "Confirm create account" }).click();
  await expect(page.getByRole("heading", { name: displayName })).toBeVisible();
  await expect(page.getByText("Inactive", { exact: true })).toBeVisible();
  await expect(page.getByText("No roles assigned")).toBeVisible();

  await page.getByRole("button", { name: "Activate account", exact: true }).click();
  const status = page.getByRole("dialog", { name: "Activate account" });
  await status.getByLabel("Reason").fill("Synthetic activation check");
  await status.getByRole("button", { name: "Confirm activate account" }).click();
  await expect(status.getByText("This account needs approved credential enrollment before it can be activated.")).toBeVisible();
  await status.getByRole("button", { name: "Cancel" }).click();
  await expect(page.getByText("Inactive", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: /change roles|reset password|send password link/i })).toHaveCount(0);
});
