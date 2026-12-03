import { expect, test } from "@playwright/test";

test("the application loads and reaches the API on the same origin", async ({ page }) => {
  const pageResponse = await page.goto("/");
  expect(pageResponse?.ok()).toBe(true);

  const main = page.getByRole("main");
  await expect(page).toHaveURL(/\/login$/);
  await expect(main.getByRole("heading", { name: "Staff sign in" })).toBeVisible();
  await expect(main.getByRole("textbox", { name: "Username" })).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Primary navigation" })).toHaveCount(0);

  const health = await page.request.get("/health/live");
  await expect(health).toBeOK();
  expect(health.headers()["content-type"]).toContain("application/json");
  expect(await health.json()).toEqual({ status: "Healthy" });
});
