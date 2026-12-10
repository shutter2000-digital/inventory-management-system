import type { QueryClient } from "@tanstack/react-query"
import type { Path } from "react-hook-form"
import { supportedPayload } from "@/components/inventory/stock-form-validation"
import { jobReservations } from "@/features/jobs/api"
import { singleLine } from "@/features/jobs/job-forms"
import { quantityMillionths, requiredQuantity } from "@/features/materials/quantity"
import type {
  JobRequirementCommitmentDto, JobReservationDto, JobReservationsResponseDto, JobSummaryDto, MaterialDto,
  StockBalanceDto, StockIssueLineRequest, StockIssueRequest,
} from "@/lib/api/generated/types.gen"
import { zPostStockIssueBody } from "@/lib/api/generated/zod.gen"
import type { IdentityScope } from "@/lib/auth/session"
import { balanceQuery } from "./api"
import { addWithinLimit, hasMeaningfulText } from "./posting-validation"

export type ReservationChoice = { id: string; page: number; createdAt: string }
export type IssueLine = {
  kind: StockIssueLineRequest["kind"]; job: Pick<JobSummaryDto, "id" | "jobCardReference" | "title"> | null
  requirementId: string; material: Pick<MaterialDto, "id" | "name" | "code" | "quantityPrecision" | "unit"> | null
  quantity: string; purpose: string; allocations: { reservation: ReservationChoice | null; quantity: string }[]
}
export type IssueDraft = { reference: string; notes: string; lines: IssueLine[] }
export type IssueContext = {
  job?: JobReservationsResponseDto; requirement?: JobRequirementCommitmentDto
  balance?: StockBalanceDto; reservations: Map<string, JobReservationDto>
}
export type IssueReview = {
  body: StockIssueRequest
  lines: { context: IssueContext; line: StockIssueLineRequest }[]
}

export function newIssueLine(job: IssueLine["job"] = null): IssueLine {
  return { kind: job ? "reserved" : "unreservedNonJob", job, requirementId: "", material: null, quantity: "", purpose: "", allocations: [] }
}

export function issueJobQuery(scope: IdentityScope, jobId: string) {
  return jobReservations(scope, jobId, { page: 1, pageSize: 1 })
}

export const issueReservationsPageSize = 20
export function issueReservationsQuery(scope: IdentityScope, jobId: string, requirementId: string, page: number) {
  return jobReservations(scope, jobId, { requirementId, page, pageSize: issueReservationsPageSize, sort: "createdAt", direction: "asc" })
}

export async function readIssueContext(queries: QueryClient, scope: IdentityScope, lines: IssueLine[], canReadJobs: boolean) {
  const jobs = new Map<string, Promise<JobReservationsResponseDto>>()
  const balances = new Map<string, Promise<StockBalanceDto>>()
  const reservationPages = new Map<string, Promise<JobReservationsResponseDto>>()
  return Promise.all(lines.map(async (line): Promise<IssueContext> => {
    const context: IssueContext = { reservations: new Map() }
    if (canReadJobs && line.kind !== "unreservedNonJob" && line.job) {
      const id = line.job.id
      if (!jobs.has(id)) jobs.set(id, queries.fetchQuery(issueJobQuery(scope, id)))
      context.job = await jobs.get(id)
      context.requirement = context.job?.requirements.find((entry) => entry.requirementId === line.requirementId)
    }
    const materialId = line.kind === "unreservedNonJob" ? line.material?.id : context.requirement?.material.materialId
    if (materialId) {
      if (!balances.has(materialId)) balances.set(materialId, queries.fetchQuery(balanceQuery(scope, materialId)))
      context.balance = await balances.get(materialId)
    }
    if (line.kind === "reserved" && context.job?.status === "active" && context.requirement) {
      const jobId = context.job.jobId
      const requirementId = context.requirement.requirementId
      await Promise.all(line.allocations.map(async ({ reservation }) => {
        if (!reservation) return
        const key = `${jobId}/${requirementId}/${reservation.page}`
        if (!reservationPages.has(key)) {
          reservationPages.set(key, queries.fetchQuery(issueReservationsQuery(scope, jobId, requirementId, reservation.page)))
        }
        const result = await reservationPages.get(key)
        const selected = result?.reservations.items.find((entry) => entry.id === reservation.id)
        if (selected) context.reservations.set(selected.id, selected)
      }))
    }
    return context
  }))
}

