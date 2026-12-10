import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useParams } from "react-router"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Alert, AlertTitle } from "@/components/ui/alert"
import { Badge } from "@/components/ui/badge"
import { EvidenceItem } from "@/features/reconciliation/evidence"
import type { ExceptionalClosureRequestDto } from "@/lib/api/generated/types.gen"
import { exceptionalClosureAccess, meetsRequirement } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { exceptionalClosurePath, jobPath } from "@/lib/navigation/job-paths"
import { closureVariantLabel, decideExceptionalClosure, exceptionalClosure, exceptionalClosureError } from "./exceptional-closure-api"
import { ClosureBasisEvidence, SettlementEvidence } from "./exceptional-closure-evidence"
import { CopyJobRequestLink, JobExceptionDecision } from "./job-exception-review"
import { BackToJobs, JobCard } from "./job-values"

export function ExceptionalClosureDetailPage() {
  const { scope } = useVerifiedStaff()
  const { jobId, requestId } = useParams()
  const id = z.uuid().safeParse(requestId).data
  const query = useQuery({ ...exceptionalClosure(scope, jobId!, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Exceptional closure evidence" actions={<BackToJobs jobId={jobId} />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading reviewed closure evidence..." />
      : <RequestEvidence request={query.data} refreshing={query.isFetching}
          refresh={async () => (await query.refetch()).isSuccess} />}
  </>
}

function RequestEvidence({ request, refreshing, refresh }: {
  request: ExceptionalClosureRequestDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { account, scope } = useVerifiedStaff()
  const cache = useQueryClient()
  const reviewer = meetsRequirement(account, exceptionalClosureAccess.decide)
  const own = request.requestedBy === account.userId
  const pending = request.status === "pending"
  const cancelling = request.variant === "cancelWithIssuedMaterial"
  const decision = request.decision
  const confirmation = request.confirmation

  return <>
    <JobCard title={closureVariantLabel(request.variant)} actions={<Badge variant="outline" className="capitalize">{request.status}</Badge>}>
      <dl className="grid gap-4 text-sm sm:grid-cols-2">
        <EvidenceItem name="Requested by"><StaffReference id={request.requestedBy} /></EvidenceItem>
        <EvidenceItem name="Requested"><Timestamp value={request.requestedAt} /></EvidenceItem>
        <EvidenceItem name="Closure reason">{request.reason}</EvidenceItem>
        {confirmation && <>
          <EvidenceItem name="Supervisor confirmation">{confirmation.supervisorConfirmation}</EvidenceItem>
          <EvidenceItem name="Installation, customer handover and reconciliation">
            {confirmation.installationConfirmed && confirmation.customerHandoverConfirmed && confirmation.materialReconciliationConfirmed
              ? "Confirmed by requester" : "Incomplete"}
          </EvidenceItem>
          {confirmation.externalHandoverReference &&
            <EvidenceItem name="External handover reference">{confirmation.externalHandoverReference}</EvidenceItem>}
        </>}
      </dl>
      {pending && own && <CopyJobRequestLink path={exceptionalClosurePath(request.jobId, request.id)} />}
    </JobCard>
    <ClosureBasisEvidence basis={request.basis} capturedAt={request.requestedAt} />
    <JobCard title={cancelling ? "Retained materials and custody" : "Verified installation and settlement"}>
      <SettlementEvidence basis={request.basis} lines={request.lines} cancelled={cancelling} />
    </JobCard>
    {decision && <JobCard title="Recorded decision">
      <dl className="grid gap-4 text-sm sm:grid-cols-2">
        <EvidenceItem name="Decided by"><StaffReference id={decision.actorId} /></EvidenceItem>
        <EvidenceItem name="Decided"><Timestamp value={decision.recordedAt} /></EvidenceItem>
        <EvidenceItem name="Decision reason">{decision.reason}</EvidenceItem>
      </dl>
      {decision.approved && <RecordLink to={jobPath(request.jobId)}>View closed job</RecordLink>}
    </JobCard>}
    {pending && reviewer && own && <Alert><AlertTitle>Another appointed Director must decide this request.</AlertTitle></Alert>}
    {pending && reviewer && !own && <JobExceptionDecision title="exceptional closure"
      approveLabel="Approve closure" approval={cancelling
        ? "Cancel the job and release its reviewed unused reservations. The physical stock ledger stays unchanged."
        : "Complete the job and release its reviewed unused reservations. The physical stock ledger stays unchanged."}
      rejection="Record the rejection. The job and inventory stay as they are." reviewToken={request.reviewToken}
      blocker={request.approvalBlocker ? "The job, material evidence or reservations changed since submission." : undefined}
      refreshing={refreshing} refresh={refresh} command={(choice) => decideExceptionalClosure(request.jobId, request.id, choice)}
      errorMessage={exceptionalClosureError} onCommitted={() => {
        void refresh()
        void cache.invalidateQueries({ queryKey: protectedQueryKey(scope, "reporting") })
      }} />}
  </>
}