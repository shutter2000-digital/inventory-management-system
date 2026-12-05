import { randomBytes } from "node:crypto";
import { createRequire } from "node:module";
import { fileURLToPath, pathToFileURL } from "node:url";
import { expect, test } from "@playwright/test";

type BrowserAuth = typeof import("./fixtures/auth-contract-client");
type FixtureWindow = Window & { imsAuthContract: BrowserAuth };

async function browserClientBundle(): Promise<string> {
  const require = createRequire(new URL("../../frontend/package.json", import.meta.url));
  const { build } = await import(pathToFileURL(require.resolve("vite")).href);
  const output = await build({
    configFile: false,
    logLevel: "error",
    build: {
      write: false,
      minify: false,
      lib: {
        entry: fileURLToPath(new URL("./fixtures/auth-contract-client.ts", import.meta.url)),
        name: "imsAuthContract",
        formats: ["iife"],
      },
    },
  });
  const result = Array.isArray(output) ? output[0] : output;
  const script = result.output.find((item: { type: string }) => item.type === "chunk")?.code;
  if (!script) throw new Error("Could not bundle the generated-contract client fixture.");
  return script;
}

test("generated client completes bootstrap sign-in, password change and revocable logout", async ({ page, browser, baseURL }) => {
  const script = await browserClientBundle();
  await page.route("**/__ims-auth-contract-test.html", (route) =>
    route.fulfill({ body: "<!doctype html><title>IMS contract test</title>", contentType: "text/html; charset=utf-8" }));
  await page.route("**/__ims-auth-contract-test.js", (route) =>
    route.fulfill({ body: script, contentType: "text/javascript; charset=utf-8" }));
  await page.goto("/__ims-auth-contract-test.html");
  await page.addScriptTag({ url: "/__ims-auth-contract-test.js" });

  const credentials = {
    username: process.env.IMS_E2E_AUTH_USERNAME!,
    password: process.env.IMS_E2E_AUTH_PASSWORD!,
    newPassword: "Synthetic!Updated1" + randomBytes(16).toString("hex"),
  };
  const beforeLogout = await page.evaluate(async ({ username, password, newPassword }) => {
    const auth = (window as FixtureWindow).imsAuthContract.createAuthClient();
    const csrf = await auth.getCsrf();
    const first = await auth.login({ username, password });
    const restricted = await auth.getCurrentSession();
    const changed = await auth.changePassword({ currentPassword: password, newPassword });
    const afterChange = await auth.getCurrentSession().then(() => null,
      (error: { status?: number }) => error.status);
    const signedIn = await auth.login({ username, password: newPassword });
    const current = await auth.getCurrentSession();

    // Expose only the live test instance. Cookie and token values stay out of the test report.
    Object.defineProperty(window, "imsAuthContractSession", { value: auth });
    return { csrfIssued: csrf.requestToken.length > 0, first, restricted, changed, afterChange, signedIn, current };
  }, credentials);
  expect(beforeLogout.csrfIssued).toBe(true);
  expect(beforeLogout.first.mustChangePassword).toBe(true);
  expect(beforeLogout.restricted).toEqual(beforeLogout.first);
  expect(beforeLogout.restricted.permissions).toEqual([]);
  expect(beforeLogout.changed).toEqual({ requiresSignIn: true });
  expect(beforeLogout.afterChange).toBe(401);
  expect(beforeLogout.signedIn).toEqual(beforeLogout.current);
  expect(beforeLogout.current.mustChangePassword).toBe(false);
  expect(beforeLogout.current.roles).toEqual(["SYSTEM_ADMIN"]);
  expect(beforeLogout.current.permissions).toEqual([
    "audit.security.read", "users.create", "users.password.reset", "users.read", "users.roles.assign", "users.status.manage",
  ]);

  const cookies = await page.context().cookies();
  const session = cookies.find(({ name }) => name === "ims-local-session" || name === "ims-dev-session");
  if (!session?.httpOnly) throw new Error("Expected a browser-managed local HttpOnly session.");
  const afterLogout = await page.evaluate(async () => {
    const browser = window as Window & { imsAuthContractSession: ReturnType<BrowserAuth["createAuthClient"]> };
    const auth = browser.imsAuthContractSession;
    const result = await auth.logout();
    const status = await auth.getCurrentSession().then(() => null, (error: { status?: number }) => error.status);
    return { empty: result === undefined, status };
  });
  expect(afterLogout).toEqual({ empty: true, status: 401 });

  const replay = await browser.newContext({ baseURL });
  try {
    await replay.addCookies([session]);
    const response = await replay.request.get("/api/v1/auth/me");
    expect(response.status()).toBe(401);
    expect((await response.json()).code).toBe("auth.required");
  } finally {
    await replay.close();
  }
});
