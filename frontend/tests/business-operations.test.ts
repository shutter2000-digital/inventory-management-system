import { beforeEach, describe, expect, it, vi } from "vitest"
import { z } from "zod"
import { createBusinessOperations, type BusinessCommand, type BusinessServices } from "@/lib/api/business-operations"
import { administrator, deferred, operationalViewer, problem } from "./fixtures/staff"

const resource = { id: "c9af29f6-4cd5-4a66-aa73-c2c1e8d16fa5" }
const response = z.object({ id: z.uuid() })

function setup(userId = administrator.userId) {
  const controller = new AbortController()
  const scope = { userId, generation: 1, signal: controller.signal }
  const services: BusinessServices = {
    isCurrent: () => !scope.signal.aborted,
    csrf: vi.fn().mockResolvedValue("synthetic-csrf"),
    invalidateCsrf: vi.fn(), handleProtectedError: vi.fn(), refresh: vi.fn(),
  }
  const command: BusinessCommand<typeof resource> = {
    action: "CreateSupplier", referenceType: "supplier", body: { name: "Synthetic supplier" }, method: "POST",
    path: "/api/v1/suppliers", status: 201, response,
  }
  return { controller, scope, operations: createBusinessOperations(scope), services, command }
}

function requestKey(request: RequestInit) {
  return new Headers(request.headers).get("Idempotency-Key")
}

beforeEach(() => sessionStorage.clear())

