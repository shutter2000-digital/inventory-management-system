import { act, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import { newIssueLine, prepareIssue, type IssueContext, type IssueDraft } from "@/features/stock/issue-review"
import type {
  IssueDispositionsDto, JobMaterialDto, JobReadinessDto, JobReservationDto, JobReservationsResponseDto,
  SessionDto, StockBalanceDto, StockMovementDto,
} from "@/lib/api/generated/types.gen"
import { permissions as p } from "@/lib/auth/permissions"
import { dispositionsPath, issuePath, returnSourcePath } from "@/lib/navigation/inventory-paths"
import { jobClosurePath, jobIssuePath, jobPath } from "@/lib/navigation/job-paths"
import { safeDestination } from "@/lib/navigation/registry"
import { administrator, problem } from "./fixtures/staff"

const id = (n: number) => `25000000-0000-4000-8000-${String(n).padStart(12, "0")}`
const date = "2026-12-06"
const at = date + "T18:25:13Z"
const jobId = id(2)
const materialId = id(3)
const movementId = id(4)
const requirementId = id(5)
const version = "9223372036854775800"
const nextVersion = "9223372036854775801"
const unit = { id: id(6), name: "Metre", precision: 2, symbol: "m" }
const stock: StockBalanceDto = { active: true, asOf: at, available: "4.00", categoryName: "Rails", code: "RAIL", name: "Test guide rail",
  materialId, onHand: "5.00", reserved: "1.00", openingEstablished: true, version, physicalVersion: version, unit,
  lowStockStatus: "normal", lowStockThreshold: null }
const material: JobMaterialDto = { materialId, name: stock.name, code: stock.code, active: true, baseUnitId: unit.id,
  openingEstablished: true, quantityPrecision: 2, unitSymbol: unit.symbol }
const commitment: JobReservationsResponseDto["requirements"][number] = {
  requirementId, material, requirementVersion: version, allocatedTotal: "1.00", approvedQuantity: "5.00", consumedTotal: "0",
  releasedTotal: "0", outstandingReserved: "1.00", effectiveNetIssued: "0", unallocatedDemand: "4.00", shortage: "4.00",
  currentAvailable: "4.00", currentAvailableDisclosed: true,
}
const activeJob = { id: jobId, jobCardReference: "JOB-25", title: "Test guide rail installation" }
const reservation: JobReservationDto = { id: id(7), requirementId, material, version, remainingQuantity: "1.00", releasedQuantity: "0",
  consumedQuantity: "0", allocatedQuantity: "1.00", createdAt: at, createdBy: id(8), eventCount: 1 }
const job: JobReservationsResponseDto = {
  jobId, status: "active", jobCardReference: activeJob.jobCardReference, version, hasApprovedRequirements: true,
  currentApprovedRevision: version, currentRequirementRevision: version, originalApprovedRevision: version, requirements: [commitment],
  reservations: { items: [reservation], page: 1, pageSize: 1, totalCount: 1 },
}
const scope: IssueContext = { job, balance: stock, requirement: commitment, reservations: new Map([[reservation.id, reservation]]) }
const nonJobLine = { ...newIssueLine(), material: { id: materialId, name: stock.name, code: stock.code, quantityPrecision: 2, unit },
  quantity: "1.20", purpose: "Workshop tooling" }
const stockOperator: SessionDto = {
  ...administrator, userId: id(8), roles: ["STAFF_VIEWER"],
  permissions: [p.stockIssuePost, p.stockReturnPost, p.stockBalanceRead, p.stockMovementsRead, p.materialsRead],
}
const viewer: SessionDto = { ...stockOperator, userId: id(9), permissions: [p.stockMovementsRead] }
const closer: SessionDto = { ...viewer, userId: id(10), permissions: [p.jobsRead, p.jobsClose] }
const source: StockMovementDto = {
  ...{ materialId, baseUnitId: unit.id, materialName: stock.name, materialCode: stock.code, unit: unit.symbol },
  id: movementId, postingId: id(11), lineNo: 1, kind: "issue", issueSource: "non_job", jobId: null, requirementId: null,
  quantityDelta: "-2.50", effectiveDate: date, recordedAt: at, physicalVersion: version,
  actor: { id: id(8), displayName: "Synthetic operator" }, supplierId: null, reference: null, reason: "Maintenance",
  openingLineId: null, openingBatchId: null,
}
const dispositions: IssueDispositionsDto = {
  issueMovementId: movementId, materialId, jobId: null, requirementId: null, baseUnitId: unit.id, unit,
  issuedQuantity: "2.50", effectiveReturnedQuantity: "0.50", effectivePostIssueWasteQuantity: "0", remainingDispositionCapacity: "2.00",
  dispositions: { page: 1, pageSize: 25, totalCount: 31, items: [{
    id: id(12), eventNo: 1, kind: "reusable_return", actor: source.actor, quantity: "0.50", reason: "Verified unused",
    effectiveDate: date, recordedAt: at, returnMovementId: id(13),
  }] },
}
const readiness: JobReadinessDto = {
  jobId, jobCardReference: activeJob.jobCardReference, status: "active", jobVersion: version, asOf: at,
  currentRequirementRevision: version, currentApprovedRevision: version, originalApprovedRevision: version,
  hasApprovedRequirements: true, materialObligationsActionable: true, currentAvailabilityDisclosed: false,
  reviewToken: "a".repeat(64), actorCanClose: true, canComplete: true, canCancel: false, completionBlocker: null,
  cancellationBlocker: "job.closureReconciliation", closure: null, postIssueWasteRecordingSupported: false, replacementApprovalSupported: false,
  requirements: [{
    material, requirementId, requirementVersion: version, approvedQuantity: "5.00", originalApprovedQuantity: "5.00", grossIssued: "5.00",
    reusableReturned: "0", effectiveNetIssued: "5.00", effectivePostIssueWaste: "0", nonWasteNetIssued: "5.00",
    outstandingReserved: "0", unallocatedDemand: "0", remainingIssueDemand: "0",
    coverage: "covered", fullyNetIssued: true, currentAvailable: null, currentlyCoverableShortage: null, stockVersion: null, stockPhysicalVersion: null,
  }],
}
const movementApi = "/api/v1/stock/movements"
const issueApi = "/api/v1/stock/issues/" + movementId + "/dispositions"
const completeApi = "/api/v1/jobs/" + jobId + "/complete"
const readinessApi = "/api/v1/jobs/" + jobId + "/readiness"

type Handler = (url: URL, request: RequestInit) => Response | Promise<Response> | undefined
function application(path: string, account: SessionDto, handler?: Handler) {
  const fetch = vi.fn(async (path: string, request: RequestInit) => {
    const url = new URL(path, window.location.origin)
    const response = handler?.(url, request)
    if (response) return response
    if (url.pathname === "/api/v1/auth/me") return Response.json(account)
    if (url.pathname === "/api/v1/auth/csrf") return Response.json({ requestToken: "synthetic-csrf" })
    if (url.pathname === movementApi + "/" + movementId) return Response.json(source)
    if (url.pathname === movementApi) return Response.json({ items: [source], page: 1, pageSize: 25, totalCount: 1 })
    if (url.pathname === issueApi) return Response.json(dispositions)
    if (url.pathname === readinessApi) return Response.json(readiness)
    throw new Error(`Unexpected request to ${url.pathname}`)
  })
  vi.stubGlobal("fetch", fetch)
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  const app = render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return { ...app, fetch, router, user: userEvent.setup() }
}

beforeEach(() => sessionStorage.clear())

it("keeps exact ordered mixed sources and versions while checking cumulative stock and reservation limits", () => {
  const allocated = { reservation: { id: reservation.id, page: 1, createdAt: at }, quantity: "0.30" }
  const reserved = { ...newIssueLine(activeJob), requirementId, quantity: "0.30", allocations: [allocated] }
  const values: IssueDraft = { reference: "", notes: "", lines: [
    reserved, { ...reserved, quantity: "0.70", allocations: [{ ...allocated, quantity: "0.70" }] },
    { ...reserved, kind: "unreservedJob", quantity: "1.20" },
    { ...nonJobLine, job: activeJob, requirementId, allocations: [allocated] },
  ] }
  const report = vi.fn()
  const plan = prepareIssue(values, [scope, scope, scope, { balance: stock, reservations: new Map() }], true, report)
  expect(report).not.toHaveBeenCalled()
  expect(plan?.body.lines).toEqual([
    { kind: "reserved", materialId, quantity: "0.30", expectedStockVersion: version, jobId, requirementId,
      expectedJobVersion: version, expectedApprovedRevision: version,
      allocations: [{ reservationId: reservation.id, expectedReservationVersion: version, quantity: "0.30" }] },
    { kind: "reserved", materialId, quantity: "0.70", expectedStockVersion: version, jobId, requirementId,
      expectedJobVersion: version, expectedApprovedRevision: version,
      allocations: [{ reservationId: reservation.id, expectedReservationVersion: version, quantity: "0.70" }] },
    { kind: "unreservedJob", materialId, quantity: "1.20", expectedStockVersion: version, jobId, requirementId,
      expectedJobVersion: version, expectedApprovedRevision: version },
    { kind: "unreservedNonJob", materialId, quantity: "1.20", expectedStockVersion: version, purpose: "Workshop tooling" },
  ])
  expect(Object.keys(plan!.body)).toEqual(["lines"])
  values.lines[1].allocations[0].quantity = "0.71"
  expect(prepareIssue(values, [scope, scope, scope, { balance: stock, reservations: new Map() }], true, report)).toBeUndefined()
  expect(report).toHaveBeenCalledWith("lines.1.allocations.0.quantity", expect.stringMatching(/Combined allocations/))
})

it("requires exact allocation sums, distinct reservations in one line, and actual job visibility", () => {
  const second = { ...reservation, id: id(16) }
  const line = { ...newIssueLine(activeJob), requirementId, quantity: "0.30", allocations: [
    { reservation: { id: reservation.id, page: 1, createdAt: at }, quantity: "0.10" },
    { reservation: { id: second.id, page: 1, createdAt: at }, quantity: "0.20" },
  ] }
  const contexts = [{ ...scope, reservations: new Map([[reservation.id, reservation], [second.id, second]]) }]
  const values = { reference: "ISS-25", notes: " ", lines: [line] }
  const issue = vi.fn()
  expect(prepareIssue(values, contexts, true, issue)?.body.lines[0].quantity).toBe("0.30")
  expect(prepareIssue(values, contexts, false, issue)).toBeUndefined()
  expect(issue).toHaveBeenCalledWith("lines.0.job", expect.stringMatching(/active job/))
  line.allocations[1].reservation.id = reservation.id
  expect(prepareIssue(values, contexts, true, issue)).toBeUndefined()
  expect(issue).toHaveBeenCalledWith("lines.0.allocations.1.reservation", "Use a reservation only once within a line.")
})

it("registers only the applicable authority for stock writes, dispositions and ordinary closure", () => {
  expect(safeDestination(issuePath, stockOperator)).toBe(issuePath)
  expect(safeDestination(returnSourcePath(movementId), stockOperator)).toBe(returnSourcePath(movementId))
  expect(safeDestination(jobIssuePath(jobId), stockOperator)).toBe("/app")
  expect(safeDestination(dispositionsPath(movementId), viewer)).toBe(dispositionsPath(movementId))
  expect(safeDestination(returnSourcePath(movementId), viewer)).toBe("/app")
  expect(safeDestination(jobClosurePath(jobId, "complete"), closer)).toBe(jobClosurePath(jobId, "complete"))
  expect(safeDestination(jobClosurePath(jobId, "cancel"), closer)).toBe(jobClosurePath(jobId, "cancel"))
  expect(safeDestination(dispositionsPath(movementId), closer)).toBe("/app")
})

it("pages disposition history for an authorized reader without loading broader context or offering a write", async () => {
  const { user, fetch } = application(dispositionsPath(movementId), viewer, (url) => {
    if (url.pathname === issueApi && url.searchParams.get("page") === "2") {
      return Response.json({ ...dispositions, dispositions: { ...dispositions.dispositions, page: 2, items: [] } })
    }
  })
  expect(await screen.findByText("Remaining return capacity")).toBeVisible()
  expect(screen.getByText("2.00 m")).toBeVisible()
  expect(screen.getByRole("link", { name: "Reusable return 1" })).toHaveAttribute("href", `/app/inventory/movements/${id(13)}`)
  expect(screen.queryByRole("link", { name: "Record reusable return" })).toBeNull()
  await user.click(screen.getByRole("button", { name: "Next page" }))
  expect(await screen.findByText("Page 2 of 2")).toBeVisible()
  const paths = fetch.mock.calls.map(([path]) => new URL(path, window.location.origin))
  expect(paths.filter((url) => url.pathname === issueApi).map((url) => [...url.searchParams.keys()]))
    .toEqual([["page", "pageSize"], ["page", "pageSize"]])
  expect(paths.some((url) => /\/stock\/balances|\/materials|\/jobs/.test(url.pathname))).toBe(false)
})

it("keeps a redacted reserved issue unavailable and makes no disposition or job read", async () => {
  const { fetch } = application(returnSourcePath(movementId), stockOperator, (url) => {
    if (url.pathname === movementApi + "/" + movementId) return Response.json({ ...source, issueSource: "reserved", jobId: null })
  })
  expect(await screen.findByText("This original issue is unavailable to your account.")).toBeVisible()
  expect(screen.queryByText("Approved non-job purpose")).toBeNull()
  expect(fetch.mock.calls.some(([path]) => /\/dispositions|\/jobs/.test(path))).toBe(false)
})

it("blocks repeated returns beyond exact source capacity and refers an ineligible source without replacing it", async () => {
  const { user, fetch } = application(returnSourcePath(movementId), stockOperator, (url, request) => {
    if (url.pathname === "/api/v1/stock/returns" && request.method === "POST") return problem(409, "stock.returnSourceIneligible")
  })
  const first = await screen.findByRole("region", { name: "Return line 1" })
  await user.type(await within(first).findByRole("textbox", { name: "Return quantity (m)" }), "1.01")
  await user.type(within(first).getByRole("textbox", { name: "Return reason" }), "Verified condition")
  await user.click(screen.getByRole("button", { name: "Add return line" }))
  const second = screen.getByRole("region", { name: "Return line 2" })
  await user.click(within(second).getByRole("button", { name: "Original issue" }))
  const picker = await screen.findByRole("dialog", { name: "Choose original issue" })
  expect(within(picker).queryByRole("button", { name: "Filter by job" })).toBeNull()
  await user.click(await within(picker).findByRole("button", { name: "Select issue" }))
  const amount = await within(second).findByRole("textbox", { name: "Return quantity (m)" })
  await user.type(amount, "1.00")
  await user.type(within(second).getByRole("textbox", { name: "Return reason" }), "Verified reusable length")
  await user.click(screen.getByRole("checkbox", { name: /physically verified/ }))
  await user.click(screen.getByRole("button", { name: "Review return" }))
  expect(await screen.findByText("Combined return quantities exceed the remaining capacity of this issue.")).toBeVisible()
  await waitFor(() => expect(amount).toHaveFocus())
  expect(fetch.mock.calls.some(([, request]) => request.method === "POST")).toBe(false)
  await user.clear(amount)
  await user.type(amount, "0.99")
  await user.click(screen.getByRole("button", { name: "Review return" }))
  await user.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "Post return" }))
  expect(await screen.findByText(/Refer the original issue to the Factory Manager/)).toBeVisible()
  expect(amount).toHaveValue("0.99")
  expect(fetch.mock.calls.some(([path]) => path.includes("jobId=") || path.includes("supplierId=") || path.includes("search="))).toBe(false)
})

