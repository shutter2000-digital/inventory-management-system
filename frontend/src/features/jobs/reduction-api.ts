import { queryOptions } from "@tanstack/react-query"
import { apiRequest, ApiError, pathSegment } from "@/lib/api/client"
import type { BusinessCommand } from "@/lib/api/business-operations"
import type { CreateJobReductionRequest, JobReductionRequestDto } from "@/lib/api/generated/types.gen"
import {
  zApproveJobRequirementReductionResponse, zCreateJobRequirementReductionResponse,
  zGetJobRequirementReductionResponse, zRejectJobRequirementReductionResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

const reductionPath = (id: string) => `/api/v1/jobs/${pathSegment(id)}/requirement-reduction-requests` as const
const requestPath = (jobId: string, requestId: string) => `${reductionPath(jobId)}/${pathSegment(requestId)}` as const
const referenceType = "job_requirement_reduction"

export function jobReduction(scope: IdentityScope, jobId: string, requestId: string) {
  const path = requestPath(jobId, requestId)
  return queryOptions({
    queryKey: protectedQueryKey(scope, "jobs", path),
    queryFn: ({ signal }) => apiRequest(path, zGetJobRequirementReductionResponse,
      { cache: "no-store", signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function requestReduction(jobId: string, body: CreateJobReductionRequest): BusinessCommand<JobReductionRequestDto> {
  return { path: reductionPath(jobId), method: "POST", action: "CreateJobRequirementReduction",
    referenceType, body, response: zCreateJobRequirementReductionResponse, status: 201, retainResult: false }
}

export type ReductionChoice =
  | { action: "approve"; reason: string; reviewToken: string }
  | { action: "reject"; reason: string }

export function decideReduction(jobId: string, id: string, choice: ReductionChoice): BusinessCommand<JobReductionRequestDto> {
  const { action, ...body } = choice
  return {
    path: `${requestPath(jobId, id)}/${action}`, method: "POST", body, referenceType,
    action: action === "approve" ? "ApproveJobRequirementReduction" : "RejectJobRequirementReduction",
    response: action === "approve" ? zApproveJobRequirementReductionResponse : zRejectJobRequirementReductionResponse,
    status: 200, retainResult: false,
  }
}

export function reductionError(error: unknown) {
  if (!(error instanceof ApiError)) return "The operation could not be recorded."
  switch (error.code) {
    case "control.staleReview": return "The job or reviewed commitments changed. Review the latest evidence."
    case "job.reductionBelowCommitments": return "The new quantity must cover net issues and outstanding reservations."
    case "job.wasteSettlementRequired": return "Recorded waste requires settlement before this requirement can be reduced."
    default: return error.problem?.title ?? "The operation could not be recorded."
  }
}