import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Controller, useForm } from "react-hook-form"
import { Link, useMatch, useParams } from "react-router"
import { AttestationField, NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { isBusinessLocked, type BusinessCommand } from "@/lib/api/business-operations"
import type { JobClosureResultDto, JobReadinessDto } from "@/lib/api/generated/types.gen"
import { zCompleteJobResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canReadStockHistory } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobIssuesHistoryPath } from "@/lib/navigation/inventory-paths"
import { jobReservationsPath } from "@/lib/navigation/job-paths"
import { cancelJob, completeJob, jobActions, jobReadiness } from "./api"
import { JobConfirmation, JobFormProblem, jobWriteError, mapJobErrors, needsJobRefresh, singleLine } from "./job-forms"
import { ClosureEvidence } from "./job-readiness"
import { BackToJobs, JobCard, JobStatus, JobTable, MaterialName, Quantity, jobStatusLabels } from "./job-values"

const attestations = [
  ["installationConfirmed", "Installation is complete"],
  ["customerHandoverConfirmed", "Customer handover took place"],
  ["materialReconciliationConfirmed", "Material issues and reusable returns have been reconciled"],
] as const
type Evidence = Record<typeof attestations[number][0], boolean> & {
  reason: string; supervisorConfirmation: string; externalHandoverReference: string
}
type Review = { basis: JobReadinessDto; evidence: Evidence; command: BusinessCommand<JobClosureResultDto> }
const blankEvidence: Evidence = {
  reason: "", supervisorConfirmation: "", externalHandoverReference: "",
  installationConfirmed: false, customerHandoverConfirmed: false, materialReconciliationConfirmed: false,
}

function meaningful(text: string) { return text.length <= 1000 && /[\p{L}\p{N}]/u.test(text) }

