import { fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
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

it("shows a job's approved quantities and exact shortage only from the usage response", async () => {
  const job = "41f589d8-86bc-4611-ad29-a792a72a0532"
  const { calls } = renderReport("/app/reports?view=jobs&shortagesOnly=true", manager, () => Response.json({
    ...empty, totalCount: 1, items: [{
      jobId: job, jobStatus: "active", materialId: pending.materialId, materialCode: pending.code, baseUnitId: pending.baseUnitId,
      unit: "m", originalApproved: "10", currentApproved: "12", grossIssued: "5.5", reusableReturned: "0.25",
      netIssued: "5.25", reserved: "4", shortage: "2.75",
    }],
  }))
  const table = await screen.findByRole("table", { name: "Job material usage" }, first)
  expect(within(table).getByRole("cell", { name: "2.75 m" })).toBeVisible()
  expect(within(table).getByRole("link", { name: "Job 41f589d8" })).toHaveAttribute("href", "/app/jobs/" + job)
  expect(calls[0].searchParams.get("shortagesOnly")).toBe("true")
})
