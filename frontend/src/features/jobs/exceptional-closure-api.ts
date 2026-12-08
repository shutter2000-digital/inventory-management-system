import { queryOptions } from "@tanstack/react-query"
import type { BusinessCommand } from "@/lib/api/business-operations"
import { ApiError, apiRequest, pathSegment } from "@/lib/api/client"
import type { CreateExceptionalClosureRequest, ExceptionalClosureRequestDto, JobClosureResultDto } from "@/lib/api/generated/types.gen"
import {
  zApproveExceptionalJobClosureResponse, zCreateExceptionalJobClosureResponse, zGetExceptionalJobClosureBasisResponse,
  zGetExceptionalJobClosureResponse, zRejectExceptionalJobClosureResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"
import type { JobDecisionChoice } from "./job-exception-review"

const collection = (job: string) => `/api/v1/jobs/${pathSegment(job)}/exceptional-closure-requests` as const
const detail = (job: string, id: string) => `${collection(job)}/${pathSegment(id)}` as const
const referenceType = "job_exceptional_closure"

export function exceptionalClosureBasis(scope: IdentityScope, job: string) {
  const path = `${collection(job)}/basis` as const
  return queryOptions({
    queryKey: protectedQueryKey(scope, "jobs", path),
    queryFn: ({ signal }) => apiRequest(path, zGetExceptionalJobClosureBasisResponse,
      { cache: "no-store", signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function exceptionalClosure(scope: IdentityScope, job: string, request: string) {
  const path = detail(job, request)
  return queryOptions({
    queryKey: protectedQueryKey(scope, "jobs", path),
    queryFn: ({ signal }) => apiRequest(path, zGetExceptionalJobClosureResponse,
      { cache: "no-store", signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function requestExceptionalClosure(job: string, body: CreateExceptionalClosureRequest): BusinessCommand<ExceptionalClosureRequestDto> {
  return { path: collection(job), method: "POST", action: "CreateExceptionalJobClosure", referenceType, body,
    response: zCreateExceptionalJobClosureResponse, status: 201, retainResult: false }
}

export function decideExceptionalClosure(job: string, id: string,
  choice: JobDecisionChoice): BusinessCommand<ExceptionalClosureRequestDto | JobClosureResultDto> {
  const { action, ...body } = choice
  return {
    path: `${detail(job, id)}/${action}`, method: "POST", body, referenceType,
    action: action === "approve" ? "ApproveExceptionalJobClosure" : "RejectExceptionalJobClosure",
    response: action === "approve" ? zApproveExceptionalJobClosureResponse : zRejectExceptionalJobClosureResponse,
    status: 200, retainResult: false,
  }
}

export function exceptionalClosureError(error: unknown) {
  if (!(error instanceof ApiError)) return "The operation could not be recorded."
  if (error.code === "control.staleReview" || error.code === "job.staleClosureReview")
    return "The reviewed job, reservations or dispositions changed. Review current evidence before submitting again."
  return error.problem?.title ?? "The operation could not be recorded."
}

export const closureVariants = {
  completeWithSettlement: "Complete with material settlement",
  completeUnderConsumption: "Complete with justified under-consumption",
  cancelWithIssuedMaterial: "Cancel with issued material",
} as const

export type ClosureVariant = keyof typeof closureVariants

export function closureVariantLabel(value: string) {
  return Object.hasOwn(closureVariants, value) ? closureVariants[value as ClosureVariant] : "Exceptional closure"
}