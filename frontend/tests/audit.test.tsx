import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { afterEach, describe, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import { toApiFilters, validateFilters } from "@/features/audit/filters"
import type { SessionDto } from "@/lib/api/generated/types.gen"
import { zBusinessAuditEventDto, zSecurityAuditEventDto } from "@/lib/api/generated/zod.gen"
import { permissions as p } from "@/lib/auth/permissions"
import { administrator, problem } from "./fixtures/staff"

const id = (number: number) => `20000000-0000-4000-8000-${String(number).padStart(12, "0")}`
const business = "/app/audit/business"
const security = "/app/audit/security"
const approver: SessionDto = {
  ...administrator, userId: id(1), username: "synthetic-approver", displayName: "Synthetic Approver",
  roles: ["MANAGEMENT_APPROVER"], permissions: [p.materialsRead, p.businessAuditRead],
}
const manager: SessionDto = {
  ...administrator, userId: id(2), username: "synthetic-manager", displayName: "Synthetic Manager",
  roles: ["FACTORY_MANAGER"], permissions: [p.materialsRead, p.stockMovementsRead],
}
const receipt = zBusinessAuditEventDto.parse({
  id: id(10), recordedAt: "2026-12-04T11:15:00Z", action: "PostStockReceipt", targetType: "stock_posting", targetId: id(11),
  actor: { id: id(2), displayName: "Synthetic operator" }, reason: null,
  // A W3C trace ID: valid as a correlation ID but not an RFC 4122 UUID.
  correlationId: "d56c694d0fb34640c09f4f5530b12dab",
  before: [{ materialId: id(13), state: { onHand: "1" } }],
  after: { deliveryReference: "DN-SYN-1", positions: [{ materialId: id(13), state: { onHand: "3" } }] },
  relatedReferences: [{ type: "stock_movement", id: id(14) }],
  redactions: [{ path: "after.password", reason: "sensitive" }, { path: "relatedReferences[1]", reason: "unrecognized" }],
})
const roleChange = zSecurityAuditEventDto.parse({
  id: id(20), recordedAt: "2026-12-05T08:00:00Z", action: "authorization.account.changed", targetType: "staff_account",
  targetId: id(21), actor: { id: administrator.userId, username: "synthetic-admin", displayName: "Synthetic Administrator" },
  reason: "Synthetic role review", correlationId: null,
  before: { isActive: true, roleCodes: ["STAFF_VIEWER"] }, after: { isActive: true, roleCodes: ["FACTORY_MANAGER", "STAFF_VIEWER"] },
  approvalReference: "SYN-APPROVAL-1", redactions: [{ path: "after.passwordHash", reason: "sensitive" }],
})
const pageOf = (items: unknown[], page = 1, totalCount = items.length) => Response.json({ items, page, pageSize: 25, totalCount })

type Handler = (url: URL) => Response | undefined
function audit(path: string, account: SessionDto, handler?: Handler) {
  const fetch = vi.fn(async (path: string, request: RequestInit) => {
    const url = new URL(path, window.location.origin)
    if (url.pathname === "/api/v1/auth/me") return Response.json(account)
    if (url.pathname === "/api/v1/auth/csrf") return Response.json({ requestToken: "synthetic-csrf" })
    if (request.method && request.method !== "GET") throw new Error(`Unexpected mutation to ${url.pathname}`)
    const reply = handler?.(url)
    if (reply) return reply
    if (url.pathname === "/api/v1/audit/business") return pageOf([receipt])
    if (url.pathname === "/api/v1/audit/security") return pageOf([roleChange])
    throw new Error(`Unexpected test API path ${url.pathname}`)
  })
  vi.stubGlobal("fetch", fetch)
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  const auditCalls = (kind: "business" | "security") => fetch.mock.calls
    .map(([path, request]) => ({ url: new URL(path, window.location.origin), request }))
    .filter(({ url }) => url.pathname === `/api/v1/audit/${kind}`)
  return { fetch, router, auditCalls, user: userEvent.setup() }
}

afterEach(() => vi.unstubAllGlobals())

describe("audit filter rules", () => {
  it("mirrors the API's exact filter rules and converts UTC dates to a half-open range", () => {
    const empty = { action: "", actor: "", targetType: "", targetId: "", from: "", to: "" }
    expect(validateFilters({ ...empty, action: "PostStockReceipt" })).toEqual({})
    expect(validateFilters({ ...empty, action: "auth.signIn.succeeded" })).toEqual({})
    expect(validateFilters({ ...empty, action: "has space" }).action).toBeDefined()
    expect(validateFilters({ ...empty, action: "a" + "b".repeat(128) }).action).toBeDefined()
    expect(validateFilters({ ...empty, actor: "not-a-uuid" }).actor).toBeDefined()
    expect(validateFilters({ ...empty, targetType: "Stock_Posting" }).targetType).toBeDefined()
    expect(validateFilters({ ...empty, targetId: "x".repeat(129) }).targetId).toBeDefined()
    expect(validateFilters({ ...empty, from: "2026-12-05", to: "2026-12-04" }).to).toBeDefined()
    expect(toApiFilters({ ...empty, actor: "bad" })).toBeUndefined()
    expect(toApiFilters({ ...empty, action: "PostStockReceipt", from: "2026-12-31", to: "2026-12-31" })).toEqual({
      action: "PostStockReceipt", actorId: undefined, targetType: undefined, targetId: undefined,
      from: "2026-12-31T00:00:00Z", to: "2027-01-01T00:00:00Z",
    })
  })
})

describe("audit viewer", () => {
  it("gives a security administrator security audit only, never business audit by default", async () => {
    const { auditCalls } = audit(business, administrator)
    expect(await screen.findByRole("heading", { name: "Access denied" }, { timeout: 5000 })).toBeVisible()
    const nav = screen.getByRole("navigation", { name: "Primary navigation" })
    expect(within(nav).getByRole("link", { name: "Security audit" })).toBeVisible()
    expect(within(nav).queryByRole("link", { name: "Business audit" })).not.toBeInTheDocument()
    expect(auditCalls("business")).toHaveLength(0)
  })

  it("gives a business audit reader business audit only", async () => {
    const { auditCalls, router } = audit(business, approver)
    expect(await screen.findByRole("table", { name: "Business audit events" }, { timeout: 5000 })).toBeVisible()
    const nav = screen.getByRole("navigation", { name: "Primary navigation" })
    expect(within(nav).getByRole("link", { name: "Business audit" })).toBeVisible()
    expect(within(nav).queryByRole("link", { name: "Security audit" })).not.toBeInTheDocument()
    await router.navigate(security)
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
    expect(auditCalls("security")).toHaveLength(0)
  })

  it("denies staff without either audit permission and hides both links", async () => {
    const { auditCalls } = audit(security, manager)
    expect(await screen.findByRole("heading", { name: "Access denied" }, { timeout: 5000 })).toBeVisible()
    const nav = screen.getByRole("navigation", { name: "Primary navigation" })
    expect(within(nav).queryByRole("link", { name: /audit/i })).not.toBeInTheDocument()
    expect(auditCalls("business")).toHaveLength(0)
    expect(auditCalls("security")).toHaveLength(0)
  })

  it("requests newest-first server pages without search and bypasses the HTTP cache", async () => {
    const { auditCalls, user } = audit(business, approver, (url) => url.pathname === "/api/v1/audit/business"
      ? pageOf([receipt], Number(url.searchParams.get("page")), 30) : undefined)
    const table = await screen.findByRole("table", { name: "Business audit events" }, { timeout: 5000 })
    const row = within(table).getByRole("row", { name: /PostStockReceipt/ })
    expect(row).toHaveTextContent("Synthetic operator")
    expect(row).toHaveTextContent("2 withheld")
    const [first] = auditCalls("business")
    expect(Object.fromEntries(first.url.searchParams)).toEqual({ page: "1", pageSize: "25", sort: "recordedAt", direction: "desc" })
    expect(first.request.cache).toBe("no-store")
    expect(screen.queryByRole("searchbox")).not.toBeInTheDocument()
    await user.click(screen.getByRole("button", { name: "Next page" }))
    await waitFor(() => expect(auditCalls("business").some(({ url }) => url.searchParams.get("page") === "2")).toBe(true))
    await user.click(screen.getByRole("button", { name: "Sort by recordedAt" }))
    await waitFor(() => expect(auditCalls("business").at(-1)!.url.searchParams.get("direction")).toBe("asc"))
  })

  it("validates filters before requesting and sends only approved exact filters", async () => {
    const { auditCalls, user } = audit(business, approver)
    await screen.findByRole("table", { name: "Business audit events" }, { timeout: 5000 })
    const requests = auditCalls("business").length
    await user.type(screen.getByRole("textbox", { name: "Actor account ID" }), "not-a-uuid")
    await user.type(screen.getByRole("textbox", { name: "Action" }), "Post Stock")
    await user.click(screen.getByRole("button", { name: "Apply filters" }))
    expect(await screen.findByText("Use a staff account ID.")).toBeVisible()
    expect(screen.getByText(/Use an exact action code/)).toBeVisible()
    expect(auditCalls("business")).toHaveLength(requests)

    await user.clear(screen.getByRole("textbox", { name: "Actor account ID" }))
    await user.type(screen.getByRole("textbox", { name: "Actor account ID" }), id(2))
    await user.clear(screen.getByRole("textbox", { name: "Action" }))
    await user.type(screen.getByRole("textbox", { name: "Action" }), "PostStockReceipt")
    await user.type(screen.getByRole("textbox", { name: "Target type" }), "stock_posting")
    await user.type(screen.getByLabelText("From date (UTC)"), "2026-12-01")
    await user.type(screen.getByLabelText("To date (UTC)"), "2026-12-04")
    await user.click(screen.getByRole("button", { name: "Apply filters" }))
    await waitFor(() => expect(Object.fromEntries(auditCalls("business").at(-1)!.url.searchParams)).toEqual({
      page: "1", pageSize: "25", sort: "recordedAt", direction: "desc", actorId: id(2), action: "PostStockReceipt",
      targetType: "stock_posting", from: "2026-12-01T00:00:00Z", to: "2026-12-05T00:00:00Z",
    }))
    await user.click(screen.getByRole("button", { name: "Clear filters" }))
    await waitFor(() => expect(auditCalls("business").at(-1)!.url.searchParams.has("actorId")).toBe(false))
  })

  it("does not request a URL with an invalid filter and explains it", async () => {
    const { auditCalls } = audit(`${business}?actor=not-a-uuid`, approver)
    expect(await screen.findByText("Use a staff account ID.", undefined, { timeout: 5000 })).toBeVisible()
    expect(auditCalls("business")).toHaveLength(0)
  })

  it("shows redacted business detail read-only and lists withheld paths without values", async () => {
    const { user, auditCalls } = audit(business, approver)
    await screen.findByRole("table", { name: "Business audit events" }, { timeout: 5000 })
    await user.click(screen.getByRole("button", { name: "View PostStockReceipt event details" }))
    const sheet = await screen.findByRole("dialog", { name: "PostStockReceipt" })
    expect(within(sheet).getByText(/DN-SYN-1/)).toBeVisible()
    expect(within(sheet).getByText(id(14))).toBeVisible()
    expect(within(sheet).getByText("d56c694d0fb34640c09f4f5530b12dab")).toBeVisible()
    expect(within(sheet).getByText("after.password")).toBeVisible()
    expect(within(sheet).getByText("Sensitive value withheld")).toBeVisible()
    expect(within(sheet).getByText("Unreviewed field withheld")).toBeVisible()
    expect(within(sheet).queryByRole("button", { name: /edit|delete|export/i })).not.toBeInTheDocument()
    expect(within(sheet).queryByRole("textbox")).not.toBeInTheDocument()
    await user.click(within(sheet).getByRole("button", { name: "Show this actor's events" }))
    await waitFor(() => expect(auditCalls("business").at(-1)!.url.searchParams.get("actorId")).toBe(id(2)))
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument()
  })

  it("shows typed security detail with the account authorization shape only", async () => {
    const { user } = audit(security, administrator)
    const table = await screen.findByRole("table", { name: "Security audit events" }, { timeout: 5000 })
    expect(within(table).getByRole("row", { name: /authorization\.account\.changed/ })).toHaveTextContent("synthetic-admin")
    await user.click(screen.getByRole("button", { name: "View authorization.account.changed event details" }))
    const sheet = await screen.findByRole("dialog", { name: "authorization.account.changed" })
    expect(within(sheet).getByText("STAFF_VIEWER")).toBeVisible()
    expect(within(sheet).getByText("FACTORY_MANAGER, STAFF_VIEWER")).toBeVisible()
    expect(within(sheet).getByText("SYN-APPROVAL-1")).toBeVisible()
    expect(within(sheet).getByText("after.passwordHash")).toBeVisible()
    expect(within(sheet).queryByText(/Related records/)).not.toBeInTheDocument()
  })

  it("treats a server denial as access denied even when the session lists the permission", async () => {
    audit(security, administrator, (url) => url.pathname === "/api/v1/audit/security" ? problem(403, "auth.forbidden") : undefined)
    expect(await screen.findByRole("heading", { name: "Access denied" }, { timeout: 5000 })).toBeVisible()
    expect(screen.queryByRole("table")).not.toBeInTheDocument()
    expect(screen.queryByText("authorization.account.changed")).not.toBeInTheDocument()
  })

  it("explains an empty result and a failure without showing stale rows", async () => {
    let reply: () => Response = () => pageOf([roleChange])
    const { user } = audit(security, administrator, (url) => url.pathname === "/api/v1/audit/security" ? reply() : undefined)
    await screen.findByRole("table", { name: "Security audit events" }, { timeout: 5000 })

    reply = () => pageOf([])
    await user.click(screen.getByRole("button", { name: "Refresh" }))
    expect(await screen.findByRole("heading", { name: "No security audit events yet" })).toBeVisible()

    reply = () => problem(500, "server.error")
    await user.click(screen.getByRole("button", { name: "Refresh" }))
    expect(await screen.findByRole("alert")).toHaveTextContent("Could not load records")
    expect(screen.queryByRole("table")).not.toBeInTheDocument()
  })

  it("closes the detail when the selected event is no longer on the page", async () => {
    audit(`${business}?event=${id(99)}`, approver)
    expect(await screen.findByRole("dialog", { name: "Event unavailable" }, { timeout: 5000 })).toBeVisible()
  })
})
