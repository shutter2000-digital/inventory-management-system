import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import type { AdjustmentDto, MaterialDto, SessionDto, StockBalanceDto, StockCountDto } from "@/lib/api/generated/types.gen"
import { permissions as p } from "@/lib/auth/permissions"
import { isDeniedDestination, safeDestination } from "@/lib/navigation/registry"
import { adjustmentPath, adjustmentsPath, countPath, countsPath, newCountPath, requestAdjustmentPath } from "@/lib/navigation/reconciliation-paths"
import { administrator, problem } from "./fixtures/staff"

const id = (n: number) => `30000000-0000-4000-8000-${String(n).padStart(12, "0")}`
const timestamp = "2026-12-07T02:15:00Z"
const counts = "/api/v1/stock/counts"
const adjustments = "/api/v1/stock/adjustments"
const stock = "/api/v1/stock/balances/"
const requester: SessionDto = {
  ...administrator, userId: id(1), displayName: "Synthetic Counter", roles: ["FACTORY_MANAGER"],
  permissions: [p.countsRead, p.countsRecord, p.adjustmentsRead, p.adjustmentsRequest, p.materialsRead, p.stockBalanceRead],
}
const reviewer: SessionDto = {
  ...administrator, userId: id(2), displayName: "Synthetic Reviewer", roles: ["MANAGEMENT_APPROVER"],
  permissions: [p.adjustmentsRead, p.adjustmentsApprove],
}
const material: MaterialDto = {
  id: id(3), code: "GUIDE", name: "Synthetic guide rail", active: true, baseUnitId: id(5), categoryId: id(6),
  createdAt: timestamp, updatedAt: timestamp, lowStockThreshold: null, notes: null,
  openingEstablished: true, quantityPrecision: 2, unit: { id: id(5), name: "Metres", precision: 2, symbol: "m" }, version: "1",
}
const fitting: MaterialDto = {
  ...material, id: id(4), code: "BRACKET", name: "Synthetic bracket", quantityPrecision: 0,
  unit: { ...material.unit, name: "Pieces", precision: 0, symbol: "pcs" },
}
const baseBalance: StockBalanceDto = {
  materialId: material.id, active: true, code: material.code, name: material.name, asOf: timestamp, available: "6",
  categoryName: "Synthetic", lowStockStatus: "unconfigured", lowStockThreshold: null, onHand: "10", reserved: "4",
  openingEstablished: true, physicalVersion: "1", version: "7", unit: { precision: 2, symbol: "m" },
}
const count: StockCountDto = {
  id: id(7), materialId: material.id, baseUnitId: material.baseUnitId, quantityPrecision: 2,
  countedBy: reviewer.userId, countedAt: timestamp, recordedAt: timestamp, notes: "Verified both storage racks.",
  expectedOnHand: "10", observedQuantity: "9.25", difference: "-0.75", physicalVersionAtCount: "1",
}
const pending: AdjustmentDto = {
  id: id(8), countId: count.id, materialId: material.id, baseUnitId: material.baseUnitId, quantityPrecision: 2,
  expectedOnHand: count.expectedOnHand, observedQuantity: count.observedQuantity, physicalVersionAtCount: "1",
  quantityDelta: "-0.75", requestedBy: requester.userId, requestedAt: timestamp, reason: "Verified discrepancy",
  status: "pending", version: "0", decidedAt: null, decidedBy: null, decisionReason: null, postingId: null,
}
const posted: AdjustmentDto = { ...pending, status: "posted", version: "1", decidedBy: reviewer.userId,
  decidedAt: timestamp, decisionReason: "Checked the count", postingId: id(9) }
const rejected: AdjustmentDto = { ...posted, status: "rejected", decisionReason: "New physical observation needed", postingId: null }
const pageOf = (items: unknown[]) => Response.json({ items, page: 1, pageSize: 25, totalCount: items.length })
const patience = { timeout: 5000 }
type Handler = (url: URL, request: RequestInit) => Response | undefined

