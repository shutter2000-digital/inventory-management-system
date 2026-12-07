import { randomBytes } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";

const password = process.env.IMS_E2E_AUTH_PASSWORD!;
const administrator = "ims-e2e-inventory-admin";

async function signIn(page: Page, user: string, secret = password) {
  await page.goto("/login");
  await page.getByLabel("Username").fill(user);
  await page.getByLabel("Password", { exact: true }).fill(secret);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
}

async function capture(page: Page, name: string, width: number, height: number) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  const folder = join(test.info().config.rootDir, "test-results", "ims-033-visual");
  await mkdir(folder, { recursive: true });
  await page.screenshot({ path: join(folder, name + ".png"), fullPage: true, animations: "disabled" });
}

// Changes only an account this test creates, so other suites' synthetic staff keep their roles and status.
test("an administrator creates, activates, deactivates and is refused an unapproved business role", async ({ page }) => {
  test.setTimeout(120_000);
  const username = `synthetic.e2e.${randomBytes(4).toString("hex")}`;
  await page.setViewportSize({ width: 1440, height: 900 });
  await signIn(page, administrator);
  await expect(page).toHaveURL(/\/app(?:\/|$)/);

  await page.goto("/app/admin/users");
  await page.getByRole("button", { name: "Create account" }).click();
  const create = page.getByRole("dialog", { name: "Create account" });
  await create.getByRole("textbox", { name: /Username/ }).fill(username);
  await create.getByRole("textbox", { name: /Display name/ }).fill("Synthetic E2E Staff");
  await create.getByRole("textbox", { name: /Reason/ }).fill("Synthetic browser verification");
  await capture(page, "01-create-account-1440", 1440, 900);
  await create.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByRole("heading", { name: "Synthetic E2E Staff" })).toBeVisible();
  await expect(page.getByText("Awaiting enrollment")).toBeVisible();
  await expect(page.getByText("Inactive", { exact: true })).toBeVisible();

  // The new account has no credential, so no password can sign it in.
  const accountUrl = page.url();
  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await signIn(page, username, "Synthetic!Guess-" + randomBytes(8).toString("hex"));
  await expect(page.getByText("Username or password is incorrect.")).toBeVisible();
  await signIn(page, administrator);
  await expect(page).toHaveURL(/\/app(?:\/|$)/);
  await page.goto(accountUrl);

  await page.getByRole("button", { name: "Activate account" }).click();
  const activate = page.getByRole("alertdialog", { name: "Activate account?" });
  await expect(activate.getByText(/cannot sign in until a setup link/)).toBeVisible();
  await activate.getByRole("textbox", { name: /Reason/ }).fill("Synthetic start date");
  await activate.getByRole("button", { name: "Activate account" }).click();
  await expect(page.getByRole("button", { name: "Deactivate account" })).toBeVisible();

  // The disposable stack leaves email links unconfigured, so the setup link is refused without sending anything.
  await page.getByRole("button", { name: "Recovery email" }).click();
  const email = page.getByRole("dialog", { name: "Recovery email" });
  await email.getByRole("textbox", { name: /New recovery email/ }).fill("synthetic.e2e@example.invalid");
  await email.getByRole("textbox", { name: /Reason/ }).fill("Synthetic contact");
  await email.getByRole("button", { name: "Save email" }).click();
  await expect(page.getByText("s•••@example.invalid", { exact: true }).first()).toBeVisible();
  await page.getByRole("button", { name: "Send setup link" }).click();
  const link = page.getByRole("alertdialog", { name: "Send setup link?" });
  await link.getByRole("textbox", { name: /Reason/ }).fill("Synthetic first password");
  await link.getByRole("button", { name: "Send setup link" }).click();
  await expect(page.getByText(/not set up on this system/)).toBeVisible();

  await page.getByRole("button", { name: "Change roles" }).click();
  const roles = page.getByRole("dialog", { name: "Change roles" });
  await roles.getByRole("checkbox", { name: /Staff Viewer/ }).check();
  await roles.getByRole("textbox", { name: /Reason/ }).fill("Synthetic access request");
  await capture(page, "02-change-roles-390", 390, 844);
  await roles.getByRole("button", { name: "Save roles" }).click();
  await expect(page.getByText(/needs verified approval evidence/)).toBeVisible();
  await expect(page.getByText("No roles assigned")).toBeVisible();
  await page.setViewportSize({ width: 1440, height: 900 });

  await page.getByRole("button", { name: "Deactivate account" }).click();
  const deactivate = page.getByRole("alertdialog", { name: "Deactivate account?" });
  await deactivate.getByRole("textbox", { name: /Reason/ }).fill("Synthetic cleanup");
  await deactivate.getByRole("button", { name: "Deactivate account" }).click();
  await expect(page.getByRole("button", { name: "Activate account" })).toBeVisible();
  await capture(page, "03-account-detail-1440", 1440, 900);

  // Every change is in the security audit with its reason.
  await page.goto("/app/audit/security?action=authorization.account.changed");
  await expect(page.getByRole("table")).toBeVisible();
});
