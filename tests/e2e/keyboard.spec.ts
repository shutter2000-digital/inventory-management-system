import { expect, test, type Locator, type Page } from "@playwright/test";

// IMS-041 / NFR-04 / UX-T20: routine staff paths without a pointer, with a visible focus indicator and enlarged text.
// Real company devices, mobile Director approval and shared-device switching remain UAT checks.

async function tabTo(page: Page, target: Locator, limit = 80, key: "Tab" | "Shift+Tab" = "Tab") {
  for (let presses = 0; presses < limit; presses++) {
    await page.keyboard.press(key);
    if (await target.evaluate((element) => element === document.activeElement).catch(() => false)) return;
  }
  const active = await page.evaluate(() => {
    const element = document.activeElement;
    return element ? `${element.tagName} ${element.getAttribute("aria-label") ?? element.textContent?.trim().slice(0, 40) ?? ""}` : "none";
  });
  throw new Error(`Focus did not reach the target within ${limit} ${key} presses; focus is on ${active}.`);
}

async function expectVisibleFocus(target: Locator) {
  await expect(target).toBeFocused();
  const indicator = await target.evaluate((element) => {
    const style = getComputedStyle(element);
    return (style.outlineStyle !== "none" && parseFloat(style.outlineWidth) > 0) || style.boxShadow !== "none"
      || style.borderColor !== getComputedStyle(element.parentElement ?? element).borderColor || style.textDecorationLine.includes("underline");
  });
  expect(indicator, "focused control shows a visible indicator").toBe(true);
}

async function fitsWidth(page: Page, width: number) {
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
}

test("staff sign in, skip to content, reach reports and change a filter by keyboard alone", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto("/login");
  const username = page.getByLabel("Username");
  await tabTo(page, username, 10);
  // A rarely used reporting account keeps the shared accounts under the per-account sign-in limit.
  await page.keyboard.type("ims-e2e-recon-reviewer");
  const password = page.getByLabel("Password", { exact: true });
  await tabTo(page, password, 5);
  await page.keyboard.type(process.env.IMS_E2E_AUTH_PASSWORD!);
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/app$/);

  // The app moves focus into the page content after navigation, so earlier controls are reached backwards.
  const skip = page.getByRole("link", { name: "Skip to content" });
  await tabTo(page, skip, 80, "Shift+Tab");
  await expect(skip).toBeVisible();
  await page.keyboard.press("Enter");
  await expect(page.locator("#main-content")).toBeFocused();

  const reports = page.getByRole("navigation", { name: "Primary navigation" }).getByRole("link", { name: "Reports", exact: true });
  await tabTo(page, reports, 80, "Shift+Tab");
  await expectVisibleFocus(reports);
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { name: "Inventory reports" })).toBeVisible();

  const level = page.getByRole("combobox", { name: "Stock level" });
  await tabTo(page, level);
  await expectVisibleFocus(level);
  await page.keyboard.press("Enter");
  await expect(page.getByRole("listbox")).toBeVisible();
  await expect(page.getByRole("option", { name: "All stock levels" })).toBeFocused();
  await page.keyboard.press("ArrowDown");
  await expect(page.getByRole("option", { name: "Low stock" })).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/lowStock=low/);
  await expect(level).toBeFocused();

  // WCAG 1.4.4 / 1.4.10: 200% text at desktop width and a 320 CSS px viewport (400% zoom) without horizontal scrolling.
  await page.evaluate(() => { document.documentElement.style.fontSize = "200%"; });
  await fitsWidth(page, 1280);
  await expect(page.getByRole("heading", { name: "Inventory reports" })).toBeVisible();
  await page.evaluate(() => { document.documentElement.style.fontSize = ""; });
  await page.setViewportSize({ width: 320, height: 640 });
  await fitsWidth(page, 320);
  await expect(page.getByRole("heading", { name: "Inventory reports" })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Stock level" })).toBeVisible();
});
