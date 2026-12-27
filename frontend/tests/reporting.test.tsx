import { fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import { downloadReportCsv } from "@/features/reporting/export"
import type { ReportBalanceRow, SessionDto } from "@/lib/api/generated/types.gen"
import { administrator, deferred, problem } from "./fixtures/staff"

const manager: SessionDto = {
  ...administrator, roles: ["FACTORY_MANAGER"],
  permissions: ["reports.read", "materials.read", "stock.balance.read", "stock.movements.read",
    "jobs.read", "counts.read", "adjustments.read", "suppliers.read"],
}
const pending: ReportBalanceRow = {
  active: true, available: null, baseUnitId: "91ad2172-cd49-46d8-8326-5cd630956ab1",
  categoryName: "Synthetic material", code: "RPT-MAT", lowStockStatus: "uninitialized", lowStockThreshold: "0",
  materialId: "44d1b428-cd54-4902-b6c9-a91f2c613deb", name: "Pending material", onHand: null,
  openingEstablished: false, reserved: null, unit: { precision: 3, symbol: "m" },
}
const later: ReportBalanceRow = { ...pending, code: "RPT-NEXT", name: "Next material" }
const empty = { items: [], page: 1, pageSize: 25, totalCount: 0 }
const first = { timeout: 10_000 }

function renderReport(path: string, account: SessionDto, reply: (url: URL) => Response | Promise<Response>) {
  const calls: URL[] = []
  vi.stubGlobal("fetch", vi.fn(async (raw: string) => {
    const url = new URL(raw, location.origin)
    if (url.pathname === "/api/v1/auth/me") return Response.json(account)
    if (url.pathname === "/api/v1/auth/csrf") return Response.json({ requestToken: "synthetic-token" })
    calls.push(url)
    return reply(url)
  }))
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return { calls }
}

beforeEach(() => sessionStorage.clear())
vi.setConfig({ testTimeout: 15_000 })

it("shows pending stock separately and preserves exact unit totals across server pages", async () => {
  const { calls } = renderReport("/app/reports?active=true", manager, (url) => {
    const page = Number(url.searchParams.get("page"))
    return Response.json({
      ...empty, page, totalCount: 26, items: [page === 1 ? pending : later],
      basis: "current", asOf: "2026-12-08T04:00:00Z",
      unitTotals: [{ baseUnitId: pending.baseUnitId, unit: "m", onHand: "1000000000000.123456", reserved: "0", available: "1000000000000.123456" },
        { baseUnitId: pending.materialId, unit: "ea", onHand: "4", reserved: "0", available: "4" }],
    })
  })
  const balances = await screen.findByRole("table", { name: "Current stock balances" }, first)
  expect(within(balances).getByText("Pending opening")).toBeVisible()
  expect(within(balances).getAllByText("Unavailable")).toHaveLength(3)
  const totals = screen.getByRole("table", { name: "Totals by unit" })
  expect(within(totals).getAllByText("1000000000000.123456")).toHaveLength(2)
  expect(within(totals).getByRole("rowheader", { name: "ea" })).toBeVisible()
  expect(calls[0].searchParams.get("active")).toBe("true")
  fireEvent.click(screen.getByRole("button", { name: "Next page" }))
  expect(await screen.findByText("Next material", {}, first)).toBeVisible()
  expect(calls.at(-1)?.searchParams.get("page")).toBe("2")
  expect(screen.getByText(/Historical as-of balances are unavailable/)).toBeVisible()
})

it("hides reporting navigation and rejects a direct URL for Staff Viewer with reports.read", async () => {
  const { calls } = renderReport("/app/dashboard", { ...manager, roles: ["STAFF_VIEWER"] }, () => Response.json(empty))
  expect(await screen.findByRole("heading", { name: "Access denied" }, first)).toBeVisible()
  const nav = screen.getByRole("navigation", { name: "Primary navigation" })
  expect(within(nav).queryByRole("link", { name: /^(Dashboard|Reports)$/ })).toBeNull()
  expect(calls).toEqual([])
})

it("prevents a restricted manager view from issuing its query", async () => {
  const { calls } = renderReport("/app/reports?view=jobs", { ...manager, permissions: ["reports.read", "counts.read"] },
    () => Response.json(empty))
  expect(await screen.findByText("Access denied", {}, first)).toBeVisible()
  expect(screen.getByRole("link", { name: "Physical counts" })).toBeVisible()
  expect(screen.queryByRole("link", { name: "Job usage and shortages" })).toBeNull()
  expect(calls).toEqual([])
})

it("validates date ranges before querying and resets the page when filters change", async () => {
  const { calls } = renderReport("/app/reports?view=movements&page=2&type=receipt&from=2026-12-08&to=2026-12-07",
    manager, () => Response.json(empty))
  expect(await screen.findByText("Use a date on or after the from date.", {}, first)).toBeVisible()
  expect(calls).toEqual([])
  fireEvent.change(screen.getByLabelText("To date (Colombo)"), { target: { value: "2026-12-09" } })
  await waitFor(() => expect(calls.at(-1)?.pathname).toBe("/api/v1/reports/movements"))
  expect(calls.at(-1)?.searchParams.get("page")).toBe("1")
  expect(calls.at(-1)?.searchParams.get("type")).toBe("receipt")
  expect(calls.at(-1)?.searchParams.get("to")).toBe("2026-12-09")
  expect(await screen.findByText("No matching records", {}, first)).toBeVisible()
})

it("shows loading and removes dashboard data on a forbidden response", async () => {
  const response = deferred<Response>()
  let requests = 0
  renderReport("/app/dashboard", manager, () => ++requests === 1 ? response.promise : problem(403, "auth.forbidden"))
  expect(await screen.findByText("Loading dashboard…", {}, first)).toBeVisible()
  response.resolve(Response.json({ activeCount: 4, initializedActiveCount: 3, lowStockCount: 0, shortageCount: 0,
    lowStock: [], recentMovements: [], shortages: [], basis: "current" }))
  expect(await screen.findByRole("heading", { name: "Active materials" }, first)).toBeVisible()
  fireEvent.click(screen.getByRole("button", { name: "Refresh dashboard" }))
  expect(await screen.findByRole("heading", { name: "Access denied" }, first)).toBeVisible()
  expect(screen.queryByRole("heading", { name: "Active materials" })).toBeNull()
})

it("warns about retained rows after a failed refresh and hides them after access is denied", async () => {
  const refresh = deferred<Response>()
  let requests = 0
  renderReport("/app/reports", manager, () => {
    if (++requests === 1) return Response.json({ ...empty, items: [pending], totalCount: 1,
      basis: "current", asOf: "2026-12-08T04:00:00Z", unitTotals: [] })
    return requests === 2 ? refresh.promise : problem(403, "auth.forbidden")
  })
  expect(await screen.findByText(pending.name)).toBeVisible()
  fireEvent.click(screen.getByRole("button", { name: "Refresh" }))
  expect(await screen.findByText(/Refreshing records/)).toBeVisible()
  refresh.resolve(problem(500, "server.error"))
  expect(await screen.findByText(/last successful request/)).toBeVisible()
  expect(screen.getByText(pending.name)).toBeVisible()
  fireEvent.click(screen.getByRole("button", { name: "Refresh" }))
  expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
  expect(screen.queryByText(pending.name)).toBeNull()
})

it("shows a job's approved quantities and exact shortage only from the usage response", async () => {
  const job = "41f589d8-86bc-4611-ad29-a792a72a0532"
  const { calls } = renderReport("/app/reports?view=jobs&shortagesOnly=true", manager, () => Response.json({
    ...empty, totalCount: 1, items: [{
      jobId: job, jobStatus: "active", materialId: pending.materialId, materialCode: pending.code, baseUnitId: pending.baseUnitId,
      unit: "m", originalApproved: "10", currentApproved: "12", grossIssued: "5.5", reusableReturned: "0.25",
      replacementIssued: "0", replacementReturned: "0", overrunIssued: "0", overrunReturned: "0",
      netIssued: "5.25", postIssueWaste: "0", reserved: "4", shortage: "2.75",
    }],
  }))
  const table = await screen.findByRole("table", { name: "Job material usage" }, first)
  expect(within(table).getByRole("cell", { name: "2.75 m" })).toBeVisible()
  expect(within(table).getByRole("link", { name: "Job 41f589d8" })).toHaveAttribute("href", "/app/jobs/" + job)
  expect(calls[0].searchParams.get("shortagesOnly")).toBe("true")
})

const wasteRow = {
  id: "5c1f63e1-2d0f-4b47-9a10-6a3c39a2e001", kind: "post_issue_waste", stockEffect: "none", effectiveDate: "2026-12-07",
  recordedAt: "2026-12-07T05:00:00Z", materialId: pending.materialId, materialCode: "RPT-MAT", materialName: "Synthetic material",
  baseUnitId: pending.baseUnitId, unit: "m", quantity: "1.250", jobId: "7f6a9c50-3a8e-4b8f-9d2e-0c4f1e2a3b4c",
  jobReference: "SYN-JOB-7", issueMovementId: "2b4d6f80-1a3c-4e5f-8a9b-0c1d2e3f4a5b", postingId: null,
}

it("lists returns and wastage with stock effect, job and per-material totals, sending date and type filters", async () => {
  const { calls } = renderReport("/app/reports?view=returnsWaste&type=post_issue_waste&from=2026-12-01&to=2026-12-07", manager, () =>
    Response.json({ ...empty, basis: "range", from: "2026-12-01", to: "2026-12-07", totalCount: 1, items: [wasteRow],
      materialTotals: [{ materialId: pending.materialId, materialCode: "RPT-MAT", baseUnitId: pending.baseUnitId, unit: "m",
        reusableReturned: "0", inStockWaste: "0", postIssueWaste: "1.250" }] }))
  const table = await screen.findByRole("table", { name: "Returns and wastage" }, first)
  expect(within(table).getByText("Post-issue waste")).toBeVisible()
  expect(within(table).getByText("No stock change")).toBeVisible()
  expect(within(table).getByRole("link", { name: "SYN-JOB-7" })).toBeVisible()
  const totals = screen.getByRole("table", { name: "Returns and wastage totals by material" })
  expect(within(totals).getByRole("rowheader", { name: "RPT-MAT" })).toBeVisible()
  const request = calls.find((url) => url.pathname === "/api/v1/reports/returns-waste")!
  expect(request.searchParams.get("type")).toBe("post_issue_waste")
  expect(request.searchParams.get("from")).toBe("2026-12-01")
  expect(request.searchParams.get("to")).toBe("2026-12-07")
})

it("shows post-issue waste in job usage and prints the current view with its filters", async () => {
  const print = vi.fn()
  vi.stubGlobal("print", print)
  renderReport("/app/reports?view=jobs", manager, () => Response.json({ ...empty, totalCount: 1, items: [{
    jobId: wasteRow.jobId, jobStatus: "active", materialId: pending.materialId, materialCode: "RPT-MAT", baseUnitId: pending.baseUnitId,
    unit: "m", originalApproved: "5", currentApproved: "5", grossIssued: "3", reusableReturned: "1", netIssued: "2",
    replacementIssued: "0.75", replacementReturned: "0.125", overrunIssued: "0", overrunReturned: "0",
    postIssueWaste: "1", reserved: "0", shortage: "3" }] }))
  const table = await screen.findByRole("table", { name: "Job material usage" }, first)
  expect(within(table).getByRole("columnheader", { name: "Post-issue waste" })).toBeVisible()
  expect(within(table).getByRole("columnheader", { name: "Overrun issued" })).toBeVisible()
  expect(within(table).getByRole("cell", { name: "0.75 m" })).toBeVisible()
  expect(within(table).getByRole("cell", { name: "0.125 m" })).toBeVisible()
  fireEvent.click(screen.getByRole("button", { name: "Print" }))
  expect(print).toHaveBeenCalledOnce()
})

it("hides the returns and wastage view without jobs.read", async () => {
  const { calls } = renderReport("/app/reports?view=returnsWaste",
    { ...manager, permissions: manager.permissions.filter((key) => key !== "jobs.read") }, () => Response.json(empty))
  expect(await screen.findByText("Access denied", {}, first)).toBeVisible()
  expect(screen.queryByRole("link", { name: "Returns and wastage" })).toBeNull()
  expect(calls.some((url) => url.pathname === "/api/v1/reports/returns-waste")).toBe(false)
})

const exporter: SessionDto = { ...manager, permissions: [...manager.permissions, "reports.export"] }

it("offers CSV download only with reports.export", async () => {
  renderReport("/app/reports?view=returnsWaste", manager, () => Response.json({ ...empty, basis: "range", from: null, to: null, materialTotals: [] }))
  await screen.findByText("There are no records in this report.", {}, first)
  expect(screen.queryByRole("button", { name: "Download CSV" })).toBeNull()
})

it("downloads the filtered report as CSV without paging and names the file from the server", async () => {
  const createObjectURL = vi.fn(() => "blob:synthetic")
  Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() })
  const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (this: HTMLAnchorElement) {
    expect(this.download).toBe("ims-stock-balances-20261208-0930.csv")
  })
  const { calls } = renderReport("/app/reports?lowStock=low&active=true", exporter,
    (url) => url.pathname.endsWith("/export")
      ? new Response("Code\r\n", { headers: { "Content-Type": "text/csv; charset=utf-8",
        "Content-Disposition": "attachment; filename=ims-stock-balances-20261208-0930.csv" } })
      : Response.json({ ...empty, basis: "current", asOf: "2026-12-08T04:00:00Z", unitTotals: [] }))
  fireEvent.click(await screen.findByRole("button", { name: "Download CSV" }, first))
  await waitFor(() => expect(click).toHaveBeenCalledOnce())
  const request = calls.find((url) => url.pathname === "/api/v1/reports/stock-balances/export")!
  expect(request.searchParams.get("lowStock")).toBe("low")
  expect(request.searchParams.get("active")).toBe("true")
  expect(calls.find((url) => url.pathname === "/api/v1/reports/stock-balances")!.searchParams.has("page")).toBe(true)
  expect(request.searchParams.has("page")).toBe(false)
  expect(request.searchParams.has("pageSize")).toBe(false)
  expect(createObjectURL).toHaveBeenCalledOnce()
  click.mockRestore()
})

it("does not download a late CSV after the original staff session ends", async () => {
  const scope = new AbortController()
  const pending = deferred<Response>()
  const click = vi.spyOn(HTMLAnchorElement.prototype, "click")
  vi.stubGlobal("fetch", vi.fn(() => pending.promise))
  try {
    const result = downloadReportCsv("/api/v1/reports/job-usage/export", {}, scope.signal)
    scope.abort()
    pending.resolve(new Response("Synthetic job", { headers: { "Content-Type": "text/csv" } }))
    await expect(result).rejects.toMatchObject({ name: "AbortError" })
    expect(click).not.toHaveBeenCalled()
  } finally {
    click.mockRestore()
  }
})

it("explains a refused export that is too large", async () => {
  renderReport("/app/reports?view=jobs", exporter, (url) => url.pathname.endsWith("/export")
    ? problem(422, "report.exportTooLarge")
    : Response.json(empty))
  await screen.findByText("There are no records in this report.", {}, first)
  fireEvent.click(screen.getByRole("button", { name: "Download CSV" }))
  expect(await screen.findByRole("alert")).toHaveTextContent(/at most 10,000/)
})
