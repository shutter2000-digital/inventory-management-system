import { describe, expect, it, vi } from "vitest"
import { z } from "zod"
import { apiRequest, apiRequestWithResponse, pathSegment } from "@/lib/api/client"
import { isDecimalString, isRevisionString } from "@/lib/api/contracts"
import { createOperationKey, wasIdempotencyReplayed } from "@/lib/api/operation-keys"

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
      type: "about:blank",
      title: "Check the request.",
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

  it("rejects cross-origin URLs and redirects and preserves rate-limit metadata", async () => {
    const fetch = vi.fn()
      .mockResolvedValueOnce(Response.redirect("https://example.invalid/", 302))
      .mockResolvedValueOnce(Response.json({
        type: "about:blank", title: "Try again later.", status: 429, code: "auth.rateLimited", traceId: "trace",
      }, { status: 429, headers: { "Content-Type": "application/problem+json", "Retry-After": "11" } }))
    vi.stubGlobal("fetch", fetch)
    await expect(apiRequest("https://example.invalid/api/v1/private" as "/api/private", resultSchema))
      .rejects.toBeInstanceOf(TypeError)
    expect(fetch).not.toHaveBeenCalled()
    await expect(apiRequest("/health/live", resultSchema)).rejects.toMatchObject({ code: "client.invalidResponse" })
    expect(fetch.mock.calls[0][1].redirect).toBe("error")
    await expect(apiRequest("/api/v1/auth/login", resultSchema, { method: "POST" })).rejects.toMatchObject({
      code: "auth.rateLimited", status: 429, retryAfter: "11", retryAfterSeconds: 11,
    })
    expect(fetch).toHaveBeenCalledTimes(2)
  })

  it("encodes path and query values and keeps a caller's operation key across deliberate retries", async () => {
    const fetch = vi.fn().mockImplementation(() => Promise.resolve(Response.json({ status: "Healthy" }, {
      headers: { "Idempotency-Replayed": "true" },
    })))
    vi.stubGlobal("fetch", fetch)
    const key = createOperationKey()
    expect(key).toMatch(/^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/)
    const path = `/api/v1/fixtures/${pathSegment("a /?#")}` as const
    const options = { method: "POST", query: { search: "A&B + C", empty: null }, json: { code: "a /?#" }, idempotencyKey: key }
    const first = await apiRequestWithResponse(path, resultSchema, options)
    await apiRequestWithResponse(path, resultSchema, options)
    expect(wasIdempotencyReplayed(first.headers)).toBe(true)
    expect(fetch).toHaveBeenCalledTimes(2)
    for (const [url, request] of fetch.mock.calls) {
      expect(url).toBe("/api/v1/fixtures/a%20%2F%3F%23?search=A%26B+%2B+C")
      expect(request.headers.get("Idempotency-Key")).toBe(key)
      expect(request.headers.get("Content-Type")).toBe("application/json")
      expect(request.body).toBe('{"code":"a /?#"}')
    }
    expect(() => pathSegment("..")).toThrow(TypeError)
  })

  it("preserves exact quantity and revision strings without Number conversion", () => {
    expect(["0", "1.250", "-999999999999.999999"].every(isDecimalString)).toBe(true)
    expect(["1e3", "1.0000000", "1000000000000", "1\n"].some(isDecimalString)).toBe(false)
    expect(["0", "42", "9223372036854775807"].every(isRevisionString)).toBe(true)
    expect(["1.0", "-1", "9223372036854775808", "1\n"].some(isRevisionString)).toBe(false)
  })
})
