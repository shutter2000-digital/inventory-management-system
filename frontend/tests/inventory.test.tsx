import { act, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, describe, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import type { OpeningBatchDto, SessionDto, StockBalanceDto } from "@/lib/api/generated/types.gen"
import {
  zMaterialDto, zOperationResultDto, zStockBalanceDto, zStockMovementDto, zSupplierDto,
} from "@/lib/api/generated/zod.gen"
import { permissions as p } from "@/lib/auth/permissions"
import { administrator, deferred, operationalViewer, problem } from "./fixtures/staff"

const id = (number: number) => `10000000-0000-4000-8000-${String(number).padStart(12, "0")}`
const at = "2026-12-04T11:15:00Z"
const offsets = "2026-12-04T11:15:00+00:00"
const unit = { id: id(1), name: "Piece", symbol: "pc", precision: 0 }
const piece = zMaterialDto.parse({
  id: id(2), code: "LATCH", name: "Reinforced latch", active: true, openingEstablished: true, baseUnitId: unit.id,
  categoryId: id(3), createdAt: at, updatedAt: at, version: "0", quantityPrecision: 0, lowStockThreshold: "0", notes: null, unit,
})
const pending = { ...piece, id: id(4), code: "RUNNER", name: "Runner", openingEstablished: false, lowStockThreshold: null }
const supplier = zSupplierDto.parse({
  id: id(5), code: "S-904", name: "Workshop Parts", active: false, version: "2", createdAt: at, updatedAt: at,
  contactName: "Synthetic private contact", phone: null, email: null, notes: "Synthetic private supplier note",
})
const zero = zStockBalanceDto.parse({
  materialId: piece.id, code: piece.code, name: piece.name, categoryName: "Shutter fittings", unit, active: true,
  openingEstablished: true, onHand: "0", reserved: "0", available: "0", lowStockStatus: "low", lowStockThreshold: "0",
  physicalVersion: "0", version: "1", asOf: at,
})
const pendingBalance: StockBalanceDto = {
  ...zero, materialId: pending.id, code: pending.code, name: pending.name, openingEstablished: false,
  lowStockStatus: "uninitialized", lowStockThreshold: null,
}
const recordedMovement = zStockMovementDto.parse({
  id: id(6), postingId: id(7), lineNo: 1, materialId: piece.id, materialCode: piece.code, materialName: piece.name,
  baseUnitId: unit.id, unit: unit.symbol, kind: "receipt", quantityDelta: "3", physicalVersion: "1",
  effectiveDate: "2026-12-04", recordedAt: at, actor: { id: id(9), displayName: "Synthetic operator" },
  supplierId: supplier.id, reference: "DN-100", reason: "Verified delivery", openingBatchId: null, openingLineId: null,
})
const posting = {
  id: id(7), kind: "receipt", effectiveDate: "2026-12-04", recordedAt: at, actor: recordedMovement.actor,
  supplierId: supplier.id, deliveryReference: "DN-100", reason: null, openingBatchId: null, movements: [recordedMovement],
}
const manager: SessionDto = {
  ...administrator, userId: id(9), roles: ["FACTORY_MANAGER"], permissions: [
    p.materialsRead, p.stockBalanceRead, p.stockMovementsRead, p.stockReceiptPost, p.openingPrepare, p.suppliersRead,
  ],
}
const approver: SessionDto = { ...manager, userId: id(10), roles: ["MANAGEMENT_APPROVER"], permissions: [...manager.permissions, p.openingApprove] }
const batch: OpeningBatchDto = {
  id: id(11), status: "pending", version: "1", preparedAt: offsets, preparedBy: manager.userId, submittedAt: offsets,
  submittedBy: manager.userId, baselineDate: "2026-12-03", sourceReference: "Workshop count", sourceHash: null,
  decidedAt: null, decidedBy: null, signOffReference: null, decisionReason: null,
  lines: [{ id: id(12), lineNo: 1, materialId: piece.id, baseUnitId: unit.id, quantity: "0", sourceRowReference: "Row 1", openingMovementId: null }],
}
const routesByPath = {
  balances: "/app/inventory/balances", history: "/app/inventory/movements", receive: "/app/inventory/receive", batch: `/app/opening-stock/${batch.id}`,
}
const pageOf = (items: unknown[], page = 1, totalCount = items.length) => Response.json({ items, page, pageSize: 25, totalCount })

type Handler = (url: URL, request: RequestInit) => Response | Promise<Response> | undefined
function inventory(path: string, account = manager, handler?: Handler) {
  const fetch = vi.fn(async (path: string, request: RequestInit) => {
    const url = new URL(path, window.location.origin)
    if (url.pathname === "/api/v1/auth/me") return Response.json(account)
    if (url.pathname === "/api/v1/auth/csrf") return Response.json({ requestToken: "synthetic-csrf" })
    const reply = handler?.(url, request)
    if (reply) return reply
    if (request.method) throw new Error(`Unexpected test mutation to ${url.pathname}`)
    switch (url.pathname) {
      case "/api/v1/stock/balances": return pageOf([zero, pendingBalance])
      case "/api/v1/materials": return pageOf(url.searchParams.get("openingStatus") === "pending" ? [pending] : [piece])
      case `/api/v1/materials/${piece.id}`: return Response.json(piece)
      case `/api/v1/materials/${pending.id}`: return Response.json(pending)
      case "/api/v1/suppliers": return pageOf([{ ...supplier, active: true }])
      case `/api/v1/suppliers/${supplier.id}`: return Response.json(supplier)
      case "/api/v1/stock/movements": return pageOf([recordedMovement])
      case `/api/v1/stock/postings/${posting.id}`: return Response.json(posting)
      case `/api/v1/opening/batches/${batch.id}`: return Response.json(batch)
      default: throw new Error(`Unexpected test API path ${url.pathname}`)
    }
  })
  vi.stubGlobal("fetch", fetch)
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return { fetch, router, user: userEvent.setup() }
}

async function pick(user: ReturnType<typeof userEvent.setup>, label: string, record: string) {
  await user.click(await screen.findByRole("button", { name: label }))
  await user.click(await within(screen.getByRole("dialog", { name: `Choose ${label.toLowerCase()}` }))
    .findByRole("button", { name: new RegExp(record) }))
}

function receiptResult(key: string) {
  return zOperationResultDto.parse({
    operationId: key, committedAt: at, postingId: posting.id, movementIds: [recordedMovement.id],
    reservationEventIds: [], dispositionIds: [], affectedJobs: [],
    balances: [{ ...zero, onHand: "3", available: "3", lowStockStatus: "normal", physicalVersion: "1", version: "2" }],
    resultReferences: [{ type: "stock_posting", id: posting.id }],
  })
}

function formProblem(path: string, code: string, message: string) {
  return Response.json({ type: "about:blank", title: "Synthetic validation", status: 422,
    code, traceId: "synthetic", errors: [{ path, code, message }],
  }, { status: 422, headers: { "Content-Type": "application/problem+json" } })
}

beforeEach(() => sessionStorage.clear())

describe("stock reads and scoped routes", () => {
  it("keeps loading, empty, failed and refreshed balance reads distinct", async () => {
    const first = deferred<Response>()
    let reads = 0
    const { user } = inventory(routesByPath.balances, manager, (url) => {
      if (url.pathname !== "/api/v1/stock/balances") return
      reads++
      return reads === 1 ? first.promise : reads === 2 ? problem(503, "server.unavailable") : pageOf([zero])
    })
    expect(await screen.findByRole("status", { name: "Loading stock balances" }, { timeout: 5000 })).toBeVisible()
    await act(() => first.resolve(pageOf([])))
    expect(await screen.findByText("No stock balances yet")).toBeVisible()
    await user.click(screen.getByRole("button", { name: "Refresh" }))
    expect(await screen.findByText("Could not load records")).toBeVisible()
    await user.click(screen.getByRole("button", { name: "Refresh" }))
    expect(await screen.findByRole("table", { name: "Stock balances" })).toHaveTextContent(piece.code)
  }, 12_000)

  it("shows all balance states and sends bounded sort, filters and pages", async () => {
    const archived = { ...zero, materialId: id(13), name: "Retired drum", code: "DRUM", lowStockStatus: "normal", active: false }
    const unconfigured = { ...zero, materialId: id(14), name: "Guide", code: "GUIDE", lowStockStatus: "unconfigured", lowStockThreshold: null }
    const { user, fetch } = inventory(routesByPath.balances, manager, (url) => {
      if (url.pathname === "/api/v1/stock/balances") return pageOf([zero, pendingBalance, archived, unconfigured], Number(url.searchParams.get("page")), 32)
    })
    const table = await screen.findByRole("table", { name: "Stock balances" }, { timeout: 5000 })
    expect(within(table).getByRole("row", { name: /LATCH/ })).toHaveTextContent("0")
    expect(within(table).getByRole("row", { name: /RUNNER/ })).toHaveTextContent("Pending opening")
    expect(within(table).getByText("Low stock")).toBeVisible()
    expect(within(table).getByText("No threshold")).toBeVisible()
    expect(within(table).getByRole("row", { name: /DRUM/ })).toHaveTextContent("Archived")
    expect(screen.getByText(/Observed/)).toBeVisible()
    expect(screen.getByRole("link", { name: "Receive stock" })).toBeVisible()
    await user.click(screen.getByRole("button", { name: "Sort by available" }))
    const openingFilter = await screen.findByRole("combobox", { name: "Opening status" })
    act(() => openingFilter.focus())
    await user.keyboard("{Enter}")
    expect(await screen.findByRole("option", { name: "Established" })).toBeVisible()
    await user.keyboard("{End}{Enter}")
    await user.type(screen.getByRole("searchbox", { name: "Search stock balances" }), "LATCH")
    await user.click(await screen.findByRole("button", { name: "Next page" }))
    await waitFor(() => expect(fetch.mock.calls.some(([path]) =>
      path.includes("sort=available") && path.includes("openingStatus=established") && path.includes("page=2") && path.includes("search=LATCH"))).toBe(true))
    await user.click(screen.getByRole("button", { name: "Clear filters" }))
    expect(screen.getByRole("searchbox", { name: "Search stock balances" })).toHaveValue("")
  })

  it("looks up an active code without requesting or exposing a standard projection", async () => {
    const { user, fetch } = inventory(routesByPath.balances, operationalViewer, (url) => {
      if (url.pathname !== "/api/v1/stock/lookup") return
      const code = url.searchParams.get("code")
      if (code === "old") return problem(404, "resource.notFound")
      return Response.json({ code, name: "Scoped label", unit: "m", available: code === "new" ? null : "0",
        materialId: piece.id, physicalVersion: "188", onHand: "99" })
    })
    const field = await screen.findByRole("searchbox", { name: "Material code" })
    for (const [code, expected] of [["new", "Pending opening"], ["A/%?", "0"], ["old", "No active material found"]]) {
      await user.clear(field)
      await user.type(field, code)
      await user.click(screen.getByRole("button", { name: "Check availability" }))
      expect(await screen.findByText(expected, { exact: true })).toBeVisible()
    }
    expect(screen.queryByText(piece.id)).toBeNull()
    expect(screen.queryByText("188")).toBeNull()
    expect(fetch.mock.calls.some(([path]) => path === "/api/v1/stock/lookup?code=A%2F%25%3F")).toBe(true)
    expect(fetch.mock.calls.some(([path]) => /\/stock\/(movements|balances)|\/suppliers/.test(path))).toBe(false)
  })

  it.each([routesByPath.history, routesByPath.receive, `${routesByPath.balances}/${piece.id}`, "/app/opening-stock"])(
    "denies Operational Viewer direct navigation to %s",
    async (path) => {
      const { fetch } = inventory(path, operationalViewer)
      expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
      expect(fetch).toHaveBeenCalledTimes(1)
    },
  )

  it("uses the standard view for a combined viewer and redacts unauthorized supplier evidence", async () => {
    const account: SessionDto = { ...operationalViewer, roles: ["OPERATIONAL_VIEWER", "STAFF_VIEWER"],
      permissions: [p.materialsRead, p.stockBalanceRead, p.stockMovementsRead] }
    const { router, fetch } = inventory(routesByPath.balances, account)
    expect(await screen.findByRole("table", { name: "Stock balances" })).toBeVisible()
    await act(() => router.navigate(routesByPath.history + "?supplier=" + supplier.id))
    expect(await screen.findByRole("table", { name: "Stock movements" })).toHaveTextContent("+3")
    expect(screen.queryByRole("searchbox", { name: "Search delivery reference" })).toBeNull()
    expect(screen.queryByText("DN-100")).toBeNull()
    await act(() => router.navigate(routesByPath.history + "/postings/" + posting.id))
    expect(await screen.findByText("Restricted to accounts with supplier access.")).toBeVisible()
    expect(screen.queryByText("DN-100")).toBeNull()
    expect(fetch.mock.calls.some(([path]) => path.includes("supplierId") || path.includes("/suppliers"))).toBe(false)
  })

  it("preserves ordered history and uses only implemented movement filters", async () => {
    const issue = { ...recordedMovement, kind: "issue", quantityDelta: "-3" }
    const { fetch, router } = inventory(
      routesByPath.history + `?type=issue&from=2026-12-01&to=2026-12-04&material=${piece.id}&supplier=${supplier.id}&page=2&jobId=${id(30)}`,
      manager, (url) => url.pathname === "/api/v1/stock/movements" ? pageOf([issue], 2, 26) : undefined,
    )
    const table = await screen.findByRole("table", { name: "Stock movements" })
    expect(table).toHaveTextContent("−3")
    expect(table).toHaveTextContent("2026-12-04")
    expect(table).toHaveTextContent("UTC")
    expect(screen.getByText("Page 2 of 2")).toBeVisible()
    const request = fetch.mock.calls.find(([path]) => path.startsWith("/api/v1/stock/movements?"))
    const params = new URL(request![0], window.location.origin).searchParams
    expect(Object.fromEntries(params)).toMatchObject({
      materialId: piece.id, supplierId: supplier.id, type: "issue", from: "2026-12-01", to: "2026-12-04", page: "2", sort: "effectiveDate",
    })
    expect(params.has("jobId")).toBe(false)
    await act(() => router.navigate(routesByPath.history + "/postings/" + posting.id))
    expect(await screen.findByText("Workshop Parts")).toBeVisible()
    expect(screen.getByText("Archived")).toBeVisible()
    expect(screen.queryByText("Synthetic private contact")).toBeNull()
    expect(screen.queryByRole("button", { name: /Edit|Delete/ })).toBeNull()
  })
})

describe("receipt preparation and recovery", () => {
  it("validates exact lines, invalidates review on edit and maps a rejected line to its input", async () => {
    const requests: RequestInit[] = []
    const { user, fetch } = inventory(routesByPath.receive, manager, (url, request) => {
      if (url.pathname !== "/api/v1/stock/receipts") return
      requests.push(request)
      if (requests.length === 1) return formProblem("lines[1].quantity", "quantity.precision", "Review the second quantity.")
      const key = new Headers(request.headers).get("Idempotency-Key")!
      return Response.json(receiptResult(key), { status: 201 })
    })
    await pick(user, "Supplier", "S-904")
    await user.type(screen.getByRole("textbox", { name: "Delivery reference" }), "DN-100")
    await pick(user, "Material 1", "LATCH")
    await user.type(screen.getByRole("textbox", { name: "Quantity 1" }), "0.5")
    await user.click(screen.getByRole("button", { name: "Review receipt" }))
    expect(screen.getByRole("textbox", { name: "Quantity 1" })).toHaveAccessibleDescription(/Use a whole number/)
    await user.clear(screen.getByRole("textbox", { name: "Quantity 1" }))
    await user.type(screen.getByRole("textbox", { name: "Quantity 1" }), "1")
    await user.click(screen.getByRole("button", { name: "Add material line" }))
    await pick(user, "Material 2", "LATCH")
    await user.type(screen.getByRole("textbox", { name: "Quantity 2" }), "2")
    expect(screen.getAllByText("Repeated material. This line is posted separately.")).toHaveLength(2)
    await user.click(screen.getByRole("button", { name: "Review receipt" }))
    expect(await screen.findByRole("table", { name: "Receipt review lines" })).toBeVisible()
    await user.click(screen.getByRole("button", { name: "Back to edit" }))
    expect(screen.queryByRole("button", { name: "Post receipt" })).toBeNull()
    await user.click(screen.getByRole("button", { name: "Review receipt" }))
    await user.click(screen.getByRole("button", { name: "Post receipt" }))
    expect(await screen.findByRole("textbox", { name: "Quantity 2" })).toHaveAccessibleDescription(/Review the second quantity/)
    expect(screen.getByRole("textbox", { name: "Quantity 1" })).toHaveValue("1")
    await user.click(screen.getByRole("button", { name: "Review receipt" }))
    await user.click(screen.getByRole("button", { name: "Post receipt" }))
    expect(await screen.findByRole("heading", { name: "Receipt committed" })).toBeVisible()
    expect(screen.getByRole("table", { name: "Committed balance snapshot" })).toHaveTextContent("3")
    expect(JSON.parse(requests[1].body as string)).toEqual({ deliveryReference: "DN-100", notes: null, supplierId: supplier.id,
      lines: [{ materialId: piece.id, quantity: "1" }, { materialId: piece.id, quantity: "2" }] })
    expect(fetch.mock.calls.some(([url]) => url.includes("active=true") && url.includes("openingStatus=established"))).toBe(true)
    expect(fetch.mock.calls.some(([url]) => url.includes("/suppliers?") && url.includes("active=true"))).toBe(true)
  })

  it("keeps a lost receipt locked, leaves 404 unresolved and explicitly reuses the original request and key", async () => {
    const first = deferred<Response>()
    const requests: RequestInit[] = []
    const { user } = inventory(routesByPath.receive, { ...manager, permissions: manager.permissions.filter((item) => item !== p.suppliersRead) },
      (url, request) => {
        if (url.pathname.startsWith("/api/v1/operations/")) return problem(404, "resource.notFound")
        if (url.pathname !== "/api/v1/stock/receipts") return
        requests.push(request)
        if (requests.length === 1) return first.promise
        const key = new Headers(request.headers).get("Idempotency-Key")!
        return Response.json(receiptResult(key), { status: 201, headers: { "Idempotency-Replayed": "true" } })
      })
    await user.type(await screen.findByRole("textbox", { name: "Delivery reference" }), "DN-100")
    await pick(user, "Material 1", "LATCH")
    await user.type(screen.getByRole("textbox", { name: "Quantity 1" }), "3")
    await user.click(screen.getByRole("button", { name: "Review receipt" }))
    expect(screen.getByText("Explain why a supplier is unavailable or does not apply.")).toBeVisible()
    await user.type(screen.getByRole("textbox", { name: "Supplier exception explanation" }), "Private synthetic evidence")
    await user.click(screen.getByRole("button", { name: "Review receipt" }))
    await user.click(screen.getByRole("button", { name: "Post receipt" }))
    expect(await screen.findByRole("button", { name: "Posting receipt…" })).toBeDisabled()
    const originalKey = new Headers(requests[0].headers).get("Idempotency-Key")
    expect(JSON.parse(sessionStorage.getItem(`ims-pending-business-operation:${manager.userId}`) ?? "null"))
      .toEqual({ id: originalKey, userId: manager.userId, action: "PostStockReceipt" })
    first.resolve(problem(503, "server.unavailable"))
    await user.click(await screen.findByRole("button", { name: "Check operation status" }))
    expect(await screen.findByText("The operation has no visible committed result yet. Its outcome is still unknown.")).toBeVisible()
    expect(requests).toHaveLength(1)
    await user.click(screen.getByRole("button", { name: "Retry same request" }))
    expect(await screen.findByText("Original receipt confirmed")).toBeVisible()
    expect(requests).toHaveLength(2)
    expect(requests[0].body).toBe(requests[1].body)
    expect(new Headers(requests[0].headers).get("Idempotency-Key")).toBe(new Headers(requests[1].headers).get("Idempotency-Key"))
  })
})

describe("opening stock", () => {
  it("validates blank and duplicate lines, then saves explicit zero in the material's current unit", async () => {
    const requests: unknown[] = []
    const { user } = inventory("/app/opening-stock/new", manager, (url, request) => {
      if (url.pathname !== "/api/v1/opening/batches" || request.method !== "POST") return
      requests.push(JSON.parse(request.body as string))
      return Response.json({ ...batch, status: "draft", version: "0" }, { status: 201 })
    })
    await user.type(await screen.findByLabelText(/Observation date/), "2026-12-03")
    await user.type(screen.getByRole("textbox", { name: "Source reference" }), "Count sheet")
    await pick(user, "Material 1", "RUNNER")
    await user.click(screen.getByRole("button", { name: "Save draft" }))
    expect(screen.getByText("Enter a quantity.")).toBeVisible()
    await user.type(screen.getByRole("textbox", { name: "Quantity 1" }), "0")
    await user.click(screen.getByRole("button", { name: "Add material line" }))
    await pick(user, "Material 2", "RUNNER")
    await user.type(screen.getByRole("textbox", { name: "Quantity 2" }), "1")
    await user.click(screen.getByRole("button", { name: "Save draft" }))
    expect(screen.getByText("Use each material once per opening batch.")).toBeVisible()
    await user.click(screen.getByRole("button", { name: "Remove line 2" }))
    await user.click(screen.getByRole("button", { name: "Save draft" }))
    expect(await screen.findByRole("heading", { name: "Opening batch" })).toBeVisible()
    expect(requests).toEqual([{ baselineDate: "2026-12-03", sourceReference: "Count sheet",
      lines: [{ materialId: pending.id, baseUnitId: unit.id, quantity: "0", sourceRowReference: null }] }])
  })

  it("reports a competing opening establishment without claiming success or retrying approval", async () => {
    let decisions = 0
    const { user } = inventory(routesByPath.batch, approver, (url) => {
      if (!url.pathname.endsWith("/approve")) return
      decisions++
      return problem(409, "opening.alreadyEstablished")
    })
    await user.type(await screen.findByRole("textbox", { name: "Decision reason" }), "Checked against sheet")
    await user.type(screen.getByRole("textbox", { name: "Sign-off reference" }), "SIGNED-2")
    await user.click(screen.getByRole("button", { name: "Approve opening" }))
    await user.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: "Approve opening" }))
    expect(await screen.findByText(/Opening is already established/)).toBeVisible()
    expect(screen.queryByText("Verified zero established")).toBeNull()
    expect(screen.queryByRole("link", { name: "View opening posting" })).toBeNull()
    expect(decisions).toBe(1)
  })

  it("blocks self-approval for combined roles and editing a submitted batch", async () => {
    const sameActor = { ...approver, userId: manager.userId, roles: ["MANAGEMENT_APPROVER", "FACTORY_MANAGER"] } satisfies SessionDto
    const { router } = inventory(routesByPath.batch, sameActor)
    expect(await screen.findByText("Independent approval required")).toBeVisible()
    expect(screen.queryByRole("button", { name: "Approve opening" })).toBeNull()
    await act(() => router.navigate(routesByPath.batch + "/edit"))
    expect(await screen.findByText("Editing unavailable")).toBeVisible()
  })

  it("lets only the persisted preparer edit a draft", async () => {
    const { fetch } = inventory(routesByPath.batch + "/edit", approver, (url) =>
      url.pathname.endsWith(batch.id) ? Response.json({ ...batch, status: "draft", submittedAt: null, submittedBy: null }) : undefined)
    expect(await screen.findByText("Editing unavailable")).toBeVisible()
    expect(fetch.mock.calls.some(([, options]) => !!options.method)).toBe(false)
    expect(screen.queryByRole("button", { name: "Save draft" })).toBeNull()
  })

  it("requires sign-off and reason and shows a committed all-zero batch without a posting link", async () => {
    let body: unknown
    const { user } = inventory(routesByPath.batch, approver, (url, request) => {
      if (!url.pathname.endsWith("/approve")) return
      body = JSON.parse(request.body as string)
      return Response.json({
        batch: { ...batch, status: "posted", version: "2", decidedAt: offsets, decidedBy: approver.userId,
          decisionReason: "Checked against sheet", signOffReference: "SIGNED-1" },
        result: { ...receiptResult(id(16)), postingId: null, movementIds: [], effectiveDate: batch.baselineDate, balances: [zero] },
      })
    })
    await user.click(await screen.findByRole("button", { name: "Approve opening" }))
    expect(screen.getByText("Enter a decision reason.")).toBeVisible()
    expect(screen.getByText("Enter the sign-off reference.")).toBeVisible()
    await user.type(screen.getByRole("textbox", { name: "Decision reason" }), "Checked against sheet")
    await user.type(screen.getByRole("textbox", { name: "Sign-off reference" }), "SIGNED-1")
    await user.click(screen.getByRole("button", { name: "Approve opening" }))
    await user.click(within(screen.getByRole("alertdialog")).getByRole("button", { name: "Approve opening" }))
    expect(await screen.findByText("Verified zero established")).toBeVisible()
    expect(screen.getByText("Verified zero")).toBeVisible()
    expect(screen.queryByRole("link", { name: "View opening posting" })).toBeNull()
    expect(body).toEqual({ expectedVersion: "1", reason: "Checked against sheet", signOffReference: "SIGNED-1" })
  })
})
