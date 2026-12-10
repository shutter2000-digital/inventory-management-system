import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useParams } from "react-router"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Badge } from "@/components/ui/badge"
import { EvidenceItem } from "@/features/reconciliation/evidence"
import type { JobReductionRequestDto } from "@/lib/api/generated/types.gen"
import { canDecideJobReduction } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobReductionPath, jobRevisionPath } from "@/lib/navigation/job-paths"
import { jobRevision } from "./api"
import { BackToJobs, JobCard, MaterialName, Quantity } from "./job-values"
import { CopyJobRequestLink, JobExceptionDecision } from "./job-exception-review"
import { decideReduction, jobReduction, reductionError } from "./reduction-api"

const statuses = new Map([["pending", "Awaiting approval"], ["approved", "Approved"], ["rejected", "Rejected"]])

export function JobReductionDetailPage() {
  const { scope } = useVerifiedStaff()
  const { jobId, requestId } = useParams()
  const id = z.uuid().safeParse(requestId).data
  const query = useQuery({ ...jobReduction(scope, jobId!, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Requirement reduction evidence" actions={<BackToJobs jobId={jobId} />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading reduction evidence..." />
      : <ReductionEvidence key={id} request={query.data} refreshing={query.isFetching}
          refresh={async () => (await query.refetch()).isSuccess} />}
  </>
}

function ReductionEvidence({ request, refreshing, refresh }: {
  request: JobReductionRequestDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { account, scope } = useVerifiedStaff()
  const revision = useQuery(jobRevision(scope, request.jobId, request.approvedRevision))
  const line = revision.data?.lines.find((item) => item.id === request.requirementId)
  const cache = useQueryClient()
  const { decision, jobId } = request
  const reviewer = canDecideJobReduction(account)
  const own = request.requestedBy === account.userId
  const pending = request.status === "pending"
  const canDecide = pending && reviewer && !own
  const unit = line?.material.unitSymbol
  const quantity = (value: string) => unit ? <Quantity value={value} unit={unit} /> : <span>{value}</span>

  return <>
    <JobCard title="Recorded request" actions={<Badge variant="outline">{statuses.get(request.status) ?? "Status unavailable"}</Badge>}>
      {line && <MaterialName material={line.material} />}
      {revision.isPending && <LoadingState label="Loading reviewed BOM..." />}
      {revision.isError && <ReadFailure error={revision.error} retry={() => void revision.refetch()} />}
      {revision.isSuccess && !line && <Alert variant="destructive"><AlertTitle>Reviewed material is unavailable</AlertTitle></Alert>}
      <dl className="grid gap-4 text-sm sm:grid-cols-2">
        <EvidenceItem name="Previously approved">{quantity(request.previousQuantity)}</EvidenceItem>
        <EvidenceItem name="Proposed approved quantity">{quantity(request.proposedQuantity)}</EvidenceItem>
        <EvidenceItem name="Net issued when requested">{quantity(request.effectiveNetIssued)}</EvidenceItem>
        <EvidenceItem name="Outstanding reserved when requested">{quantity(request.outstandingReserved)}</EvidenceItem>
        {request.releasePlan?.map((row, index) => <EvidenceItem name={`Unused reservation release ${index + 1}`} key={row.reservationId}>
          {quantity(row.quantity)} <span className="block break-all text-xs text-muted-foreground">{row.reservationId}</span>
        </EvidenceItem>)}
        <EvidenceItem name="Requested by"><StaffReference id={request.requestedBy} /></EvidenceItem>
        <EvidenceItem name="Requested"><Timestamp value={request.requestedAt} /></EvidenceItem>
        <EvidenceItem name="Scope evidence">{request.scopeReference}</EvidenceItem>
        <EvidenceItem name="Request reason">{request.reason}</EvidenceItem>
      </dl>
      <div className="flex flex-wrap items-center gap-3">
        <RecordLink to={jobRevisionPath(jobId, request.originalApprovedRevision)}>Original BOM revision {request.originalApprovedRevision}</RecordLink>
        {request.approvedRevision !== request.originalApprovedRevision &&
          <RecordLink to={jobRevisionPath(jobId, request.approvedRevision)}>Reviewed BOM revision {request.approvedRevision}</RecordLink>}
      </div>
      {pending && own && <CopyJobRequestLink path={jobReductionPath(jobId, request.id)} />}
    </JobCard>
    {pending && reviewer && own && <Alert><AlertTitle>Independent reviewer required</AlertTitle>
      <AlertDescription>Another appointed Director must decide this request.</AlertDescription></Alert>}
    {decision && <JobCard title="Recorded decision">
      <dl className="grid gap-4 text-sm sm:grid-cols-2">
        <EvidenceItem name="Decided by"><StaffReference id={decision.actorId} /></EvidenceItem>
        <EvidenceItem name="Decided"><Timestamp value={decision.recordedAt} /></EvidenceItem>
        <EvidenceItem name="Decision reason">{decision.reason}</EvidenceItem>
      </dl>
      {decision.approvedRevision && <RecordLink to={jobRevisionPath(jobId, decision.approvedRevision)}>
        Approved BOM revision {decision.approvedRevision}
      </RecordLink>}
    </JobCard>}
    {canDecide && <JobExceptionDecision title="requirement reduction" approveLabel="Approve reduction"
      approval={unit ? `Record a new approved BOM revision with ${request.proposedQuantity} ${unit} for this requirement.${request.releasePlan?.length ? " The named unused reservations release in the same operation." : ""}` : undefined}
      rejection="Record the rejection and preserve the current approved BOM."
      reviewToken={request.reviewToken} refreshing={refreshing} refresh={refresh}
      blocker={request.approvalBlocker === "control.staleReview"
        ? "The approved BOM or commitments changed. You can reject this request so the requester can start a fresh review."
        : request.approvalBlocker === "job.releaseApprovalRequired" ? "Approval also requires authority to release job reservations."
        : request.approvalBlocker ? "The reviewed basis is unavailable for approval." : undefined}
      command={(choice) => decideReduction(jobId, request.id, choice)} errorMessage={reductionError}
      onCommitted={(result) => {
        cache.setQueryData(jobReduction(scope, jobId, request.id).queryKey, result)
        if (result.decision?.approvedRevision) void cache.invalidateQueries({ queryKey: protectedQueryKey(scope, "reporting") })
      }} />}
  </>
}