function staffRoute(path: string, account: SessionDto | (() => SessionDto), override?: Handler) {
  const fetch = vi.fn(async (path: string, request: RequestInit) => {
    const url = new URL(path, window.location.origin)
    if (url.pathname === "/api/v1/auth/me") return Response.json(typeof account === "function" ? account() : account)
    if (url.pathname === "/api/v1/auth/csrf") return Response.json({ requestToken: "synthetic-csrf" })
    const mocked = override?.(url, request)
    if (mocked) return mocked
    if (request.method === "POST") throw new Error(`Unexpected test write to ${url.pathname}`)
    if (url.pathname === counts) return pageOf([count])
    if (url.pathname === counts + "/" + count.id) return Response.json(count)
    if (url.pathname === adjustments) return pageOf([pending])
    if (url.pathname === adjustments + "/" + pending.id) return Response.json(pending)
    if (url.pathname === stock + material.id) return Response.json(baseBalance)
    if (url.pathname === stock + fitting.id) return Response.json({ ...baseBalance, materialId: fitting.id,
      code: fitting.code, name: fitting.name, unit: { precision: 0, symbol: "pcs" } })
    if (url.pathname === "/api/v1/materials") return pageOf([material, fitting])
    if (url.pathname === "/api/v1/materials/" + material.id) return Response.json(material)
    throw new Error(`Unexpected test read from ${url.pathname}`)
  })
  vi.stubGlobal("fetch", fetch)
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return {
    user: userEvent.setup(), router,
    reads: () => fetch.mock.calls.filter(([, options]) => options.method !== "POST").map(([url]) => new URL(url, location.origin)),
    writes: () => fetch.mock.calls.filter(([, options]) => options.method === "POST")
      .map(([url, options]) => ({ url, payload: options.body, key: new Headers(options.headers).get("Idempotency-Key") })),
  }
}

async function selectMaterial(user: ReturnType<typeof userEvent.setup>, code: string) {
  await user.click(await screen.findByRole("button", { name: "Material" }, patience))
  const picker = await screen.findByRole("dialog", { name: "Choose material" })
  await user.click(await within(picker).findByRole("button", { name: new RegExp(code) }))
}

async function confirm(user: ReturnType<typeof userEvent.setup>, begin: string, action: string) {
  await user.click(await screen.findByRole("button", { name: begin }, patience))
  const dialog = await screen.findByRole("alertdialog")
  await user.click(within(dialog).getByRole("button", { name: action }))
}

beforeEach(() => sessionStorage.clear())

it("allows a narrow adjustment reader to see scoped evidence and filters without fetching stock or count details", async () => {
  const reader = { ...reviewer, permissions: [p.adjustmentsRead] }
  const { user, reads } = staffRoute(`${adjustmentsPath}?status=rejected&from=2026-12-07&to=2026-12-07&direction=asc&search=ignored`, reader,
    (url) => url.pathname === adjustments ? pageOf([rejected])
      : url.pathname === adjustments + "/" + pending.id ? Response.json(rejected) : undefined)
  const table = await screen.findByRole("table", { name: "Stock adjustments" }, patience)
  expect(within(table).getByText("Rejected")).toBeInTheDocument()
  const query = reads().find((url) => url.pathname === adjustments)!.searchParams
  expect(Object.fromEntries(query)).toMatchObject({ status: "rejected", from: "2026-12-07", to: "2026-12-07", sort: "requestedAt", direction: "asc" })
  expect(query.has("search")).toBe(false)
  expect(query.has("countId")).toBe(false)
  await user.click(within(table).getByRole("link", { name: /Recorded material/ }))
  expect(await screen.findByText("New physical observation needed")).toBeVisible()
  expect(screen.getByText("-0.75", { exact: true })).toBeVisible()
  expect(screen.getByText("Staff member")).toBeVisible()
  expect(screen.getByText("Synthetic Reviewer (you)")).toBeVisible()
  expect(screen.queryByText(material.id)).not.toBeInTheDocument()
  expect(screen.queryByRole("link", { name: /View original count|View stock posting/ })).not.toBeInTheDocument()
  expect(screen.queryByRole("button", { name: /Approve adjustment|Reject adjustment/ })).not.toBeInTheDocument()
  expect(reads().some(({ pathname }) => pathname.startsWith(counts) || pathname.startsWith(stock) || pathname.includes("/materials"))).toBe(false)
})

it("protects direct count observation routes and keeps scope-aware return destinations", async () => {
  const narrow = { ...requester, permissions: [p.countsRead, p.countsRecord] }
  const { reads } = staffRoute(newCountPath, narrow)
  expect(await screen.findByRole("heading", { name: "Access denied" }, patience)).toBeVisible()
  expect(reads().every(({ pathname }) => pathname === "/api/v1/auth/me")).toBe(true)
  expect(safeDestination(countPath(count.id), narrow)).toBe(countPath(count.id))
  expect(safeDestination(requestAdjustmentPath(count.id), narrow)).toBe("/app")
  expect(isDeniedDestination(narrow, newCountPath)).toBe(true)
  expect(safeDestination(adjustmentPath(pending.id), reviewer)).toBe(adjustmentPath(pending.id))
})

