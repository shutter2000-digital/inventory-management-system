import { randomBytes } from "node:crypto";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { expect, test, type Page } from "@playwright/test";

const username = process.env.IMS_E2E_AUTH_USERNAME!;
const password = process.env.IMS_E2E_AUTH_PASSWORD!;

async function fillSignIn(page: Page, user: string, secret: string) {
  await page.getByRole("textbox", { name: "Username" }).fill(user);
  await page.getByLabel("Password", { exact: true }).fill(secret);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
}

async function checkReflow(page: Page, width: number, height: number) {
  await page.setViewportSize({ width, height });
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
}

async function capture(page: Page, name: string) {
  const directory = join(test.info().config.rootDir, "test-results", "ims-010-visual");
  await mkdir(directory, { recursive: true });
  await page.screenshot({ path: join(directory, name + ".png"), fullPage: true, animations: "disabled" });
}

async function verifyLightThemeContrast(page: Page) {
  const ratios = await page.evaluate(() => {
    const canvas = document.createElement("canvas");
    canvas.width = canvas.height = 1;
    const context = canvas.getContext("2d")!;
    const styles = getComputedStyle(document.documentElement);
    function luminance(token: string) {
      context.clearRect(0, 0, 1, 1);
      context.fillStyle = styles.getPropertyValue("--" + token).trim();
      context.fillRect(0, 0, 1, 1);
      const [red, green, blue] = Array.from(context.getImageData(0, 0, 1, 1).data).map((component) => {
        const channel = component / 255;
        return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
      });
      return 0.2126 * red + 0.7152 * green + 0.0722 * blue;
    }
    function contrast(first: string, second: string) {
      const a = luminance(first);
      const b = luminance(second);
      return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
    }
    return {
      mutedText: contrast("muted-foreground", "muted"),
      actionText: contrast("primary-foreground", "primary"),
      fieldBorder: contrast("input", "card"),
      focusOutline: contrast("ring", "background"),
    };
  });
  expect(ratios.mutedText).toBeGreaterThanOrEqual(4.5);
  expect(ratios.actionText).toBeGreaterThanOrEqual(4.5);
  expect(ratios.fieldBorder).toBeGreaterThanOrEqual(3);
  expect(ratios.focusOutline).toBeGreaterThanOrEqual(3);
}