it("uses job-only closure authority, requires all attestations and keeps the reasons on a stale review", async () => {
  const writes: RequestInit[] = []
  const fresh = { ...readiness, jobVersion: nextVersion, reviewToken: "b".repeat(64) }
  const { user, fetch } = application(jobClosurePath(jobId, "complete"), closer, (url, request) => {
    if (url.pathname === readinessApi && writes.length) return Response.json(fresh)
    if (url.pathname === completeApi && request.method === "POST") {
      writes.push(request)
      return problem(409, "job.staleClosureReview")
    }
  })
  await user.type(await screen.findByRole("textbox", { name: "Completion reason" }), "Handover recorded")
  const install = screen.getByRole("checkbox", { name: "Installation is complete" })
  expect(install).not.toBeChecked()
  await user.click(screen.getByRole("button", { name: "Review completion" }))
  expect(install).toHaveFocus()
  expect(writes).toHaveLength(0)
  await user.click(install)
  await user.click(screen.getByRole("checkbox", { name: "Customer handover took place" }))
  await user.click(screen.getByRole("checkbox", { name: /Material issues and reusable returns/ }))
  await user.type(screen.getByRole("textbox", { name: "Supervisor confirmation" }), "Confirmed by authorized synthetic supervisor")
  await user.click(screen.getByRole("button", { name: "Review completion" }))
  const dialog = await screen.findByRole("alertdialog")
  expect(within(dialog).queryByText(readiness.reviewToken!)).toBeNull()
  await user.click(within(dialog).getByRole("button", { name: "Complete job" }))
  expect(await screen.findByText(/Job quantities changed during review/)).toBeVisible()
  expect(screen.getByRole("textbox", { name: "Completion reason" })).toHaveValue("Handover recorded")
  expect(screen.getByRole("textbox", { name: "Supervisor confirmation" })).toHaveValue("Confirmed by authorized synthetic supervisor")
  expect(writes).toHaveLength(1)
  await waitFor(() => expect(screen.getByRole("button", { name: "Review completion" })).toBeEnabled())
  await user.click(screen.getByRole("button", { name: "Review completion" }))
  await user.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "Complete job" }))
  await waitFor(() => expect(writes).toHaveLength(2))
  expect(JSON.parse(String(writes[0].body))).toMatchObject({ expectedJobVersion: version, reviewToken: readiness.reviewToken,
    installationConfirmed: true, customerHandoverConfirmed: true, materialReconciliationConfirmed: true })
  expect(JSON.parse(String(writes[1].body))).toMatchObject({ expectedJobVersion: nextVersion, reviewToken: fresh.reviewToken })
  expect(JSON.parse(String(writes[1].body))).not.toHaveProperty("externalHandoverReference")
  expect(new Headers(writes[0].headers).get("Idempotency-Key")).not.toBe(new Headers(writes[1].headers).get("Idempotency-Key"))
  expect(fetch.mock.calls.some(([path]) => /\/stock\/|\/materials/.test(path))).toBe(false)
})