export function ClosurePage() {
  const { jobId: id } = useParams()
  const completing = !!useMatch("/app/jobs/:jobId/complete")
  const action = completing ? "Complete job" : "Cancel job"
  const { scope, account } = useVerifiedStaff()
  const query = useQuery(jobReadiness(scope, id!))
  const view = query.data
  const operation = useBusinessOperation()
  const { state } = operation
  const locked = isBusinessLocked(state)
  const form = useForm<Evidence>({ defaultValues: blankEvidence })
  const { errors } = form.formState
  const trigger = useRef<HTMLButtonElement>(null)
  const [review, setReview] = useState<Review>()
  const [problem, setProblem] = useState<string>()
  const [stale, setStale] = useState(false)
  const actionName = completing ? jobActions.complete : jobActions.cancel
  const original = (state.phase === "committed" || state.phase === "replayed") && state.action === actionName
    ? zCompleteJobResponse.safeParse(state.result).data : undefined
  const result = original?.closure.jobId === id ? original : undefined
  const allowed = view?.actorCanClose && !!view.reviewToken && (completing
    ? view.status === "active" && !!view.currentApprovedRevision && view.canComplete
    : (view.status === "draft" || (view.status === "active" && !!view.currentApprovedRevision)) && view.canCancel)

  function prepare(values: Evidence) {
    if (!view || !view.reviewToken || !allowed || locked || stale || query.isFetching || query.isError) return
    setProblem(undefined)
    form.clearErrors()
    let invalid = false
    function invalidField(name: keyof Evidence, message: string) {
      form.setError(name, { message }, { shouldFocus: !invalid })
      invalid = true
    }
    const reason = values.reason.trim()
    const supervisorConfirmation = values.supervisorConfirmation.trim()
    const externalHandoverReference = values.externalHandoverReference.trim().normalize("NFC")
    if (!meaningful(reason)) invalidField("reason", "Enter a meaningful reason of up to 1,000 characters.")
    if (completing) {
      for (const [name] of attestations) if (!values[name]) invalidField(name, "Confirm this before completing the job.")
      if (!meaningful(supervisorConfirmation)) invalidField("supervisorConfirmation", "Record the actual supervisor confirmation.")
      if (externalHandoverReference && !singleLine(externalHandoverReference, 128)) {
        invalidField("externalHandoverReference", "Use a single line of up to 128 characters.")
      }
    }
    if (invalid) return
    const base = { reason, expectedJobVersion: view.jobVersion, reviewToken: view.reviewToken }
    const command = completing ? completeJob(view.jobId, {
      ...base, expectedApprovedRevision: view.currentApprovedRevision!, supervisorConfirmation,
      ...(externalHandoverReference ? { externalHandoverReference } : {}),
      installationConfirmed: true, customerHandoverConfirmed: true, materialReconciliationConfirmed: true,
    }) : cancelJob(view.jobId, { ...base, ...(view.status === "active" ? { expectedApprovedRevision: view.currentApprovedRevision! } : {}) })
    setReview({ basis: view, evidence: { ...values, reason, supervisorConfirmation, externalHandoverReference }, command })
  }

  async function refresh() {
    const updated = await query.refetch()
    if (updated.isSuccess) setStale(false)
  }

  async function submit() {
    if (!review || locked) return
    setReview(undefined)
    const outcome = await operation.submit(review.command)
    if (outcome.status !== "rejected") return
    setProblem(outcome.error instanceof Error && "code" in outcome.error && outcome.error.code === "job.staleClosureReview"
      ? "Job quantities changed during review. Check the refreshed readiness and confirm again."
      : jobWriteError(outcome.error))
    mapJobErrors(form, ["reason", "supervisorConfirmation", "externalHandoverReference", ...attestations.map(([name]) => name)], outcome.error)
    if (needsJobRefresh(outcome.error)) {
      setStale(true)
      await refresh()
    }
  }

  return <>
    <PageHeader title={action} description={view && `Job card ${view.jobCardReference}`} actions={<BackToJobs jobId={id} />} />
    {result && <ClosureResult view={view} result={result} />}
    {problem && !result && <JobFormProblem message={problem} />}
    {query.isPending ? <LoadingState label="Loading job readiness…" /> : query.isError
      ? <ReadFailure error={query.error} retry={() => void refresh()} /> : view && <>
        {!result && <JobCard title="Current readiness" actions={<Button type="button" variant="outline" size="sm"
          onClick={() => void refresh()} disabled={locked || query.isFetching}>Refresh review</Button>}>
          <div className="flex flex-wrap items-center gap-3"><JobStatus status={view.status} />
            <span className="text-xs text-muted-foreground">As of <Timestamp value={view.asOf} /></span>
          </div>
          <ClosureBasis view={view} completing={completing} />
          {!allowed && canReadStockHistory(account) && view.cancellationBlocker === "job.closureReconciliation" &&
            <Button variant="outline" asChild><Link to={jobIssuesHistoryPath(view.jobId)}>View original issues</Link></Button>}
        </JobCard>}
        {result && <JobCard title="Current job"><div className="flex flex-wrap items-center gap-3"><JobStatus status={view.status} />
          <Button asChild variant="outline"><Link to={jobReservationsPath(view.jobId)}>View current reservations</Link></Button></div></JobCard>}
        {allowed && !result && <form noValidate onSubmit={form.handleSubmit(prepare)} className="max-w-3xl">
          <fieldset disabled={locked} className="min-w-0">
            <JobCard title={completing ? "Handover evidence" : "Cancellation evidence"}>
              <NotesField id="closure-reason" label={completing ? "Completion reason" : "Cancellation reason"} required maxLength={1000}
                error={errors.reason?.message} {...form.register("reason")} />
              {completing && <>
                {attestations.map(([name, label]) => <Controller key={name} name={name} control={form.control} render={({ field }) =>
                  <AttestationField id={`closure-${name}`} label={label} ref={field.ref} checked={field.value} required
                    error={errors[name]?.message} onCheckedChange={(checked) => field.onChange(checked === true)} />} />)}
                <NotesField id="closure-supervisor" label="Supervisor confirmation" description="Record the supervisor’s actual confirmation or evidence reference."
                  required maxLength={1000} error={errors.supervisorConfirmation?.message} {...form.register("supervisorConfirmation")} />
                <TextField id="closure-handover" label="External handover reference (optional)" maxLength={128}
                  error={errors.externalHandoverReference?.message} {...form.register("externalHandoverReference")} />
              </>}
              <Button ref={trigger} type="submit" disabled={locked || stale || query.isFetching}>
                {completing ? "Review completion" : "Review cancellation"}
              </Button>
            </JobCard>
          </fieldset>
        </form>}
      </>}
    <JobConfirmation open={!!review} trigger={trigger} close={() => setReview(undefined)} confirm={() => void submit()}
      title={completing ? "Confirm job completion" : "Confirm job cancellation"} action={action} disabled={locked}
      description="Confirm the reviewed evidence. Closing the job releases unused reservations in the same transaction.">
      {review && <>
        <ClosureBasis view={review.basis} completing={completing} />
        <p className="text-sm whitespace-pre-wrap wrap-break-word">Reason · {review.evidence.reason}</p>
        {completing && <div className="space-y-1 text-sm whitespace-pre-wrap wrap-break-word">
          <p>Installation, customer handover and material reconciliation confirmed.</p>
          <p>Supervisor confirmation · {review.evidence.supervisorConfirmation}</p>
          {review.evidence.externalHandoverReference && <p>External handover · {review.evidence.externalHandoverReference}</p>}
        </div>}
      </>}
    </JobConfirmation>
  </>
}

