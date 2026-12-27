import { randomBytes } from "node:crypto";
import { expect, test, type Locator, type Page } from "@playwright/test";
import { expectStock, materialSet, signIn, switchUser } from "./fixtures/job-stock-workflows";

// IMS-041 / NFR-04 / UX-T20: routine staff paths without a pointer, with a visible focus indicator and enlarged text.
// Real company devices, mobile Director approval and shared-device switching remain UAT checks.

async function tabTo(page: Page, target: Locator, limit = 80, key: "Tab" | "Shift+Tab" = "Tab") {
  await expect(target).toBeVisible();
  if (await target.evaluate(element => element === document.activeElement)) return;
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

test("look up a balance, receive stock and issue it for internal use by keyboard", async ({ page }) => {
  const tag = randomBytes(3).toString("hex").toUpperCase();
  await signIn(page, "ims-e2e-recon-operator");
  const [item] = await materialSet(page, "K" + tag,
    [{ name: "Keyboard fixture " + tag, precision: 0, quantity: "0" }], "ims-e2e-recon-reviewer");
  async function enter(target: Locator, text?: string) {
    await tabTo(page, target);
    await expect(target).toBeFocused();
    if (text === undefined) await page.keyboard.press("Enter");
    else await page.keyboard.type(text);
  }
  async function selectMaterial(label: string) {
    await enter(page.getByRole("button", { name: label, exact: true }));
    const picker = page.getByRole("dialog", { name: "Choose " + label.toLowerCase() });
    await enter(picker.getByRole("searchbox"), item.code);
    await enter(picker.getByRole("button", { name: new RegExp(item.code) }));
    await expect(picker).toBeHidden();
  }

  await page.goto("/app/inventory/balances");
  await enter(page.getByRole("searchbox", { name: "Search stock balances" }), item.code);
  await enter(page.getByRole("link", { name: item.name, exact: true }));
  await enter(page.getByRole("link", { name: "Receive stock", exact: true }));
  await enter(page.getByRole("combobox", { name: "Supplier arrangement" }));
  await expect(page.getByRole("option", { name: "Link an active supplier" })).toBeFocused();
  await page.keyboard.press("ArrowDown");
  await expect(page.getByRole("option", { name: "Supplier unavailable or not applicable" })).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.getByRole("listbox")).toBeHidden();
  await enter(page.getByLabel("Delivery reference"), "KEY-" + tag);
  await enter(page.getByLabel("Supplier exception explanation"), "Synthetic transfer from commissioning.");
  await selectMaterial("Material 1");
  await enter(page.getByLabel("Quantity 1"), "5");
  await enter(page.getByRole("button", { name: "Review receipt" }));
  await expect(page.getByRole("table", { name: "Receipt review lines" })).toContainText(item.code);
  await enter(page.getByRole("button", { name: "Post receipt", exact: true }));
  await expect(page.getByRole("heading", { name: "Receipt committed" })).toBeVisible();
  await expectStock(page, item, "5", "0", "5");

  await switchUser(page, "ims-e2e-non-job");
  await page.goto("/app/inventory/issue");
  await selectMaterial("Material");
  await enter(page.getByRole("textbox", { name: /Issue quantity/ }), "2");
  await enter(page.getByRole("textbox", { name: "Internal purpose" }), "Synthetic workshop repair.");
  await enter(page.getByRole("button", { name: "Review issue", exact: true }));
  const review = page.getByRole("alertdialog");
  await expect(review.getByRole("button", { name: "Back to form" })).toBeFocused();
  await enter(review.getByRole("button", { name: "Post issue", exact: true }));
  await expect(page.getByRole("heading", { name: "Stock issue posted" })).toBeVisible();
  await expectStock(page, item, "3", "0", "3");
});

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