test("staff signs in, changes the temporary password and signs out of a protected workspace", async ({ page, browser, baseURL }) => {
  await checkReflow(page, 1440, 900);
  await page.goto("/");
  await expect(page).toHaveURL(/\/login$/);
  const signIn = page.getByRole("heading", { name: "Staff sign in" });
  await expect(signIn).toBeVisible();
  await verifyLightThemeContrast(page);
  await expect(page.locator("img")).toHaveJSProperty("complete", true);
  await expect.poll(() => page.locator("img").evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0);
  await capture(page, "01-desktop-login-1440");
  await checkReflow(page, 390, 844);
  await expect(page.getByLabel("Password", { exact: true })).toBeVisible();
  await expect(page.locator("img")).toBeHidden();
  await capture(page, "02-mobile-login-390");
  await page.evaluate(() => { document.documentElement.style.fontSize = "200%"; });
  await checkReflow(page, 390, 844);
  await expect(page.getByRole("button", { name: "Sign in", exact: true })).toBeVisible();
  await page.evaluate(() => { document.documentElement.style.fontSize = ""; });
  await checkReflow(page, 768, 900);
  await expect(page.locator("img")).toBeVisible();
  await capture(page, "03-tablet-login-768");
  await checkReflow(page, 320, 640);
  await expect(page.getByRole("button", { name: "Sign in", exact: true })).toBeVisible();
  await checkReflow(page, 1280, 720);

  await fillSignIn(page, username, "Synthetic!Incorrect" + randomBytes(8).toString("hex"));
  await expect(page.getByText("Username or password is incorrect.")).toBeVisible();
  await expect(page.getByLabel("Password", { exact: true })).toBeEmpty();
  await fillSignIn(page, username, password);
  await expect(page).toHaveURL(/\/app\/change-password$/);
  await expect(page.getByRole("heading", { name: "Set a new password" })).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Primary navigation" })).toHaveCount(0);
  await page.goto("/app/reports");
  await expect(page).toHaveURL(/\/app\/change-password$/);
  await capture(page, "04-mandatory-change-1280");

  const updated = "Synthetic!Changed1" + randomBytes(16).toString("hex");
  await page.getByLabel("Current password", { exact: true }).fill(password);
  await page.getByLabel("New password", { exact: true }).fill(updated);
  await page.getByLabel("Confirm new password", { exact: true }).fill(updated);
  await page.getByRole("button", { name: "Save password" }).click();
  await expect(page.getByText("Password changed. Sign in with your new password.")).toBeVisible();
  await expect(page).toHaveURL(/\/login$/);
  await fillSignIn(page, username, updated);

  const workspace = page.getByRole("heading", { name: /Welcome, Synthetic/ });
  await expect(workspace).toBeVisible();
  await checkReflow(page, 1024, 768);
  const nav = page.getByRole("navigation", { name: "Primary navigation" });
  await expect(nav.getByRole("link", { name: "Workspace" })).toHaveAttribute("aria-current", "page");
  await expect(nav.getByRole("link", { name: "My account" })).toBeVisible();
  await expect(nav.getByRole("link", { name: "Users and roles" })).toHaveCount(0);
  await expect(nav.getByRole("link", { name: "Design system" })).toHaveCount(0);
  await capture(page, "05-workspace-1024");

  const toggle = page.getByRole("button", { name: "Toggle sidebar" });
  await toggle.click();
  await expect(toggle).toHaveAttribute("aria-expanded", "false");
  await capture(page, "06-sidebar-icon-rail-1024");
  await toggle.click();
  await checkReflow(page, 390, 844);
  // The sidebar switches to its mobile sheet on a media-query change; activating the toggle before that
  // re-render would collapse the desktop sidebar instead of opening the navigation dialog.
  await expect(toggle).toHaveAttribute("aria-haspopup", "dialog");
  await toggle.focus();
  await page.keyboard.press("Enter");
  const mobileNav = page.getByRole("dialog", { name: "Navigation" });
  await expect(mobileNav.getByRole("link", { name: "My account" })).toBeVisible();
  await capture(page, "07-mobile-navigation-390");
  await page.keyboard.press("Escape");
  await expect(mobileNav).toHaveCount(0);
  await expect(toggle).toBeFocused();

  await checkReflow(page, 1280, 720);
  await page.getByRole("button", { name: "Account menu" }).click();
  await expect(page.getByRole("menu").getByText("System Administrator")).toBeVisible();
  await capture(page, "08-account-menu-1280");
  await page.getByRole("menuitem", { name: "Account summary" }).click();
  await expect(page.getByRole("heading", { name: "My account" })).toBeVisible();
  await expect(page.getByText(username, { exact: true })).toBeVisible();
  await expect(page.getByRole("link", { name: "Change password" })).toBeVisible();
  await page.getByRole("link", { name: "Change password" }).click();
  await expect(page.getByRole("heading", { name: "Change password" })).toBeVisible();
  await page.getByRole("link", { name: "Back to account" }).click();
  await expect(page.getByRole("heading", { name: "My account" })).toBeVisible();
  await capture(page, "09-account-summary-1280");

  await page.goto("/app/inventory/balances");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await capture(page, "10-access-denied-1280");
  await page.getByRole("link", { name: "Return to workspace" }).click();
  await expect(page).toHaveURL(/\/app$/);
  await expect(workspace).toBeVisible();
  await page.reload();
  await expect(workspace).toBeVisible();
  const tab = await page.context().newPage();
  await tab.goto("/app/account");
  await expect(tab.getByRole("heading", { name: "My account" })).toBeVisible();
  const cookies = await page.context().cookies();
  const prior = cookies.find((cookie) => cookie.httpOnly && ["ims-local-session", "ims-dev-session"].includes(cookie.name));
  if (!prior) throw new Error("The real HttpOnly staff cookie was missing.");

  await page.getByRole("button", { name: "Account menu" }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(signIn).toBeVisible();
  await expect(tab.getByRole("heading", { name: "Staff sign in" })).toBeVisible();
  await page.goto("/app/account");
  await expect(signIn).toBeVisible();
  await page.goBack();
  await expect(signIn).toBeVisible();
  const stale = await browser.newContext({ baseURL });
  try {
    await stale.addCookies([prior]);
    const stalePage = await stale.newPage();
    await stalePage.goto("/app/account");
    await expect(stalePage.getByRole("heading", { name: "Staff sign in" })).toBeVisible();
    await expect(stalePage.getByRole("heading", { name: "My account" })).toHaveCount(0);
  } finally {
    await stale.close();
  }
});

test("Operational Viewer is limited to lookup capabilities and hidden modules", async ({ page }) => {
  await page.goto("/login");
  await fillSignIn(page, "ims-e2e-operational", password);
  await expect(page.getByRole("heading", { name: "Material lookup" })).toBeVisible();
  await expect(page.getByText(/active material names, codes and base units/)).toBeVisible();
  await expect(page.getByRole("link", { name: "Materials", exact: true })).toBeVisible();
  await page.goto("/app/suppliers");
  await expect(page.getByRole("heading", { name: "Access denied" })).toBeVisible();
  await page.goto("/app/inventory/balances");
  await expect(page.getByRole("heading", { name: "Stock availability" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Stock movements" })).toHaveCount(0);
});

test("combined roles reflect effective grants without exposing planned pages", async ({ page }) => {
  await page.goto("/login");
  await fillSignIn(page, "ims-e2e-combined", password);
  await expect(page.getByRole("heading", { name: "Inventory modules" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Reports" })).toHaveCount(0);
  await page.goto("/app/reports");
  await expect(page.getByRole("heading", { name: "Page unavailable" })).toBeVisible();
  await page.goto("/app/account");
  await expect(page.getByText("Operational Viewer", { exact: true })).toBeVisible();
  await expect(page.getByText("Staff Viewer", { exact: true })).toBeVisible();
});

test("session verification is recoverable while a protected URL waits", async ({ page }) => {
  let release!: () => void;
  const wait = new Promise<void>((resolve) => { release = resolve; });
  await page.route("**/api/v1/auth/me", async (route) => {
    await wait;
    await route.abort("connectionfailed");
  });
  await page.goto("/app/account");
  await expect(page.getByText("Verifying your session…")).toBeVisible();
  await capture(page, "11-session-loading");
  release();
  await expect(page.getByRole("heading", { name: "Session unavailable" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "My account" })).toHaveCount(0);
  await capture(page, "12-session-unavailable");
  await page.unroute("**/api/v1/auth/me");
  await page.getByRole("button", { name: "Check session" }).click();
  await expect(page.getByRole("heading", { name: "Staff sign in" })).toBeVisible();
});
