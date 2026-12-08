import { queryOptions } from "@tanstack/react-query"
import type { BusinessCommand } from "@/lib/api/business-operations"
import { apiRequest, ApiError, pathSegment } from "@/lib/api/client"
import type { CreateWasteReplacementDto, WasteReplacementDto } from "@/lib/api/generated/types.gen"
import {
  zApproveJobWasteReplacementResponse, zCreateJobWasteReplacementResponse, zGetJobWasteReplacementResponse,
  zGetJobWasteReplacementSourceResponse, zRejectJobWasteReplacementResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"
import type { JobDecisionChoice } from "./job-exception-review"

const collection = (job: string) => `/api/v1/jobs/${pathSegment(job)}/waste-replacement-requests` as const
const requestPath = (job: string, request: string) => `${collection(job)}/${pathSegment(request)}` as const
const referenceType = "job_waste_replacement"

export function wasteReplacementSource(scope: IdentityScope, job: string, waste: string) {
  const path = `${collection(job)}/sources/${pathSegment(waste)}` as const
  return queryOptions({
    queryKey: protectedQueryKey(scope, "jobs", path),
    queryFn: ({ signal }) => apiRequest(path, zGetJobWasteReplacementSourceResponse,
      { cache: "no-store", signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function wasteReplacement(scope: IdentityScope, job: string, request: string) {
  const path = requestPath(job, request)
  return queryOptions({
    queryKey: protectedQueryKey(scope, "jobs", path),
    queryFn: ({ signal }) => apiRequest(path, zGetJobWasteReplacementResponse,
      { cache: "no-store", signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function requestReplacement(job: string, body: CreateWasteReplacementDto): BusinessCommand<WasteReplacementDto> {
  return { path: collection(job), method: "POST", action: "CreateJobWasteReplacement",
    referenceType, body, response: zCreateJobWasteReplacementResponse, status: 201, retainResult: false }
}

export function decideReplacement(job: string, id: string, choice: JobDecisionChoice): BusinessCommand<WasteReplacementDto> {
  const { action, ...body } = choice
  return {
    path: `${requestPath(job, id)}/${action}`, method: "POST", body, referenceType,
    action: action === "approve" ? "ApproveJobWasteReplacement" : "RejectJobWasteReplacement",
    response: action === "approve" ? zApproveJobWasteReplacementResponse : zRejectJobWasteReplacementResponse,
    status: 200, retainResult: false,
  }
}

export function replacementProblem(code: string) {
  switch (code) {
    case "control.staleReview": return "The job, stock or reviewed waste changed. Check the current evidence."
    case "job.replacementCapacity": return "The replacement exceeds unused waste capacity or remaining usable demand."
    case "stock.insufficientAvailable": return "The replacement exceeds available stock."
    case "job.replacementUnavailable": return "Replacement requires an active job whose ordinary demand has been issued and whose requirement has no outstanding reservation."
    default: return "The reviewed basis is unavailable."
  }
}

export function replacementError(error: unknown) {
  if (!(error instanceof ApiError)) return "The operation could not be recorded."
  if (["control.staleReview", "job.replacementCapacity", "stock.insufficientAvailable", "job.replacementUnavailable"].includes(error.code))
    return replacementProblem(error.code)
  return error.problem?.title ?? "The operation could not be recorded."
}