import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useParams } from "react-router"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { AdjustmentStatus, EvidenceItem } from "@/features/reconciliation/evidence"
import type { JobOverrunDto, WasteReplacementDto } from "@/lib/api/generated/types.gen"
import { canDecideWasteReplacement, canRequestWasteReplacement } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath, postingPath } from "@/lib/navigation/inventory-paths"
import { jobOverrunPath, jobRevisionPath, newJobOverrunPath, newWasteReplacementPath, wasteReplacementPath } from "@/lib/navigation/job-paths"
import { jobRevision } from "./api"
import { CopyJobRequestLink, JobExceptionDecision } from "./job-exception-review"
import { BackToJobs, JobCard, MaterialName, Quantity } from "./job-values"
import { decideOverrun, decideReplacement, jobOverrun, replacementError, replacementProblem, wasteReplacement } from "./waste-replacement-api"

export function WasteReplacementDetailPage() {
  const { scope } = useVerifiedStaff()
  const { jobId, requestId } = useParams()
  const id = z.uuid().safeParse(requestId).data
  const query = useQuery({ ...wasteReplacement(scope, jobId!, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Waste replacement evidence" actions={<BackToJobs jobId={jobId} />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading replacement evidence..." />
      : <ReplacementEvidence key={id} request={query.data} refreshing={query.isFetching}
          refresh={async () => (await query.refetch()).isSuccess} />}
  </>
}

export function JobOverrunDetailPage() {
  const { scope } = useVerifiedStaff()
  const { jobId, requestId } = useParams()
  const id = z.uuid().safeParse(requestId).data
  const query = useQuery({ ...jobOverrun(scope, jobId!, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Material overrun evidence" actions={<BackToJobs jobId={jobId} />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading overrun evidence..." />
      : <ReplacementEvidence key={id} request={query.data} refreshing={query.isFetching}
          refresh={async () => (await query.refetch()).isSuccess} />}
  </>
}

function ReplacementEvidence({ request, refreshing, refresh }: {
  request: WasteReplacementDto | JobOverrunDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { scope, account } = useVerifiedStaff()
  const cache = useQueryClient()
  const snapshot = useQuery(jobRevision(scope, request.jobId, request.approvedRevision))
  const line = snapshot.data?.lines.find((row) => row.id === request.requirementId && row.material.baseUnitId === request.baseUnitId)
  const unit = line?.material.unitSymbol
  const quantity = (value: string) => unit ? <Quantity value={value} unit={unit} /> : value
  const pending = request.status === "pending"
  const own = request.requestedBy === account.userId
  const reviewer = canDecideWasteReplacement(account)
  const { decision, jobId, id } = request
  const overrun = !("wasteId" in request)
  const label = overrun ? "overrun" : "replacement"
  const path = overrun ? jobOverrunPath(jobId, id) : wasteReplacementPath(jobId, id)
  const source = overrun ? newJobOverrunPath(jobId, request.requirementId) : newWasteReplacementPath(jobId, request.wasteId)

  return <>
    <JobCard title="Recorded request" actions={<AdjustmentStatus status={request.status} />}>
      {line && <MaterialName material={line.material} />}
      {snapshot.isPending && <LoadingState label="Loading reviewed BOM..." />}
      {snapshot.isError && <ReadFailure error={snapshot.error} retry={() => void snapshot.refetch()} />}
      {snapshot.isSuccess && !line && <Alert variant="destructive"><AlertTitle>Reviewed material is unavailable</AlertTitle></Alert>}
      <dl className="grid gap-4 text-sm sm:grid-cols-2">
        <EvidenceItem name={`Requested ${label}`}>{quantity(request.quantity)}</EvidenceItem>
        {!overrun && <EvidenceItem name="Approved waste reference">{request.wasteId}</EvidenceItem>}
        <EvidenceItem name="On hand when requested">{quantity(request.reviewedOnHand)}</EvidenceItem>
        <EvidenceItem name="Reserved when requested">{quantity(request.reviewedReserved)}</EvidenceItem>
        <EvidenceItem name="Requested by"><StaffReference id={request.requestedBy} /></EvidenceItem>
        <EvidenceItem name="Requested"><Timestamp value={request.requestedAt} /></EvidenceItem>
        <EvidenceItem name={overrun ? "Additional consumption on existing scope" : "Replacement reason"}>{request.reason}</EvidenceItem>
      </dl>
      <RecordLink to={jobRevisionPath(jobId, request.approvedRevision)}>Reviewed BOM revision {request.approvedRevision}</RecordLink>
      {pending && own && <CopyJobRequestLink path={path} />}
    </JobCard>
    {pending && reviewer && own && <Alert><AlertTitle>Independent reviewer required</AlertTitle>
      <AlertDescription>Another appointed Director must decide this request.</AlertDescription></Alert>}
    {decision && <JobCard title="Recorded decision">
      <dl className="grid gap-4 text-sm sm:grid-cols-2">
        <EvidenceItem name="Decided by"><StaffReference id={decision.actorId} /></EvidenceItem>
        <EvidenceItem name="Decided"><Timestamp value={decision.recordedAt} /></EvidenceItem>
        <EvidenceItem name="Decision reason">{decision.reason}</EvidenceItem>
        <EvidenceItem name={decision.movementId ? `Stock issued for ${label}` : "Stock effect"}>
          {decision.movementId ? quantity(request.quantity) : "Stock unchanged"}
        </EvidenceItem>
      </dl>
      <div className="flex flex-wrap gap-3">
        {decision.postingId && <RecordLink to={postingPath(decision.postingId)}>View {label} posting</RecordLink>}
        {decision.movementId && <RecordLink to={movementPath(decision.movementId)}>View {label} movement</RecordLink>}
        {request.status === "rejected" && own && canRequestWasteReplacement(account) &&
          <RecordLink to={source}>{overrun ? "Review the approved requirement again" : "Review the waste source again"}</RecordLink>}
      </div>
    </JobCard>}
    {pending && reviewer && !own && <JobExceptionDecision<WasteReplacementDto | JobOverrunDto>
      title={overrun ? "material overrun" : "waste replacement"} approveLabel={`Approve ${label}`}
      approval={unit ? `Issue ${request.quantity} ${unit} from available stock ${overrun ? "for the existing approved scope" : "against the approved waste"}.` : undefined}
      rejection="Record the rejection and leave stock unchanged." reviewToken={request.reviewToken}
      blocker={request.approvalBlocker ? replacementProblem(request.approvalBlocker) : undefined}
      refreshing={refreshing} refresh={refresh} command={(choice) => overrun ? decideOverrun(jobId, id, choice) : decideReplacement(jobId, id, choice)}
      errorMessage={replacementError} onCommitted={(result) => {
        cache.setQueryData((overrun ? jobOverrun : wasteReplacement)(scope, jobId, id).queryKey, result)
        if (result.decision?.postingId) void cache.invalidateQueries({ queryKey: protectedQueryKey(scope, "reporting") })
      }} />}
  </>
}