it("retains the physical revision through reservation-only refresh and requires a new observation after count.stale", async () => {
  let live = baseBalance
  let saved = count
  let submits = 0
  const { user, writes } = staffRoute(newCountPath, requester, (url, request) => {
    if (url.pathname === stock + material.id) return Response.json(live)
    if (url.pathname === counts + "/" + count.id) return Response.json(saved)
    if (url.pathname !== counts || request.method !== "POST") return
    if (++submits === 1) {
      live = { ...live, physicalVersion: "2", version: "9" }
      return problem(409, "count.stale")
    }
    saved = { ...count, observedQuantity: "0", difference: "-10", physicalVersionAtCount: "2" }
    return Response.json(saved, { status: 201 })
  })
  await selectMaterial(user, "GUIDE")
  await user.click(await screen.findByRole("button", { name: "Begin physical count" }))
  const quantity = await screen.findByRole("textbox", { name: "Counted stock" })
  await user.type(quantity, "3.25")
  await user.type(screen.getByRole("textbox", { name: "Observation notes" }), "Physical sweep")
  live = { ...live, reserved: "6", available: "4", version: "8" }
  await user.click(screen.getByRole("button", { name: "Refresh stock context" }))
  await confirm(user, "Review count", "Record count")
  expect(await screen.findByText("Fresh count required")).toBeVisible()
  expect(JSON.parse(String(writes()[0].payload))).toEqual({
    materialId: material.id, expectedPhysicalVersion: "1", observedQuantity: "3.25", notes: "Physical sweep",
  })
  await user.click(screen.getByRole("button", { name: "Begin fresh count" }))
  const fresh = await screen.findByRole("textbox", { name: "Counted stock" })
  expect(fresh).toHaveValue("")
  expect(screen.getByRole("textbox", { name: "Observation notes" })).toHaveValue("Physical sweep")
  await user.type(fresh, "0")
  await confirm(user, "Review count", "Record count")
  expect(await screen.findByRole("heading", { name: "Recorded observation" })).toBeVisible()
  expect(JSON.parse(String(writes()[1].payload))).toMatchObject({ observedQuantity: "0", expectedPhysicalVersion: "2" })
  expect(writes()[0].key).not.toBe(writes()[1].key)
})

it("requires approved opening, validates precision and clears the old observation on a new material", async () => {
  let opening = false
  const { user, writes } = staffRoute(newCountPath, requester, (url) => url.pathname === stock + material.id
    ? Response.json({ ...baseBalance, openingEstablished: opening }) : undefined)
  await selectMaterial(user, "GUIDE")
  expect(await screen.findByText(/Approved opening is required/)).toBeVisible()
  expect(screen.queryByRole("button", { name: "Begin physical count" })).not.toBeInTheDocument()
  opening = true
  await user.click(screen.getByRole("button", { name: "Refresh stock context" }))
  await user.click(await screen.findByRole("button", { name: "Begin physical count" }))
  const quantity = await screen.findByRole("textbox", { name: "Counted stock" })
  await user.type(quantity, "-1")
  await user.click(screen.getByRole("button", { name: "Review count" }))
  expect(await screen.findByText(/Enter a nonnegative decimal/)).toBeVisible()
  await user.clear(quantity)
  await user.type(quantity, "1.001")
  await user.click(screen.getByRole("button", { name: "Review count" }))
  expect(await screen.findByText("Use at most 2 decimal places for this material.")).toBeVisible()
  await selectMaterial(user, "BRACKET")
  expect(screen.queryByRole("textbox", { name: "Counted stock" })).not.toBeInTheDocument()
  await user.click(await screen.findByRole("button", { name: "Begin physical count" }))
  const whole = await screen.findByRole("textbox", { name: "Counted stock" })
  expect(whole).toHaveValue("")
  await user.type(whole, "1.25")
  await user.click(screen.getByRole("button", { name: "Review count" }))
  expect(await screen.findByText("Use a whole number for this material.")).toBeVisible()
  expect(writes()).toHaveLength(0)
})

it("blocks a reviewed observation when a refresh detects offsetting physical changes", async () => {
  let revision = "1"
  const { user, writes } = staffRoute(newCountPath + "?materialId=" + material.id, requester,
    (url) => url.pathname === stock + material.id ? Response.json({ ...baseBalance, physicalVersion: revision }) : undefined)
  await user.click(await screen.findByRole("button", { name: "Begin physical count" }, patience))
  await user.type(await screen.findByRole("textbox", { name: "Counted stock" }), "8")
  revision = "3"
  await user.click(screen.getByRole("button", { name: "Refresh stock context" }))
  expect(await screen.findByText("Fresh count required")).toBeVisible()
  expect(screen.queryByRole("button", { name: "Review count" })).not.toBeInTheDocument()
  expect(writes()).toHaveLength(0)
})

