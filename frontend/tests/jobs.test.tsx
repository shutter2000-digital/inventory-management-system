import { act, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import type {
  AllocationPlanDto, JobDetailDto, JobMaterialDto, JobReadinessDto, JobReservationsResponseDto, MaterialDto, SessionDto,
} from "@/lib/api/generated/types.gen"
import { permissions as p } from "@/lib/auth/permissions"
import { jobAllocationPath, jobPath, jobRequirementPath, jobReservationsPath, jobRevisionPath, jobsPath, newJobPath } from "@/lib/navigation/job-paths"
import { isDeniedDestination, safeDestination } from "@/lib/navigation/registry"
import { administrator, deferred, operationalViewer, problem } from "./fixtures/staff"

const id = (suffix: number) => `24000000-0000-4000-8000-${String(suffix).padStart(12, "0")}`
const at = "2026-12-06T01:02:03Z"
const revision = "9223372036854775802"
const current = "9223372036854775803"
const unit = { id: id(1), name: "Metre", symbol: "m", precision: 6 }
const guide: MaterialDto = {
  id: id(2), code: "GUIDE", name: "Galvanized guide channel", active: true, baseUnitId: unit.id, categoryId: id(3),
  quantityPrecision: 6, openingEstablished: true, lowStockThreshold: null, notes: null, version: "3", createdAt: at, updatedAt: at, unit,
}
const clip: MaterialDto = {
  ...guide, id: id(4), code: "CLIP", name: "Clip", openingEstablished: false, quantityPrecision: 0,
  baseUnitId: id(5), unit: { id: id(5), name: "Piece", symbol: "pc", precision: 0 },
}
const guideLine: JobMaterialDto = {
  materialId: guide.id, code: guide.code, name: guide.name, active: true, baseUnitId: guide.baseUnitId,
  quantityPrecision: guide.quantityPrecision, openingEstablished: true, unitSymbol: unit.symbol,
}
const clipLine: JobMaterialDto = {
  materialId: clip.id, code: clip.code, name: clip.name, active: true, baseUnitId: clip.baseUnitId,
  quantityPrecision: clip.quantityPrecision, openingEstablished: false, unitSymbol: clip.unit.symbol,
}
const manager: SessionDto = {
  ...administrator, userId: id(6), roles: ["FACTORY_MANAGER"], permissions: [
    p.jobsRead, p.jobsCreate, p.jobsUpdate, p.jobsActivate, p.jobsReserve, p.jobsRelease, p.materialsRead, p.stockBalanceRead,
  ],
}
const viewer: SessionDto = {
  ...administrator, userId: id(7), roles: ["STAFF_VIEWER"], permissions: [p.jobsRead],
}
const draft: JobDetailDto = {
  job: {
    id: id(8), jobCardReference: "W-24", title: "Workshop loading door", status: "draft", version: revision,
    currentRequirementRevision: revision, originalApprovedRevision: null, currentApprovedRevision: null, requirementCount: 1,
    createdAt: at, createdBy: manager.userId, updatedAt: at, updatedBy: manager.userId,
  },
  requirementRevision: {
    jobId: id(8), revision, createdAt: at, createdBy: manager.userId, approvedAt: null, approvedBy: null, reason: null,
    lines: [{ id: id(9), material: guideLine, requiredQuantity: "8.000001", version: revision }],
  },
}
const active: JobDetailDto = {
  job: { ...draft.job, status: "active", version: current, currentRequirementRevision: current,
    currentApprovedRevision: current, originalApprovedRevision: current },
  requirementRevision: { ...draft.requirementRevision, revision: current, approvedBy: manager.userId, approvedAt: at, signOffReference: "SUP-BOARD-24" },
}
const readiness: JobReadinessDto = {
  jobId: draft.job.id, jobCardReference: draft.job.jobCardReference, status: "draft", jobVersion: revision, asOf: at,
  currentRequirementRevision: revision, currentApprovedRevision: null, originalApprovedRevision: null,
  hasApprovedRequirements: false, materialObligationsActionable: false, currentAvailabilityDisclosed: false,
  reviewToken: "a".repeat(64), actorCanClose: false, canComplete: false, canCancel: false,
  completionBlocker: "job.invalidClosureState", cancellationBlocker: null, closure: null,
  postIssueWasteRecordingSupported: false, replacementApprovalSupported: false, requirements: [],
}
const materialReadiness: JobReadinessDto["requirements"][number] = {
  requirementId: id(9), requirementVersion: revision, material: guideLine, originalApprovedQuantity: "8.000001",
  approvedQuantity: "8.000001", grossIssued: "10000000000000000000000.125", reusableReturned: "10000000000000000000000.125",
  effectiveNetIssued: "0", effectivePostIssueWaste: "0", nonWasteNetIssued: "0",
  outstandingReserved: "8.000001", unallocatedDemand: "0", remainingIssueDemand: "8.000001",
  coverage: "covered", fullyNetIssued: false, currentAvailable: "33", currentlyCoverableShortage: "0",
  stockVersion: revision, stockPhysicalVersion: revision,
}
const plan: AllocationPlanDto = {
  jobId: draft.job.id, jobCardReference: draft.job.jobCardReference, jobVersion: revision, requirementRevision: revision,
  jobStatus: "draft", asOf: at, emptyBom: false, activationEnabled: true, actorCanActivate: true, planEligible: true, canActivate: true,
  lines: [{ material: guideLine, requirementId: id(9), requirementVersion: revision, stockVersion: current, stockPhysicalVersion: revision,
    requiredQuantity: "8.000001", availableQuantity: "0", proposedAllocation: "0", proposedShortage: "8.000001", eligible: true, ineligibilityReason: null }],
}
const viewed = jobPath(draft.job.id)
const preview = jobAllocationPath(draft.job.id)
const stockPath = jobReservationsPath(draft.job.id)
const api = "/api/v1/jobs"
const job = api + "/" + draft.job.id
const paged = (items: unknown[], page = 1, totalCount = items.length) => ({ items, page, pageSize: 25, totalCount })
const reservedRow: JobReservationsResponseDto["reservations"]["items"][number] = {
  allocatedQuantity: "999999999999.123456", releasedQuantity: "0", consumedQuantity: "0", remainingQuantity: "999999999999.123456",
  material: guideLine, version: revision, id: id(10), requirementId: id(9), eventCount: 1, createdAt: at, createdBy: manager.userId,
}
const reservations: JobReservationsResponseDto = {
  jobCardReference: draft.job.jobCardReference, jobId: draft.job.id, status: "active", currentApprovedRevision: current,
  currentRequirementRevision: current, originalApprovedRevision: current, version: current, hasApprovedRequirements: true,
  requirements: [{
    material: guideLine, requirementId: id(9), requirementVersion: revision, allocatedTotal: reservedRow.allocatedQuantity,
    releasedTotal: "0", consumedTotal: "0", outstandingReserved: reservedRow.remainingQuantity, effectiveNetIssued: "0",
    approvedQuantity: reservedRow.allocatedQuantity, unallocatedDemand: "0", shortage: "0", currentAvailable: "44", currentAvailableDisclosed: false,
  }],
  reservations: { items: [reservedRow], page: 1, pageSize: 25, totalCount: 1 },
}

type Handler = (url: URL, request: RequestInit) => Response | Promise<Response> | undefined
function route(path: string, account = manager, handler?: Handler) {
  const fetch = vi.fn(async (path: string, request: RequestInit) => {
    const url = new URL(path, window.location.origin)
    const response = handler?.(url, request)
    if (response) return response
    if (url.pathname === "/api/v1/auth/me") return Response.json(account)
    if (url.pathname === "/api/v1/auth/csrf") return Response.json({ requestToken: "synthetic-csrf" })
    if (request.method) throw new Error(`Unexpected mutation to ${url.pathname}`)
    switch (url.pathname) {
      case api: return Response.json(paged([draft.job]))
      case job: return Response.json(draft)
      case job + "/readiness": return Response.json(readiness)
      case job + "/allocation-plan": return Response.json(plan)
      case job + "/reservations": return Response.json(reservations)
      case "/api/v1/materials": return Response.json(paged([guide, clip]))
      default: throw new Error(`Unexpected test API request to ${url.pathname}`)
    }
  })
  vi.stubGlobal("fetch", fetch)
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  const app = render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return { ...app, fetch, router, user: userEvent.setup() }
}

const commands = (fetch: ReturnType<typeof route>["fetch"]) => fetch.mock.calls.filter(([, request]) => !!request.method)
const requestKey = (request: RequestInit) => new Headers(request.headers).get("Idempotency-Key")

async function selectMaterial(user: ReturnType<typeof userEvent.setup>, label: string, name: string) {
  await user.click(screen.getByRole("button", { name: label }))
  const picker = await screen.findByRole("dialog", { name: `Choose ${label.toLowerCase()}` })
  await user.click(await within(picker).findByRole("button", { name: new RegExp(name) }))
}

beforeEach(() => sessionStorage.clear())

it("enables only authorized job destinations and verifies the session before protected requests", async () => {
  const pending = deferred<Response>()
  const { fetch, router } = route(viewed, viewer, (url) => url.pathname === "/api/v1/auth/me" ? pending.promise : undefined)
  expect(safeDestination(viewed, viewer)).toBe(viewed)
  expect(safeDestination(jobRevisionPath(draft.job.id, revision), viewer)).toContain(revision)
  expect(safeDestination(newJobPath, viewer)).toBe("/app")
  expect(safeDestination(preview, viewer)).toBe("/app")
  expect(safeDestination(viewed + "/revisions/9223372036854775808", viewer)).toBe("/app")
  expect(safeDestination(viewed + "/revisions/1%2F..", viewer)).toBe("/app")
  expect(isDeniedDestination(viewer, jobRequirementPath(draft.job.id, guide.id))).toBe(true)
  expect(isDeniedDestination(operationalViewer, viewed)).toBe(true)
  await waitFor(() => expect(fetch.mock.calls.map(([path]) => path)).toEqual(["/api/v1/auth/me"]))
  await act(() => pending.resolve(Response.json(viewer)))
  expect(await screen.findByRole("heading", { name: draft.job.title })).toBeVisible()
  expect(within(screen.getByRole("navigation", { name: "Primary navigation" })).getByRole("link", { name: "Jobs" })).toBeVisible()
  expect(screen.queryByRole("link", { name: "Add requirement" })).toBeNull()
  await act(() => router.navigate(preview))
  expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
  expect(fetch.mock.calls.some(([path]) => /allocation-plan|\/materials|\/stock\//.test(path))).toBe(false)
})

it("filters the job list by lifecycle and literal search with bounded server sorting and paging", async () => {
  const { fetch, user } = route(jobsPath + "?status=active&page=2&sort=jobCardReference&direction=asc", manager, (url) => {
    if (url.pathname === api) return Response.json(paged([active.job], Number(url.searchParams.get("page")), 55))
  })
  expect(await screen.findByRole("table", { name: "Jobs" }, { timeout: 5000 })).toHaveTextContent("Active")
  expect(fetch.mock.calls.some(([path]) => path.includes("status=active") && path.includes("page=2")
    && path.includes("sort=jobCardReference") && path.includes("direction=asc"))).toBe(true)
  await user.type(screen.getByRole("searchbox", { name: "Search jobs" }), "West / A")
  await waitFor(() => expect(fetch.mock.calls.some(([path]) => path.includes("search=West+%2F+A") && path.includes("page=1"))).toBe(true))
  expect(fetch.mock.calls.some(([path]) => path.includes("requirement-revisions"))).toBe(false)
})

it("validates draft precision and duplicate materials, keeps conflict inputs and navigates by the nested job ID", async () => {
  let saves = 0
  const { user, fetch, router } = route(newJobPath, manager, (url, request) => {
    if (url.pathname === api && request.method === "POST") {
      return ++saves === 1 ? problem(409, "job.duplicateReference") : Response.json(draft, { status: 201 })
    }
  })
  await user.type(await screen.findByRole("textbox", { name: "Job reference" }), "W-24")
  await user.type(screen.getByRole("textbox", { name: "Job title" }), draft.job.title)
  await user.click(screen.getByRole("button", { name: "Add material" }))
  await selectMaterial(user, "Material 1", "GUIDE")
  await user.type(screen.getByRole("textbox", { name: "Required quantity (m)" }), "8.000001")
  await user.click(screen.getByRole("button", { name: "Add material" }))
  await selectMaterial(user, "Material 2", "GUIDE")
  await user.click(screen.getByRole("button", { name: "Save draft" }))
  expect(screen.getByText("This material already has a requirement.")).toBeVisible()
  expect(commands(fetch)).toHaveLength(0)
  await selectMaterial(user, "Material 2", "CLIP")
  await user.type(screen.getByRole("textbox", { name: "Required quantity (pc)" }), "1.5")
  await user.click(screen.getByRole("button", { name: "Save draft" }))
  expect(screen.getByText("Use a whole number for this material.")).toBeVisible()
  expect(commands(fetch)).toHaveLength(0)
  await user.clear(screen.getByRole("textbox", { name: "Required quantity (pc)" }))
  await user.type(screen.getByRole("textbox", { name: "Required quantity (pc)" }), "2")
  await user.click(screen.getByRole("button", { name: "Save draft" }))
  expect(await screen.findByText("A job already uses this reference.")).toBeVisible()
  expect(screen.getByRole("textbox", { name: "Required quantity (m)" })).toHaveValue("8.000001")
  expect(screen.getByRole("textbox", { name: "Job reference" })).toHaveValue("W-24")
  await user.type(screen.getByRole("textbox", { name: "Job reference" }), "A")
  await user.click(screen.getByRole("button", { name: "Save draft" }))
  await waitFor(() => expect(router.state.location.pathname).toBe(viewed))
  const [, first] = commands(fetch)[0]
  const [, second] = commands(fetch)[1]
  expect(JSON.parse(String(second.body)).requirements).toEqual([
    { materialId: guide.id, requiredQuantity: "8.000001" }, { materialId: clip.id, requiredQuantity: "2" },
  ])
  expect(requestKey(second)).not.toBe(requestKey(first))
  expect(await screen.findByText("Change saved")).toBeVisible()
  expect(screen.queryByRole("button", { name: /remove requirement/i })).toBeNull()
})

it("refreshes an existing draft requirement without a catalogue lookup or overwriting proposed input", async () => {
  const editor = { ...viewer, permissions: [p.jobsRead, p.jobsUpdate] }
  const changed = { ...draft, job: { ...draft.job, version: current }, requirementRevision: { ...draft.requirementRevision,
    lines: [{ ...draft.requirementRevision.lines[0], version: current, requiredQuantity: "5" }] } }
  let stale = false
  const updatePath = job + "/requirements/" + guide.id
  const { fetch, user } = route(jobRequirementPath(draft.job.id, guide.id), editor, (url, request) => {
    if (url.pathname === job && stale) return Response.json(changed)
    if (url.pathname === updatePath && request.method === "PUT") {
      if (stale) return Response.json(changed)
      stale = true
      return problem(409, "resource.staleVersion")
    }
  })
  const quantity = await screen.findByRole("textbox", { name: "Required quantity (m)" })
  await user.clear(quantity)
  await user.type(quantity, "6.750001")
  await user.type(screen.getByRole("textbox", { name: "Reason for change" }), "Update measured length")
  await user.click(screen.getByRole("button", { name: "Save requirement" }))
  expect(await screen.findByRole("button", { name: "Refresh draft" })).toBeVisible()
  expect(screen.getByRole("button", { name: "Save requirement" })).toBeDisabled()
  await user.click(screen.getByRole("button", { name: "Refresh draft" }))
  expect(await screen.findByText("5 m")).toBeVisible()
  expect(quantity).toHaveValue("6.750001")
  expect(screen.getByRole("textbox", { name: "Reason for change" })).toHaveValue("Update measured length")
  await user.click(screen.getByRole("button", { name: "Save requirement" }))
  await waitFor(() => expect(commands(fetch)).toHaveLength(2))
  expect(commands(fetch).map(([, request]) => JSON.parse(String(request.body)))).toEqual([
    { expectedJobVersion: revision, expectedRequirementVersion: revision, reason: "Update measured length", requiredQuantity: "6.750001" },
    { expectedJobVersion: current, expectedRequirementVersion: current, reason: "Update measured length", requiredQuantity: "6.750001" },
  ])
  expect(fetch.mock.calls.some(([path]) => path.startsWith("/api/v1/materials"))).toBe(false)
})

it("clears the draft form and denies a second write after the server revokes access", async () => {
  let revoked = false
  const { fetch, user, router } = route(jobRequirementPath(draft.job.id, guide.id), manager, (url, request) => {
    if (url.pathname === "/api/v1/auth/me" && revoked) return Response.json(viewer)
    if (url.pathname === job + "/requirements/" + guide.id && request.method === "PUT") {
      revoked = true
      return problem(403, "auth.forbidden")
    }
  })
  await user.type(await screen.findByRole("textbox", { name: "Reason for change" }), "Synthetic evidence for the original actor")
  await user.click(screen.getByRole("button", { name: "Save requirement" }))
  expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
  expect(screen.queryByDisplayValue("Synthetic evidence for the original actor")).toBeNull()
  expect(screen.queryByRole("button", { name: "Save requirement" })).toBeNull()
  await user.click(screen.getByRole("link", { name: "Return to workspace" }))
  await act(() => router.navigate(viewed))
  expect(await screen.findByRole("heading", { name: draft.job.title })).toBeVisible()
  expect(screen.queryByRole("link", { name: "Add requirement" })).toBeNull()
  expect(commands(fetch)).toHaveLength(1)
})

it("submits a verified zero allocation with the exact reviewed tokens and an optional sign-off", async () => {
  const result = {
    job: active, allocations: [{ allocatedQuantity: "0", materialId: guide.id, requiredQuantity: "8.000001",
      requirementId: id(9), unitSymbol: unit.symbol, baseUnitId: unit.id, quantityPrecision: 6, shortage: "8.000001",
      eventId: null, reservationId: null, positionPhysicalVersion: revision, positionVersion: current }],
    approvedAt: at, approvedBy: manager.userId, committedAt: at, effectiveDate: "2026-12-06", operationId: id(11),
    reason: "Release the approved BOM", reviewedDraftRevision: revision, signOffReference: null,
    resultReferences: [{ type: "job", id: draft.job.id }],
  }
  let committed = false
  const { user, fetch } = route(preview, manager, (url, request) => {
    if (url.pathname === job && committed) return Response.json(active)
    if (url.pathname === job + "/activate" && request.method === "POST") {
      committed = true
      return Response.json(result)
    }
  })
  await user.click(await screen.findByRole("button", { name: "Review activation" }))
  expect(screen.getByText("Enter a reason.")).toBeVisible()
  expect(screen.getByRole("textbox", { name: "Activation reason" })).toHaveFocus()
  const table = screen.getByRole("table", { name: "Allocation by material" })
  expect(within(table).getAllByText("0 m")).toHaveLength(2)
  await user.type(screen.getByRole("textbox", { name: "Activation reason" }), result.reason)
  await user.click(screen.getByRole("button", { name: "Review activation" }))
  const dialog = await screen.findByRole("alertdialog", { name: "Confirm job activation" })
  expect(within(dialog).getByRole("button", { name: "Back to form" })).toHaveFocus()
  await user.click(within(dialog).getByRole("button", { name: "Activate job" }))
  expect(await screen.findByRole("heading", { name: "Original activation result" })).toBeVisible()
  expect(JSON.parse(String(commands(fetch)[0][1].body))).toEqual({
    expectedJobVersion: revision, expectedRequirementRevision: revision, reason: result.reason, signOffReference: null,
    allocations: [{ expectedStockVersion: current, materialId: guide.id, proposedAllocation: "0", requiredQuantity: "8.000001", requirementId: id(9) }],
  })
  expect(fetch.mock.calls.filter(([path]) => path === job).length).toBeGreaterThan(1)
})

it("reports inactive and pending-opening plan blockers while keeping mutation controls unavailable", async () => {
  const blocked: AllocationPlanDto = { ...plan, activationEnabled: false, actorCanActivate: false, planEligible: false, canActivate: false,
    lines: [
      { ...plan.lines[0], material: { ...guideLine, active: false }, availableQuantity: null, eligible: false, ineligibilityReason: "material_inactive" },
      { ...plan.lines[0], material: clipLine, requirementId: id(12), requiredQuantity: "2", availableQuantity: null, proposedShortage: "2",
        eligible: false, ineligibilityReason: "opening_required" },
    ] }
  const { fetch } = route(preview, { ...manager, permissions: manager.permissions.filter((grant) => grant !== p.jobsActivate) },
    (url) => url.pathname === job + "/allocation-plan" ? Response.json(blocked) : undefined)
  const table = await screen.findByRole("table", { name: "Allocation by material" })
  for (const display of ["Inactive material", "Pending opening", "Opening required", "0 pc"]) expect(within(table).getByText(display)).toBeVisible()
  for (const label of ["Activation service", "Your activation permission", "Plan eligibility", "Activation"]) expect(screen.getByText(label, { exact: true })).toBeVisible()
  expect(screen.queryByRole("button", { name: "Review activation" })).toBeNull()
  expect(commands(fetch)).toHaveLength(0)
})

it("keeps authorized readiness and reservation summaries exact and redacts undisclosed stock data", async () => {
  const { user, fetch } = route(viewed, viewer, (url) => {
    if (url.pathname === job) return Response.json(active)
    if (url.pathname === job + "/readiness") return Response.json({ ...readiness, status: "active",
      currentRequirementRevision: current, currentApprovedRevision: current, originalApprovedRevision: current,
      hasApprovedRequirements: true, materialObligationsActionable: true, requirements: [materialReadiness,
        { ...materialReadiness, material: clipLine, requirementId: id(12), grossIssued: "20", reusableReturned: "20" }] })
  })
  const table = await screen.findByRole("table", { name: "Readiness by material" })
  expect(within(table).getAllByText("10000000000000000000000.125 m")).toHaveLength(2)
  expect(within(table).getAllByText("20 pc")).toHaveLength(2)
  expect(within(table).getAllByText("Covered")).toHaveLength(2)
  expect(within(table).getAllByText("Net issue incomplete")).toHaveLength(2)
  expect(within(table).queryByText("Free stock")).toBeNull()
  expect(screen.queryByText(readiness.reviewToken!)).toBeNull()
  expect(screen.queryByRole("link", { name: /Request overrun|Request exceptional closure|Request reduction/ })).toBeNull()
  expect(screen.queryByRole("button", { name: "Print job material summary" })).toBeNull()
  expect(screen.getByText("SUP-BOARD-24")).toBeVisible()
  expect(fetch.mock.calls.some(([path]) => path.includes("requirement-revisions"))).toBe(false)
  await user.click(screen.getByRole("link", { name: "Reservations" }))
  const summary = await screen.findByRole("table", { name: "Commitments by material" })
  expect(within(summary).queryByText("Free stock")).toBeNull()
  expect(within(summary).queryByText("44 m")).toBeNull()
  expect(screen.queryByRole("button", { name: "Release" })).toBeNull()
  expect(fetch.mock.calls.some(([path]) => /\/stock\/|\/materials/.test(path))).toBe(false)
})

it("validates a release with exact arithmetic and preserves its proposed quantity through an explicit refresh", async () => {
  let writes = 0
  const { user, fetch } = route(stockPath, manager, (url, request) => {
    if (url.pathname === job + "/reservations/release" && request.method === "POST") {
      writes++
      return problem(409, "resource.staleVersion")
    }
    if (url.pathname === job + "/reservations" && writes) return Response.json({ ...reservations,
      reservations: { ...reservations.reservations, items: [{ ...reservedRow, version: current }] } })
  })
  await user.click(await screen.findByRole("button", { name: "Release" }))
  const quantity = screen.getByRole("textbox", { name: "Quantity (m)" })
  await user.type(quantity, "999999999999.123457")
  await user.type(screen.getByRole("textbox", { name: "Reason" }), "Return surplus to free stock")
  await user.click(screen.getByRole("button", { name: "Review release" }))
  expect(screen.getByText("Enter a quantity within the source reservation.")).toBeVisible()
  expect(commands(fetch)).toHaveLength(0)
  await user.click(screen.getByRole("button", { name: "Use full remaining quantity" }))
  await user.click(screen.getByRole("button", { name: "Review release" }))
  await user.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "Release reservation" }))
  expect(await screen.findByRole("button", { name: "Refresh review" })).toBeVisible()
  expect(screen.getByRole("button", { name: "Review release" })).toBeDisabled()
  await user.click(screen.getByRole("button", { name: "Refresh review" }))
  expect(await screen.findByText(/Review refreshed./)).toBeVisible()
  expect(quantity).toHaveValue("999999999999.123456")
  expect(screen.getByRole("textbox", { name: "Reason" })).toHaveValue("Return surplus to free stock")
  expect(JSON.parse(String(commands(fetch)[0][1].body)).lines).toEqual([{
    expectedReservationVersion: revision, materialId: guide.id, requirementId: id(9), reservationId: id(10), quantity: "999999999999.123456",
  }])
})