export function prepareIssue(values: IssueDraft, contexts: IssueContext[], canReadJobs: boolean,
  error: (field: Path<IssueDraft> | "root.plan", message: string) => void): IssueReview | undefined {
  const reference = values.reference.trim().normalize("NFC")
  const notes = values.notes.trim()
  if (reference && !singleLine(reference, 128)) { error("reference", "Enter a single-line reference of up to 128 characters."); return }
  if (notes.length > 1000) { error("notes", "Use up to 1,000 characters."); return }
  const reservedTotals = new Map<string, bigint>()
  const materialTotals = new Map<string, bigint>()
  const demandTotals = new Map<string, bigint>()
  const lines = values.lines.map((input, index) => {
    const context = contexts[index]
    const { balance, requirement, job } = context
    const nonJob = input.kind === "unreservedNonJob"
    if (!nonJob && (!canReadJobs || job?.status !== "active" || !job.currentApprovedRevision)) {
      error(`lines.${index}.job`, "Choose an active job with approved material requirements.")
      return
    }
    if (!nonJob && !requirement) { error(`lines.${index}.requirementId`, "Choose an approved requirement."); return }
    if (!balance || !balance.active || !balance.openingEstablished) {
      error(nonJob ? `lines.${index}.material` : `lines.${index}.requirementId`, "Choose an active material with approved opening.")
      return
    }
    const precision = requirement?.material.quantityPrecision ?? input.material?.quantityPrecision ?? balance.unit.precision
    const quantity = requiredQuantity(input.quantity, precision, false)
    if (!quantity.value) { error(`lines.${index}.quantity`, quantity.error ?? "Enter a quantity."); return }
    const common = { materialId: balance.materialId, quantity: quantity.value, expectedStockVersion: balance.version }
    if (input.kind !== "reserved" && !addWithinLimit(materialTotals, balance.materialId, quantity.value, balance.available)) {
      error(`lines.${index}.quantity`, "Combined unreserved quantities exceed current free stock for this material.")
      return
    }
    let line: StockIssueLineRequest
    if (nonJob) {
      const purpose = input.purpose.trim()
      if (!hasMeaningfulText(purpose)) { error(`lines.${index}.purpose`, "Enter a meaningful internal purpose of up to 1,000 characters."); return }
      line = { ...common, kind: "unreservedNonJob", purpose }
    } else if (job?.currentApprovedRevision && requirement) {
      const jobLine = { ...common, kind: input.kind, jobId: job.jobId, requirementId: requirement.requirementId,
        expectedJobVersion: job.version, expectedApprovedRevision: job.currentApprovedRevision }
      if (input.kind === "reserved") {
        const allocations = reservedAllocations(input, context, index, precision, quantity.value, reservedTotals, error)
        if (!allocations) return
        line = { ...jobLine, allocations }
      } else {
        if (!addWithinLimit(demandTotals, requirement.requirementId, quantity.value, requirement.unallocatedDemand)) {
          error(`lines.${index}.quantity`, "Combined issues exceed this requirement’s unallocated demand.")
          return
        }
        line = jobLine
      }
    } else return
    return { line, context }
  })
  if (lines.some((line) => !line)) return
  const valid = lines.filter((line) => line !== undefined)
  const body = zPostStockIssueBody.safeParse({
    lines: valid.map(({ line }) => line), ...(reference ? { reference } : {}), ...(notes ? { notes } : {}),
  })
  if (!body.success || !supportedPayload(body.data)) { error("root.plan", "Use 1 to 100 valid issue lines and keep the request under 128 KiB."); return }
  return { body: body.data, lines: valid }
}

function reservedAllocations(input: IssueLine, context: IssueContext, index: number, precision: number, quantity: string,
  totals: Map<string, bigint>, error: (field: Path<IssueDraft>, message: string) => void) {
  if (input.allocations.length < 1 || input.allocations.length > 100) {
    error(`lines.${index}.allocations`, "Choose 1 to 100 reservations for this line.")
    return
  }
  const seen = new Set<string>()
  let sum = 0n
  const selected = input.allocations.map((allocation, item) => {
    const reservation = allocation.reservation && context.reservations.get(allocation.reservation.id)
    const field = `lines.${index}.allocations.${item}` as const
    if (!reservation || reservation.requirementId !== input.requirementId || reservation.material.materialId !== context.balance?.materialId) {
      error(`${field}.reservation`, "Select a current reservation for this job and material.")
      return
    }
    if (seen.has(reservation.id)) { error(`${field}.reservation`, "Use a reservation only once within a line."); return }
    seen.add(reservation.id)
    const parsed = requiredQuantity(allocation.quantity, precision, false)
    if (!parsed.value) { error(`${field}.quantity`, parsed.error ?? "Enter a quantity."); return }
    if (!addWithinLimit(totals, reservation.id, parsed.value, reservation.remainingQuantity)) {
      error(`${field}.quantity`, "Combined allocations exceed this reservation’s remaining quantity.")
      return
    }
    sum += quantityMillionths(parsed.value)
    return { reservationId: reservation.id, expectedReservationVersion: reservation.version, quantity: parsed.value }
  })
  if (selected.some((allocation) => !allocation)) return
  if (sum !== quantityMillionths(quantity)) {
    error(`lines.${index}.quantity`, "Reservation quantities must add up exactly to the issue quantity.")
    return
  }
  return selected.filter((allocation) => allocation !== undefined)
}
