import { describe, expect, expectTypeOf, it, vi } from "vitest"
import { createAuthClient } from "@/lib/api/auth-client"
import type { SessionDto } from "@/lib/api/generated/types.gen"

const staff: SessionDto = {
  userId: "52ee8764-b968-4a68-b422-64f6c9628352",
  username: "synthetic",
  displayName: "Synthetic Staff",
  roles: ["SYSTEM_ADMIN"],
  permissions: [],
  mustChangePassword: true,
}
const credentials = { username: "synthetic", password: "Synthetic!Temp1" }
const token = (requestToken: string) => Response.json({ requestToken })

describe("typed staff client", () => {
  it("shares bootstrap, encodes credentials and refreshes tokens across identity changes", async () => {
    const tokens = ["anonymous", "restricted", "after-password", "signed-in", "signed-out"]
    const calls: Array<[string, RequestInit]> = []
    const noContent = new Response(null, { status: 204 })
    const parseLogout = vi.spyOn(noContent, "json")
    const fetch = vi.fn(async (path: string, request: RequestInit) => {
      calls.push([path, request])
      switch (path) {
        case "/api/v1/auth/csrf": return token(tokens.shift()!)
        case "/api/v1/auth/login": return Response.json(staff)
        case "/api/v1/auth/me": return Response.json(staff)
        case "/api/v1/auth/change-password": return Response.json({ requiresSignIn: true })
        case "/api/v1/auth/logout": return noContent
        default: throw new Error("Unexpected request")
      }
    })
    vi.stubGlobal("fetch", fetch)
    const client = createAuthClient()
    expectTypeOf(client.login).returns.toEqualTypeOf<Promise<SessionDto>>()

    const [first, duplicate] = await Promise.all([client.getCsrf(), client.getCsrf()])
    expect(first).toEqual({ requestToken: "anonymous" })
    expect(duplicate).toEqual(first)
    expect(fetch).toHaveBeenCalledTimes(1)
    await expect(client.login(credentials)).resolves.toEqual(staff)
    await expect(client.getCurrentSession()).resolves.toEqual(staff)
    await expect(client.changePassword({ currentPassword: credentials.password, newPassword: "Synthetic!New1" }))
      .resolves.toEqual({ requiresSignIn: true })
    await client.login({ ...credentials, password: "Synthetic!New1" })
    await expect(client.logout()).resolves.toBeUndefined()
    await expect(client.getCsrf()).resolves.toEqual({ requestToken: "signed-out" })

    const writes = calls.filter(([, request]) => request.method === "POST")
    expect(writes.map(([, request]) => new Headers(request.headers).get("X-CSRF-Token")))
      .toEqual(["anonymous", "restricted", "after-password", "signed-in"])
    expect(writes[0][1].body).toBe(JSON.stringify(credentials))
    expect(new Headers(writes[0][1].headers).get("Content-Type")).toBe("application/json")
    expect(writes.every(([, request]) => !new Headers(request.headers).has("Idempotency-Key"))).toBe(true)
    expect(parseLogout).not.toHaveBeenCalled()
  })

  it("does not let a late bootstrap restore a superseded token", async () => {
    let respond!: (response: Response) => void
    const old = new Promise<Response>((resolve) => { respond = resolve })
    const fetch = vi.fn().mockReturnValueOnce(old).mockResolvedValueOnce(token("current"))
    vi.stubGlobal("fetch", fetch)
    const client = createAuthClient()

    const stale = client.getCsrf()
    const rejection = expect(stale).rejects.toMatchObject({ code: "client.csrfStale" })
    await expect(client.refreshCsrf()).resolves.toEqual({ requestToken: "current" })
    respond(token("previous"))
    await rejection
    await expect(client.getCsrf()).resolves.toEqual({ requestToken: "current" })
    expect(fetch).toHaveBeenCalledTimes(2)
  })

  it("cancels one bootstrap waiter while a second caller can still use the response", async () => {
    let respond!: (response: Response) => void
    const delayed = new Promise<Response>((resolve) => { respond = resolve })
    const fetch = vi.fn().mockReturnValue(delayed)
    vi.stubGlobal("fetch", fetch)
    const client = createAuthClient()
    const controller = new AbortController()
    const reason = new DOMException("Stop waiting for the token.", "AbortError")
    const waiter = client.getCsrf(controller.signal)
    const pending = client.getCsrf()
    const rejection = expect(waiter).rejects.toBe(reason)
    controller.abort(reason)
    await rejection
    respond(token("shared"))
    await expect(pending).resolves.toEqual({ requestToken: "shared" })
    expect(fetch).toHaveBeenCalledTimes(1)
  })

  it("never repeats a credential request on invalid CSRF or network failure", async () => {
    const error = Response.json({
      type: "about:blank", title: "Invalid token.", status: 400, code: "csrf.invalid", traceId: "test",
    }, { status: 400, headers: { "Content-Type": "application/problem+json" } })
    const fetch = vi.fn()
      .mockResolvedValueOnce(token("stale")).mockResolvedValueOnce(error)
      .mockResolvedValueOnce(token("fresh")).mockRejectedValueOnce(new TypeError("Network failure"))
    vi.stubGlobal("fetch", fetch)
    const client = createAuthClient()
    await expect(client.login(credentials)).rejects.toMatchObject({ code: "csrf.invalid", status: 400 })
    expect(fetch).toHaveBeenCalledTimes(2)
    await expect(client.refreshCsrf()).resolves.toEqual({ requestToken: "fresh" })
    await expect(client.logout()).rejects.toMatchObject({ code: "client.networkError" })
    expect(fetch).toHaveBeenCalledTimes(4)
  })
})
