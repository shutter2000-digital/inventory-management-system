import { queryOptions } from "@tanstack/react-query"
import type { z } from "zod"
import type { BusinessCommand } from "@/lib/api/business-operations"
import { apiRequest, pathSegment, type ApiPath } from "@/lib/api/client"
import type { GetJobReservationsData, ListJobReservationEventsData, ListJobsData } from "@/lib/api/generated/types.gen"
import {
  zActivateJobBody, zActivateJobResponse, zCancelJobBody, zCancelJobResponse, zCompleteJobBody, zCompleteJobResponse,
  zCreateJobDraftBody, zCreateJobDraftResponse, zGetJobReadinessResponse,
  zGetJobRequirementRevisionResponse, zGetJobReservationsResponse, zGetJobResponse, zListJobReservationEventsResponse,
  zListJobsResponse, zPreviewJobAllocationPlanResponse, zReallocateJobStockBody, zReallocateJobStockResponse,
  zReleaseJobReservationBody, zReleaseJobReservationResponse, zReserveJobStockBody, zReserveJobStockResponse,
  zSetDraftJobRequirementBody, zSetDraftJobRequirementResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

const jobs = "/api/v1/jobs"
const job = (id: string) => `${jobs}/${pathSegment(id)}` as const
const reservations = (id: string) => `${job(id)}/reservations` as const
const allocation = (id: string) => `${job(id)}/allocation-plan` as const
type ListParameters = Record<string, string | number | undefined>

function jobQuery<T>(scope: IdentityScope, path: ApiPath, schema: z.ZodType<T>, parameters?: ListParameters) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "jobs", path, parameters),
    queryFn: ({ signal }) => apiRequest(path, schema, {
      query: parameters, signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function jobsList(scope: IdentityScope, parameters: NonNullable<ListJobsData["query"]>) {
  return jobQuery(scope, jobs, zListJobsResponse, parameters)
}

export function jobDetail(scope: IdentityScope, id: string) {
  return jobQuery(scope, job(id), zGetJobResponse)
}

export function jobRevision(scope: IdentityScope, id: string, revision: string) {
  return {
    ...jobQuery(scope, `${job(id)}/requirement-revisions/${pathSegment(revision)}`, zGetJobRequirementRevisionResponse),
    staleTime: "static" as const,
  }
}

export function jobReadiness(scope: IdentityScope, id: string) {
  return jobQuery(scope, `${job(id)}/readiness`, zGetJobReadinessResponse)
}

export function jobAllocation(scope: IdentityScope, id: string) {
  return jobQuery(scope, allocation(id), zPreviewJobAllocationPlanResponse)
}

export function jobReservations(scope: IdentityScope, id: string, parameters: NonNullable<GetJobReservationsData["query"]>) {
  return jobQuery(scope, reservations(id), zGetJobReservationsResponse, parameters)
}

export function reservationEvents(
  scope: IdentityScope, id: string, reservationId: string, parameters: NonNullable<ListJobReservationEventsData["query"]>,
) {
  return jobQuery(scope, `${reservations(id)}/${pathSegment(reservationId)}/events`, zListJobReservationEventsResponse, parameters)
}

function command<T>(
  action: string, path: ApiPath, body: unknown, response: z.ZodType<T>, status: 200 | 201 = 200, method: "POST" | "PUT" = "POST",
): BusinessCommand<T> {
  return { action, path, body, response, method, status, referenceType: "job", retainResult: true }
}

export const jobActions = {
  create: "CreateJobDraft", update: "SetDraftJobRequirement", activate: "ActivateJob",
  reserve: "ReserveJobStock", release: "ReleaseJobReservation", reallocate: "ReallocateJobStock",
  complete: "CompleteJob", cancel: "CancelJob",
} as const

export function createJob(body: z.input<typeof zCreateJobDraftBody>) {
  return command(jobActions.create, jobs, zCreateJobDraftBody.parse(body), zCreateJobDraftResponse, 201)
}

export function updateRequirement(id: string, materialId: string, body: z.input<typeof zSetDraftJobRequirementBody>) {
  return command(jobActions.update, `${job(id)}/requirements/${pathSegment(materialId)}`,
    zSetDraftJobRequirementBody.parse(body), zSetDraftJobRequirementResponse, 200, "PUT")
}

export function activateJob(id: string, body: z.input<typeof zActivateJobBody>) {
  return command(jobActions.activate, `${job(id)}/activate`, zActivateJobBody.parse(body), zActivateJobResponse)
}

export function reserveStock(id: string, body: z.input<typeof zReserveJobStockBody>) {
  return command(jobActions.reserve, reservations(id), zReserveJobStockBody.parse(body), zReserveJobStockResponse, 201)
}

export function releaseReservation(id: string, body: z.input<typeof zReleaseJobReservationBody>) {
  return command(jobActions.release, `${reservations(id)}/release`, zReleaseJobReservationBody.parse(body), zReleaseJobReservationResponse)
}

export function reallocateStock(body: z.input<typeof zReallocateJobStockBody>) {
  return command(jobActions.reallocate, `${jobs}/reservations/reallocate`, zReallocateJobStockBody.parse(body), zReallocateJobStockResponse)
}

export function completeJob(id: string, body: z.input<typeof zCompleteJobBody>) {
  return command(jobActions.complete, `${job(id)}/complete`, zCompleteJobBody.parse(body), zCompleteJobResponse)
}

export function cancelJob(id: string, body: z.input<typeof zCancelJobBody>) {
  return command(jobActions.cancel, `${job(id)}/cancel`, zCancelJobBody.parse(body), zCancelJobResponse)
}
