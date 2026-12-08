import { pathSegment } from "@/lib/api/client"
import { zRevisionString } from "@/lib/api/generated/zod.gen"

export const jobsPath = "/app/jobs"
export const newJobPath = `${jobsPath}/new`
export const jobPath = (jobId: string) => `${jobsPath}/${pathSegment(jobId)}`
export const jobRevisionPath = (jobId: string, revision: string) =>
  `${jobPath(jobId)}/revisions/${pathSegment(revision)}`
export const jobRequirementPath = (jobId: string, materialId?: string) =>
  `${jobPath(jobId)}/requirements/${materialId ? pathSegment(materialId) : "new"}`
export const jobAllocationPath = (jobId: string) => `${jobPath(jobId)}/allocation`
export const jobReservationsPath = (jobId: string) => `${jobPath(jobId)}/reservations`
export const jobIssuePath = (jobId: string) => `${jobPath(jobId)}/issue`
export const jobClosurePath = (jobId: string, action: "complete" | "cancel") => `${jobPath(jobId)}/${action}`

export const newJobReductionPath = (jobId: string, requirementId: string) =>
  `${jobPath(jobId)}/reductions/new/${pathSegment(requirementId)}`
export const jobReductionPath = (jobId: string, requestId: string) =>
  `${jobPath(jobId)}/reductions/${pathSegment(requestId)}`

export const newWasteReplacementPath = (jobId: string, wasteId: string) =>
  `${jobPath(jobId)}/waste-replacements/new/${pathSegment(wasteId)}`
export const wasteReplacementPath = (jobId: string, requestId: string) =>
  `${jobPath(jobId)}/waste-replacements/${pathSegment(requestId)}`

export const newJobOverrunPath = (jobId: string, requirementId: string) =>
  `${jobPath(jobId)}/overruns/new/${pathSegment(requirementId)}`
export const jobOverrunPath = (jobId: string, requestId: string) =>
  `${jobPath(jobId)}/overruns/${pathSegment(requestId)}`
export const newExceptionalClosurePath = (jobId: string) => `${jobPath(jobId)}/exceptional-closures/new`
export const exceptionalClosurePath = (jobId: string, requestId: string) =>
  `${jobPath(jobId)}/exceptional-closures/${pathSegment(requestId)}`

export const jobExceptionRequestTypes = [
  "job_requirement_reduction", "job_waste_replacement", "job_overrun", "job_exceptional_closure",
]

export function isJobRevision(value: string) {
  return zRevisionString.safeParse(value).success && value !== "0"
    && (value.length < 19 || value <= "9223372036854775807")
}