it("keeps an absent operation unknown, then refreshes and links both jobs after recovered reallocation", async () => {
  const key = id(13)
  const marker = { id: key, userId: manager.userId, action: "ReallocateJobStock" }
  sessionStorage.setItem(`ims-pending-business-operation:${manager.userId}`, JSON.stringify(marker))
  const other = route(jobsPath, viewer)
  await screen.findByRole("table", { name: "Jobs" })
  expect(screen.queryByText("Outcome unknown")).toBeNull()
  expect(other.fetch.mock.calls.some(([path]) => path.includes("/operations/"))).toBe(false)
  other.unmount()
  other.router.dispose()

  let attempts = 0
  const { fetch, user } = route(stockPath, manager, (url) => {
    if (url.pathname === "/api/v1/operations/" + key) {
      if (++attempts === 1) return problem(404, "resource.notFound")
      return Response.json({ operationId: key, operation: marker.action, committedAt: at, status: "committed",
        resultReferences: [{ type: "job", id: draft.job.id }, { type: "job", id: id(14) }] })
    }
  })
  await user.click(await screen.findByRole("button", { name: "Check operation status" }))
  expect(await screen.findByText(/no visible committed result yet/i)).toBeVisible()
  expect(screen.queryByRole("button", { name: "Retry same request" })).toBeNull()
  const readsBefore = fetch.mock.calls.filter(([path]) => path.startsWith(job + "/reservations")).length
  await user.click(screen.getByRole("button", { name: "Check operation status" }))
  expect(await screen.findByRole("link", { name: "View source job" })).toHaveAttribute("href", viewed)
  expect(screen.getByRole("link", { name: "View destination job" })).toHaveAttribute("href", jobPath(id(14)))
  await waitFor(() => expect(fetch.mock.calls.filter(([path]) => path.startsWith(job + "/reservations")).length).toBeGreaterThan(readsBefore))
  expect(commands(fetch)).toHaveLength(0)
})