describe("durable business operation coordination", () => {
  it("issues one operation key and one request while a submission is pending", async () => {
    const { operations, command, services } = setup()
    const result = deferred<Response>()
    const fetch = vi.fn<(path: string, request: RequestInit) => Promise<Response>>(() => result.promise)
    vi.stubGlobal("fetch", fetch)
    const sent = operations.submit(command, services)
    expect(await operations.submit(command, services)).toEqual({ status: "locked" })
    expect(fetch).toHaveBeenCalledTimes(1)
    expect(z.uuid().safeParse(requestKey(fetch.mock.calls[0][1])).success).toBe(true)
    result.resolve(Response.json(resource, { status: 201 }))
    expect(await sent).toEqual({ status: "committed", data: resource })
    expect(services.refresh).toHaveBeenCalledWith([])
    expect(sessionStorage.length).toBe(0)
  })

  it("allows a deliberate new key only after a definitive rejection", async () => {
    const { operations, command, services } = setup()
    const fetch = vi.fn<(path: string, request: RequestInit) => Promise<Response>>()
      .mockResolvedValueOnce(problem(409, "catalogue.duplicateCode"))
      .mockResolvedValueOnce(Response.json(resource, { status: 201 }))
    vi.stubGlobal("fetch", fetch)
    expect((await operations.submit(command, services)).status).toBe("rejected")
    expect(operations.snapshot().phase).toBe("idle")
    const updated = { ...command, body: { name: "Synthetic revised supplier" } }
    expect((await operations.submit(updated, services)).status).toBe("committed")
    expect(requestKey(fetch.mock.calls[0][1])).not.toBe(requestKey(fetch.mock.calls[1][1]))
  })

  it("keeps the exact body for an explicit same-key retry and treats 404 as unresolved", async () => {
    const { operations, command, services } = setup()
    const body = { name: "Exact synthetic contact" }
    const fetch = vi.fn<(path: string, request: RequestInit) => Promise<Response>>()
      .mockRejectedValueOnce(new TypeError("disconnected"))
      .mockResolvedValueOnce(problem(404, "resource.notFound"))
      .mockResolvedValueOnce(Response.json(resource, { status: 201, headers: { "Idempotency-Replayed": "true" } }))
    vi.stubGlobal("fetch", fetch)
    const outcome = await operations.submit({ ...command, body }, services)
    expect(outcome.status).toBe("unresolved")
    expect(operations.snapshot().phase).toBe("unknown")
    expect(fetch).toHaveBeenCalledTimes(1)
    const key = requestKey(fetch.mock.calls[0][1])
    expect(JSON.parse(sessionStorage.getItem(`ims-pending-business-operation:${administrator.userId}`) ?? "null"))
      .toEqual({ id: key, userId: administrator.userId, action: "CreateSupplier" })
    await operations.check(services)
    expect(fetch.mock.calls[1][0]).toBe(`/api/v1/operations/${key}`)
    expect(operations.snapshot().phase).toBe("unknown")
    expect(await operations.submit(command, services)).toEqual({ status: "locked" })
    body.name = "Unsaved edited form"
    expect(await operations.retry(services)).toEqual({ status: "replayed", data: resource })
    expect(requestKey(fetch.mock.calls[2][1])).toBe(key)
    expect(fetch.mock.calls[2][1].body).toBe(fetch.mock.calls[0][1].body)
    expect(services.refresh).toHaveBeenCalledWith([{ type: "supplier", id: resource.id }])
  })

  it("checks a safe reminder after reload and refreshes the authorized reference without resubmitting", async () => {
    const first = setup()
    const fetch = vi.fn<(path: string, request: RequestInit) => Promise<Response>>()
      .mockRejectedValueOnce(new TypeError("synthetic lost response"))
    vi.stubGlobal("fetch", fetch)
    await first.operations.submit(first.command, first.services)
    const key = requestKey(fetch.mock.calls[0][1])
    const restored = setup()
    restored.operations.restore()
    expect(restored.operations.snapshot()).toMatchObject({ phase: "unknown", id: key, canRetry: false })
    expect(restored.operations.retry(restored.services)).toBeUndefined()
    const references = [{ type: "supplier", id: resource.id }]
    fetch.mockResolvedValueOnce(Response.json({
      operationId: key, operation: "CreateSupplier", status: "committed",
      committedAt: "2026-12-04T12:00:00+00:00", resultReferences: references,
    }))
    await restored.operations.check(restored.services)
    expect(restored.operations.snapshot()).toMatchObject({ phase: "recovered", references })
    expect(restored.services.refresh).toHaveBeenCalledWith(references)
    expect(fetch.mock.calls.filter(([, request]) => request.method === "POST")).toHaveLength(1)
    expect(sessionStorage.length).toBe(0)
  })

  it("keeps the original request through a rate limit and observes Retry-After", async () => {
    const now = vi.spyOn(Date, "now").mockReturnValue(10_000)
    const { operations, command, services } = setup()
    const limited = problem(429, "rateLimit.exceeded")
    limited.headers.set("Retry-After", "5")
    const fetch = vi.fn<(path: string, request: RequestInit) => Promise<Response>>()
      .mockResolvedValueOnce(limited)
      .mockResolvedValueOnce(Response.json(resource, { status: 201 }))
    vi.stubGlobal("fetch", fetch)
    try {
      expect((await operations.submit(command, services)).status).toBe("unresolved")
      expect(operations.snapshot()).toMatchObject({ phase: "unknown", retryAt: 15_000 })
      expect(operations.retry(services)).toBeUndefined()
      expect(fetch).toHaveBeenCalledTimes(1)
      now.mockReturnValue(15_000)
      expect((await operations.retry(services))?.status).toBe("committed")
      expect(requestKey(fetch.mock.calls[0][1])).toBe(requestKey(fetch.mock.calls[1][1]))
      expect(fetch.mock.calls[0][1].body).toBe(fetch.mock.calls[1][1].body)
    } finally { now.mockRestore() }
  })

  it("drops active payloads on identity invalidation and preserves each account's recovery reminder", async () => {
    const first = setup()
    const fetch = vi.fn().mockRejectedValue(new TypeError("disconnected"))
    vi.stubGlobal("fetch", fetch)
    const original = await first.operations.submit(first.command, first.services)
    expect(original.status).toBe("unresolved")
    first.controller.abort()
    expect(first.operations.snapshot().phase).toBe("idle")
    expect(first.operations.retry(first.services)).toBeUndefined()
    const next = setup(operationalViewer.userId)
    next.operations.restore()
    expect(next.operations.snapshot().phase).toBe("idle")
    expect(next.operations.retry(next.services)).toBeUndefined()
    const other = await next.operations.submit(next.command, next.services)
    expect(other.status).toBe("unresolved")
    next.controller.abort()

    const returned = setup()
    returned.operations.restore()
    expect(returned.operations.snapshot()).toMatchObject({
      phase: "unknown", id: requestKey(fetch.mock.calls[0][1]), canRetry: false,
    })
    expect(returned.operations.retry(returned.services)).toBeUndefined()
    returned.operations.clearReviewedReminder()
    expect(sessionStorage.length).toBe(1)

    const otherReturned = setup(operationalViewer.userId)
    otherReturned.operations.restore()
    expect(otherReturned.operations.snapshot()).toMatchObject({
      phase: "unknown", id: requestKey(fetch.mock.calls[1][1]), canRetry: false,
    })
    expect(fetch).toHaveBeenCalledTimes(2)
  })

  it("keeps a legacy recovery reminder for its original actor", () => {
    const marker = { id: resource.id, action: "CreateSupplier", userId: administrator.userId }
    sessionStorage.setItem("ims-pending-business-operation", JSON.stringify(marker))
    const other = setup(operationalViewer.userId)
    other.operations.restore()
    expect(other.operations.snapshot().phase).toBe("idle")

    const owner = setup()
    owner.operations.restore()
    expect(owner.operations.snapshot()).toMatchObject({ phase: "unknown", id: marker.id, canRetry: false })
    owner.operations.clearReviewedReminder()
    expect(sessionStorage.length).toBe(0)
  })

  it("suppresses a late successful response from an invalidated scope", async () => {
    const { operations, command, services, controller } = setup()
    const response = deferred<Response>()
    const fetch = vi.fn(() => response.promise)
    vi.stubGlobal("fetch", fetch)
    const submitted = operations.submit(command, services)
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledTimes(1))
    controller.abort()
    response.resolve(Response.json(resource, { status: 201 }))
    expect(await submitted).toEqual({ status: "locked" })
    expect(operations.snapshot().phase).toBe("idle")
    expect(services.refresh).not.toHaveBeenCalled()
  })

  it.each([
    [500, { error: "synthetic" }], [503, { error: "synthetic" }], [201, { invalid: true }],
  ])("leaves an ambiguous %i response unresolved", async (status, payload) => {
    const { operations, command, services } = setup()
    const fetch = vi.fn().mockResolvedValue(Response.json(payload, { status }))
    vi.stubGlobal("fetch", fetch)
    expect((await operations.submit(command, services)).status).toBe("unresolved")
    expect(operations.snapshot().phase).toBe("unknown")
    expect(fetch).toHaveBeenCalledTimes(1)
  })
})