it("prevents requests on zero discrepancy even at the direct route", async () => {
  const { writes } = staffRoute(requestAdjustmentPath(count.id), requester, (url) =>
    url.pathname === counts + "/" + count.id ? Response.json({ ...count, observedQuantity: "10", difference: "0" }) : undefined)
  expect(await screen.findByText("Count matches expected stock", {}, patience)).toBeVisible()
  expect(screen.queryByRole("button", { name: "Review request" })).not.toBeInTheDocument()
  expect(writes()).toHaveLength(0)
})

it("sends only the reviewed count and meaningful reason and preserves a duplicate-request error", async () => {
  const { user, writes } = staffRoute(requestAdjustmentPath(count.id), requester,
    (url, request) => url.pathname === adjustments && request.method === "POST" ? problem(409, "adjustment.requestExists") : undefined)
  const reason = await screen.findByRole("textbox", { name: "Request reason" }, patience)
  expect(screen.getByText("-0.75", { exact: true })).toBeVisible()
  await user.type(reason, "---")
  await user.click(screen.getByRole("button", { name: "Review request" }))
  expect(await screen.findByText(/Enter a meaningful reason/)).toBeVisible()
  await user.clear(reason)
  await user.type(reason, "Verified actual discrepancy")
  await confirm(user, "Review request", "Submit request")
  expect(await screen.findByText(/already uses this count/)).toBeVisible()
  expect(writes()).toHaveLength(1)
  expect(JSON.parse(String(writes()[0].payload))).toEqual({ countId: count.id, reason: "Verified actual discrepancy" })
})

it("keeps self-decisions unavailable even with combined grants", async () => {
  const { writes } = staffRoute(adjustmentPath(pending.id), { ...requester,
    roles: ["FACTORY_MANAGER", "MANAGEMENT_APPROVER"], permissions: [...requester.permissions, p.adjustmentsApprove] })
  expect(await screen.findByText("Independent reviewer required", {}, patience)).toBeVisible()
  expect(screen.queryByRole("button", { name: "Approve adjustment" })).not.toBeInTheDocument()
  expect(screen.queryByRole("button", { name: "Reject adjustment" })).not.toBeInTheDocument()
  expect(writes()).toHaveLength(0)
})

it("enables a distinct narrow reviewer and retains rejection after reservation and stale count conflicts", async () => {
  let decision = pending
  let approvals = 0
  const { user, writes, reads } = staffRoute(adjustmentPath(pending.id), reviewer, (url, request) => {
    if (url.pathname === adjustments + "/" + pending.id) return Response.json(decision)
    if (request.method !== "POST") return
    if (url.pathname.endsWith("/approve")) return problem(409, ++approvals === 1 ? "adjustment.reservedConflict" : "count.stale")
    if (url.pathname.endsWith("/reject")) {
      decision = rejected
      return Response.json(decision)
    }
  })
  await user.type(await screen.findByRole("textbox", { name: "Decision reason" }, patience), "Check recorded quantity")
  await confirm(user, "Approve adjustment", "Approve adjustment")
  expect(await screen.findByText("Reservation conflict")).toBeVisible()
  expect(screen.getByRole("textbox", { name: "Decision reason" })).toHaveValue("Check recorded quantity")
  await confirm(user, "Approve adjustment", "Approve adjustment")
  expect(await screen.findByText("Fresh count required")).toBeVisible()
  expect(screen.getByRole("button", { name: "Approve adjustment" })).toBeDisabled()
  await confirm(user, "Reject adjustment", "Reject adjustment")
  expect(await screen.findByText("New physical observation needed")).toBeVisible()
  expect(writes().map(({ payload }) => JSON.parse(String(payload)))).toEqual(Array(3).fill({
    expectedVersion: "0", reason: "Check recorded quantity",
  }))
  expect(reads().some(({ pathname }) => pathname.startsWith(counts) || pathname.startsWith(stock) || pathname.includes("/materials"))).toBe(false)
})