it("clears an in-progress return form when posting authority is revoked", async () => {
  let revoked = false
  const { user, fetch } = application(returnSourcePath(movementId), stockOperator, (url, request) => {
    if (url.pathname === "/api/v1/auth/me" && revoked) {
      return Response.json({ ...stockOperator, permissions: stockOperator.permissions.filter((grant) => grant !== p.stockReturnPost) })
    }
    if (url.pathname === "/api/v1/stock/returns" && request.method === "POST") {
      revoked = true
      return problem(403, "auth.forbidden")
    }
  })
  await user.type(await screen.findByRole("textbox", { name: "Return quantity (m)" }), "1.00")
  await user.type(screen.getByRole("textbox", { name: "Return reason" }), "Synthetic evidence for the authorized operator")
  await user.click(screen.getByRole("checkbox", { name: /physically verified/ }))
  await user.click(screen.getByRole("button", { name: "Review return" }))
  await user.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: "Post return" }))
  expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
  expect(screen.queryByDisplayValue("Synthetic evidence for the authorized operator")).toBeNull()
  expect(screen.queryByRole("button", { name: "Review return" })).toBeNull()
  expect(fetch.mock.calls.filter(([, request]) => request.method === "POST")).toHaveLength(1)
})

it("preserves original-actor status-only closure recovery and refreshes readiness without inventing a committed snapshot", async () => {
  const key = id(19)
  sessionStorage.setItem(`ims-pending-business-operation:${closer.userId}`, JSON.stringify({ id: key, userId: closer.userId, action: "CompleteJob" }))
  const other = application(dispositionsPath(movementId), viewer)
  await screen.findByRole("heading", { name: "Disposition history" })
  expect(screen.queryByText("Outcome unknown")).toBeNull()
  other.unmount()
  other.router.dispose()
  const { user, fetch, router } = application(jobClosurePath(jobId, "complete"), closer, (url) => {
    if (url.pathname === "/api/v1/operations/" + key) return Response.json({
      operationId: key, operation: "CompleteJob", committedAt: at, status: "committed", resultReferences: [{ type: "job", id: jobId }],
    })
  })
  await screen.findByRole("heading", { name: "Current readiness" })
  const originalReads = fetch.mock.calls.filter(([path]) => path === readinessApi).length
  expect(screen.queryByText(key, { exact: true })).toBeNull()
  await user.click(await screen.findByRole("button", { name: "Copy operation reference" }))
  expect(await navigator.clipboard.readText()).toBe(key)
  await user.click(await screen.findByRole("button", { name: "Check operation status" }))
  expect(await screen.findByRole("link", { name: "View current record" })).toHaveAttribute("href", jobPath(jobId))
  expect(screen.queryByRole("heading", { name: "Original closure evidence" })).toBeNull()
  expect(fetch.mock.calls.some(([, request]) => !!request.method)).toBe(false)
  await waitFor(() => expect(fetch.mock.calls.filter(([path]) => path === readinessApi)).toHaveLength(originalReads + 1))
  await act(() => { router.dispose() })
})

it("uses readable movement labels while preserving the original issue link", async () => {
  application(`/app/inventory/movements/${movementId}`, viewer)
  expect(await screen.findByText("Recorded unit")).toBeVisible()
  expect(screen.getByText(source.actor.displayName)).toBeVisible()
  expect(screen.queryByText(source.baseUnitId, { exact: true })).toBeNull()
  expect(screen.queryByText(source.id, { exact: true })).toBeNull()
  expect(screen.queryByText(source.physicalVersion, { exact: true })).toBeNull()
  expect(screen.getByRole("link", { name: "View issue dispositions" })).toHaveAttribute("href", dispositionsPath(movementId))
})