function ClosureBasis({ view, completing }: { view: JobReadinessDto; completing: boolean }) {
  const blocker = completing ? view.completionBlocker : view.cancellationBlocker
  const message = blocker === "job.wasteSettlementRequired"
    ? "Recorded waste requires an authorized exceptional settlement before this job can close."
    : blocker === "job.closureReconciliation"
    ? completing ? "Normal completion requires all approved material net issued and zero outstanding reservations."
      : "Cancellation requires zero net issued stock. Record any physically verified reusable returns against their original issues."
    : blocker ? "This job’s current lifecycle does not allow this action."
      : !view.actorCanClose ? "Your current account cannot close this job." : undefined
  return <>
    {message && <p role="status" className="text-sm">{message}</p>}
    {view.requirements.length === 0 ? <p className="text-sm">No approved requirements or reservations to release.</p>
      : <ul aria-label="Reviewed closure quantities" className="max-h-[38dvh] divide-y overflow-auto border">
        {view.requirements.map((line) => <li key={line.requirementId} className="grid gap-2 p-3 sm:grid-cols-[minmax(0,1fr)_2fr]">
          <MaterialName material={line.material} />
          <dl className="grid grid-cols-2 gap-2 text-sm sm:grid-cols-3">
            {([
              ["Approved", line.approvedQuantity], ["Net issued", line.effectiveNetIssued],
              ["Recorded waste", line.effectivePostIssueWaste], ["Net issued excluding waste", line.nonWasteNetIssued],
              [blocker ? "Outstanding reservation" : "Reservation to release", line.outstandingReserved],
            ] as const).map(([label, value]) => <div key={label}><dt className="text-xs text-muted-foreground">{label}</dt>
              <dd><Quantity value={value} unit={line.material.unitSymbol} /></dd></div>)}
          </dl>
        </li>)}
      </ul>}
  </>
}

function ClosureResult({ view, result }: { view?: JobReadinessDto; result: JobClosureResultDto }) {
  const materials = new Map(view?.requirements.map((line) => [line.requirementId, line.material]))
  return <>
    <ClosureEvidence view={view} closure={result.closure} />
    <JobCard title="Committed reservation release" detail={`Job ${jobStatusLabels[result.closure.status].toLowerCase()}.`}>
      {result.releasedReservations.length === 0 ? <p className="text-sm">No unused reservations were released.</p>
        : <JobTable label="Reservations released at closure" className="min-w-100">
          <TableHeader><TableRow><TableHead scope="col">Material</TableHead><TableHead scope="col">Released</TableHead>
            <TableHead scope="col">Reservation event</TableHead></TableRow></TableHeader>
          <TableBody>{result.releasedReservations.map((line) => <TableRow key={line.eventId}>
            <TableCell>{materials.has(line.requirementId)
              ? <MaterialName material={materials.get(line.requirementId)!} /> : "Material details unavailable"}</TableCell>
            <TableCell><Quantity value={line.releasedQuantity} unit={line.unitSymbol} /></TableCell>
            <TableCell>Release event {line.eventNo}</TableCell>
          </TableRow>)}</TableBody>
        </JobTable>}
    </JobCard>
  </>
}
