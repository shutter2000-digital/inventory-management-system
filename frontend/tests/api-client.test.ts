import { describe, expect, it, vi } from "vitest"
import { z } from "zod"
import { apiRequest } from "@/lib/api/client"

const resultSchema = z.object({ status: z.literal("Healthy") })

describe("API client", () => {
  it("uses relative URLs and same-origin credentials and validates JSON", async () => {
    const fetch = vi.fn().mockResolvedValue(Response.json({ status: "Healthy" }))
    vi.stubGlobal("fetch", fetch)

    await expect(apiRequest("/health/live", resultSchema)).resolves.toEqual({ status: "Healthy" })

    const [path, request] = fetch.mock.calls[0]
    expect(path).toBe("/health/live")
    expect(request.credentials).toBe("same-origin")
    expect(request.headers.get("Accept")).toContain("application/problem+json")
    expect(request.headers.has("X-CSRF-Token")).toBe(false)
  })

  it("sends a caller-supplied antiforgery token and accepts an empty logout response", async () => {
    const response = new Response(null, { status: 204, headers: { "Content-Type": "application/json" } })
    const readBody = vi.spyOn(response, "json")
    const fetch = vi.fn().mockResolvedValue(response)
    vi.stubGlobal("fetch", fetch)

    await expect(apiRequest("/api/v1/auth/logout", z.undefined(), {
      method: "POST",
      csrfToken: "synthetic-request-token",
    })).resolves.toBeUndefined()

    const [path, request] = fetch.mock.calls[0]
    expect(path).toBe("/api/v1/auth/logout")
    expect(request.method).toBe("POST")
    expect(request.credentials).toBe("same-origin")
    expect(request.headers.get("X-CSRF-Token")).toBe("synthetic-request-token")
    expect(request).not.toHaveProperty("csrfToken")
    expect(readBody).not.toHaveBeenCalled()
  })

  it("preserves an HTTP failure status, a stable code and structured field errors", async () => {
    const problem = {
      status: 422,
      code: "validation.failed",
      traceId: "synthetic-trace",
      errors: [{ path: "name", code: "validation.required", message: "Enter a name." }],
    }
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue(Response.json(problem, {
      status: 422,
      headers: { "Content-Type": "application/problem+json; charset=utf-8" },
    })))

    await expect(apiRequest("/api/v1/example", resultSchema)).rejects.toMatchObject({
      name: "ApiError",
      status: 422,
      code: "validation.failed",
      problem,
    })
  })

  it("distinguishes non-JSON errors from malformed successful responses", async () => {
    const fetch = vi
      .fn()
      .mockResolvedValueOnce(new Response("<html>Proxy error</html>", { status: 502 }))
      .mockResolvedValueOnce(Response.json({ status: "Unknown" }))
    vi.stubGlobal("fetch", fetch)

    await expect(apiRequest("/health/live", resultSchema)).rejects.toMatchObject({
      code: "request.failed",
      status: 502,
    })
    await expect(apiRequest("/health/live", resultSchema)).rejects.toMatchObject({
      code: "client.invalidResponse",
      status: 200,
    })
  })

  it("reports network failures and preserves explicit cancellation", async () => {
    const fetch = vi.fn().mockRejectedValue(new TypeError("Synthetic network failure"))
    vi.stubGlobal("fetch", fetch)

    await expect(apiRequest("/health/live", resultSchema)).rejects.toMatchObject({ code: "client.networkError" })

    const controller = new AbortController()
    controller.abort()
    await expect(apiRequest("/health/live", resultSchema, { signal: controller.signal })).rejects.toBe(
      controller.signal.reason,
    )
    expect(fetch).toHaveBeenCalledTimes(1)
  })
})
