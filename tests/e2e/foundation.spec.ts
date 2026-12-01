import { expect, test } from "@playwright/test";

test("the application loads and reaches the API on the same origin", async ({ page }) => {
  const pageResponse = await page.goto("/");
  expect(pageResponse?.ok()).toBe(true);

  const main = page.getByRole("main");
  await expect(main.getByRole("heading", { name: "Inventory Management System" })).toBeVisible();
  await expect(main.getByText("API reachable", { exact: true })).toBeVisible();

  const health = await page.request.get("/health/live");
  await expect(health).toBeOK();
  expect(health.headers()["content-type"]).toContain("application/json");
  expect(await health.json()).toEqual({ status: "Healthy" });
});