it("requires a deliberate refresh after a stale request version", async () => {
  let latest = pending
  const { user, writes } = staffRoute(adjustmentPath(pending.id), reviewer, (url, request) => {
    if (url.pathname === adjustments + "/" + pending.id) return Response.json(latest)
    if (request.method === "POST" && url.pathname.endsWith("/approve")) {
      latest = posted
      return problem(409, "resource.staleVersion")
    }
  })
  await user.type(await screen.findByRole("textbox", { name: "Decision reason" }, patience), "First review")
  await confirm(user, "Approve adjustment", "Approve adjustment")
  expect(await screen.findByText(/reviewed record changed/)).toBeVisible()
  expect(screen.getByRole("button", { name: "Approve adjustment" })).toBeDisabled()
  await user.click(screen.getByRole("button", { name: "Refresh review" }))
  expect(await screen.findByText("Checked the count")).toBeVisible()
  expect(screen.queryByRole("button", { name: "Approve adjustment" })).not.toBeInTheDocument()
  expect(writes()).toHaveLength(1)
})

it("keeps a missing status unresolved and retries only the original key and payload", async () => {
  let latest = pending
  let sends = 0
  const { user, writes } = staffRoute(adjustmentPath(pending.id), reviewer, (url, request) => {
    if (url.pathname === adjustments + "/" + pending.id) return Response.json(latest)
    if (url.pathname.startsWith("/api/v1/operations/")) return problem(404, "resource.notFound")
    if (request.method === "POST" && url.pathname.endsWith("/approve")) {
      if (++sends === 1) throw new TypeError("Synthetic response lost")
      latest = posted
      return Response.json(posted, { headers: { "Idempotency-Replayed": "true" } })
    }
  })
  await user.type(await screen.findByRole("textbox", { name: "Decision reason" }, patience), "Checked the count")
  await confirm(user, "Approve adjustment", "Approve adjustment")
  expect(await screen.findByText("Outcome unknown")).toBeVisible()
  await user.click(screen.getByRole("button", { name: "Check operation status" }))
  expect(await screen.findByText(/outcome is still unknown/)).toBeVisible()
  await user.click(screen.getByRole("button", { name: "Retry same request" }))
  expect(await screen.findByText("Original adjustment result confirmed")).toBeVisible()
  expect(writes()).toHaveLength(2)
  expect(writes()[1]).toEqual(writes()[0])
  expect(writes()[0].key).toBeTruthy()
  expect(screen.getByRole("button", { name: "Copy operation reference" })).toBeVisible()
  await waitFor(() => expect(screen.getByText("Checked the count")).toBeVisible())
})

it("recovers a count through status only and refreshes the protected history without inventing a response", async () => {
  const key = id(12)
  sessionStorage.setItem(`ims-pending-business-operation:${requester.userId}`,
    JSON.stringify({ id: key, userId: requester.userId, action: "RecordStockCount" }))
  const { user, reads, writes } = staffRoute(countsPath, requester, (url) => url.pathname === "/api/v1/operations/" + key
    ? Response.json({ operationId: key, operation: "RecordStockCount", status: "committed", committedAt: timestamp,
      resultReferences: [{ type: "stock_count", id: count.id }] }) : undefined)
  await screen.findByRole("table", { name: "Physical counts" }, patience)
  const initialReads = reads().filter((url) => url.pathname === counts).length
  expect(await screen.findByText("Outcome unknown")).toBeVisible()
  expect(screen.queryByRole("button", { name: "Retry same request" })).not.toBeInTheDocument()
  await user.click(screen.getByRole("button", { name: "Check operation status" }))
  const current = await screen.findByRole("link", { name: "View current record" })
  expect(current).toHaveAttribute("href", countPath(count.id))
  await waitFor(() => expect(reads().filter((url) => url.pathname === counts).length).toBeGreaterThan(initialReads))
  await user.click(current)
  expect(await screen.findByRole("heading", { name: "Recorded observation" })).toBeVisible()
  expect(screen.queryByText("Physical count recorded")).not.toBeInTheDocument()
  expect(writes()).toHaveLength(0)
})

it("rechecks permission after an identity change and hides the old actor's recovery marker", async () => {
  let current = reviewer
  sessionStorage.setItem(`ims-pending-business-operation:${reviewer.userId}`,
    JSON.stringify({ id: id(12), userId: reviewer.userId, action: "ApproveStockAdjustment" }))
  const { reads, writes } = staffRoute(adjustmentPath(pending.id), () => current)
  expect(await screen.findByText("Outcome unknown", {}, patience)).toBeVisible()
  current = { ...reviewer, userId: id(13), permissions: [] }
  const restored = new Event("pageshow")
  Object.defineProperty(restored, "persisted", { value: true })
  window.dispatchEvent(restored)
  expect(await screen.findByRole("heading", { name: "Access denied" }, patience)).toBeVisible()
  expect(screen.queryByText("Outcome unknown")).not.toBeInTheDocument()
  expect(reads().some(({ pathname }) => pathname.startsWith("/api/v1/operations/"))).toBe(false)
  expect(writes()).toHaveLength(0)
})
