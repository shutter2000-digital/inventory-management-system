import { useRef, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { useParams } from "react-router"
import { z } from "zod"
import { NotesField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Confirmation, EvidenceItem, validReason } from "@/features/reconciliation/evidence"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { JobReductionRequestDto } from "@/lib/api/generated/types.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canDecideJobReduction } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobReductionPath, jobRevisionPath } from "@/lib/navigation/job-paths"
import { jobRevision } from "./api"
import { BackToJobs, JobCard, MaterialName, Quantity } from "./job-values"
import { decideReduction, jobReduction, reductionError, type ReductionChoice } from "./reduction-api"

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
  const [copyStatus, setCopyStatus] = useState("")
  const { decision, jobId } = request
  const reviewer = canDecideJobReduction(account)
  const own = request.requestedBy === account.userId
  const pending = request.status === "pending"
  const canDecide = pending && reviewer && !own
  const unit = line?.material.unitSymbol
  const quantity = (value: string) => unit ? <Quantity value={value} unit={unit} /> : <span>{value}</span>

  async function copyLink() {
    try {
      await navigator.clipboard.writeText(new URL(jobReductionPath(jobId, request.id), window.location.origin).href)
      setCopyStatus("Request link copied.")
    } catch {
      setCopyStatus("Copy the request link from your browser address bar.")
    }
  }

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
      {pending && own && <div className="flex flex-wrap items-center gap-3">
        <Button type="button" variant="outline" onClick={() => void copyLink()}>Copy request link</Button>
        <p className="text-sm text-muted-foreground">Share this link with an appointed Director for review.</p>
        {copyStatus && <span className="text-sm" role="status">{copyStatus}</span>}
      </div>}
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
    {canDecide && <ReductionDecision request={request} refreshing={refreshing} refresh={refresh} unit={unit} />}
  </>
}

function ReductionDecision({ request, refreshing, refresh, unit }: {
  request: JobReductionRequestDto; refreshing: boolean; refresh: () => Promise<boolean>; unit?: string
}) {
  const { scope } = useVerifiedStaff()
  const cache = useQueryClient()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm({ defaultValues: { reason: "" } })
  const trigger = useRef<HTMLButtonElement>(null)
  const [review, setReview] = useState<ReductionChoice>()
  const [problem, setProblem] = useState<string>()
  const [needsRefresh, setNeedsRefresh] = useState(false)
  const { reviewToken, approvalBlocker } = request
  const canApprove = !!reviewToken && !approvalBlocker && !!unit
  const changed = review?.action === "approve" && (!canApprove || review.reviewToken !== reviewToken)
  const blocked = locked || refreshing || needsRefresh

  function prepare(action: ReductionChoice["action"], button: HTMLButtonElement) {
    if (blocked || (action === "approve" && !canApprove)) return
    trigger.current = button
    void form.handleSubmit(({ reason }) => {
      if (!validReason(reason))
        return form.setError("reason", { message: "Enter a meaningful decision reason." }, { shouldFocus: true })
      setReview(action === "approve" && reviewToken ? { action, reason: reason.trim(), reviewToken }
        : { action: "reject", reason: reason.trim() })
    })()
  }

  async function submit() {
    if (!review || changed || blocked) return
    setReview(undefined)
    setProblem(undefined)
    const result = await operation.submit(decideReduction(request.jobId, request.id, review))
    if (result.status === "committed" || result.status === "replayed") {
      cache.setQueryData(jobReduction(scope, request.jobId, request.id).queryKey, result.data)
      if (result.data.decision?.approvedRevision) void cache.invalidateQueries({ queryKey: protectedQueryKey(scope, "reporting") })
    } else if (result.status === "rejected") {
      setProblem(reductionError(result.error))
      if (result.error instanceof ApiError && result.error.status === 409) setNeedsRefresh(true)
    }
  }

  async function refreshReview() {
    if (await refresh()) {
      setNeedsRefresh(false)
      setProblem(undefined)
    }
  }

  const approving = review?.action === "approve"
  return <>
    {approvalBlocker && <Alert variant="destructive">
      <AlertTitle>Approval blocked</AlertTitle>
      <AlertDescription>{approvalBlocker === "control.staleReview"
        ? "The approved BOM or commitments changed. You can reject this request so the requester can start a fresh review."
        : "The reviewed basis is unavailable for approval."}</AlertDescription>
    </Alert>}
    {problem && <ErrorState title="Decision could not be recorded" description={problem} />}
    <JobCard title="Independent decision">
      <NotesField id="reduction-decision-reason" label="Decision reason" required maxLength={1000} disabled={locked}
        error={form.formState.errors.reason?.message} {...form.register("reason")} />
      <div className="flex flex-wrap gap-2">
        <Button type="button" disabled={!canApprove || blocked} onClick={(event) => prepare("approve", event.currentTarget)}>Approve reduction</Button>
        <Button type="button" variant="outline" disabled={blocked} onClick={(event) => prepare("reject", event.currentTarget)}>Reject request</Button>
        <Button type="button" variant="outline" disabled={locked || refreshing} onClick={() => void refreshReview()}>Refresh review</Button>
      </div>
    </JobCard>
    <Confirmation open={!!review} title={approving ? "Approve requirement reduction?" : "Reject requirement reduction?"}
      description={approving ? `Record a new approved BOM revision with ${request.proposedQuantity} ${unit} for this requirement.`
        : "Record the rejection and preserve the current approved BOM."}
      action={approving ? "Confirm approval" : "Confirm rejection"} trigger={trigger}
      blocked={changed || blocked} onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {changed ? <p role="alert">The review evidence changed. Close this review and check the request.</p>
        : <p className="whitespace-pre-wrap wrap-break-word">{review?.reason}</p>}
    </Confirmation>
  </>
}