import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { Link, useParams } from "react-router"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { StaffReference } from "@/components/inventory/staff-reference"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { isBusinessLocked } from "@/lib/api/business-operations"
import type { ActivateJobRequest, ActivateJobResultDto, AllocationPlanDto } from "@/lib/api/generated/types.gen"
import { zActivateJobBody, zActivateJobResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { jobAccess, meetsRequirement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobReservationsPath } from "@/lib/navigation/job-paths"
import { activateJob, jobActions, jobAllocation, jobDetail } from "./api"
import { JobConfirmation, JobFormProblem, jobWriteError, mapJobErrors, needsJobRefresh,
  reasonableEvidence, singleLine, validJobPayload } from "./job-forms"
import { BackToJobs, JobCard, JobStatus, JobTable, MaterialName, Quantity } from "./job-values"

type Evidence = { reason: string; signOffReference: string }
type Review = { plan: AllocationPlanDto; body: ActivateJobRequest }

export function JobActivationPage() {
  const id = useParams().jobId!
  const { account, scope } = useVerifiedStaff()
  const operation = useBusinessOperation()
  const { state } = operation
  const locked = isBusinessLocked(state)
  const detail = useQuery(jobDetail(scope, id))
  const isDraft = detail.data?.job.status === "draft"
  const plan = useQuery({ ...jobAllocation(scope, id), enabled: isDraft })
  const canActivate = meetsRequirement(account, jobAccess.activate) && plan.data?.canActivate === true
  const form = useForm<Evidence>({ defaultValues: { reason: "", signOffReference: "" } })
  const [review, setReview] = useState<Review>()
  const [problem, setProblem] = useState<string>()
  const [stale, setStale] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const original = (state.phase === "committed" || state.phase === "replayed") && state.action === jobActions.activate
    ? zActivateJobResponse.safeParse(state.result).data : undefined
  const committed = original?.job.job.id === id ? original : undefined
  const { errors } = form.formState

  function prepare(values: Evidence) {
    if (!plan.data || !canActivate || !isDraft || locked || stale || plan.isFetching || plan.isError) return
    form.clearErrors()
    const reason = reasonableEvidence(values.reason, true)
    const reference = values.signOffReference.trim().normalize("NFC")
    const referenceInvalid = !!reference && !singleLine(reference, 128)
    if (reason) form.setError("reason", { message: reason }, { shouldFocus: true })
    if (referenceInvalid) form.setError("signOffReference", { message: "Enter a single-line sign-off reference of up to 128 characters." },
      { shouldFocus: !reason })
    if (reason || referenceInvalid) return
    const body = zActivateJobBody.parse({
      expectedJobVersion: plan.data.jobVersion,
      expectedRequirementRevision: plan.data.requirementRevision,
      reason: values.reason.trim(),
      signOffReference: reference || null,
      allocations: plan.data.lines.map((line) => ({
        requirementId: line.requirementId,
        materialId: line.material.materialId,
        expectedStockVersion: line.stockVersion,
        requiredQuantity: line.requiredQuantity,
        proposedAllocation: line.proposedAllocation,
      })),
    })
    const size = validJobPayload(body)
    if (size) { setProblem(size); return }
    setProblem(undefined)
    setReview({ plan: plan.data, body })
  }

  async function refreshPlan() {
    const refreshed = await plan.refetch()
    if (refreshed.isSuccess) setStale(false)
    void detail.refetch()
  }

  async function confirm() {
    if (!review || locked || !meetsRequirement(account, jobAccess.activate)) return
    setReview(undefined)
    const outcome = await operation.submit(activateJob(id, review.body))
    if (outcome.status === "rejected") {
      setProblem(jobWriteError(outcome.error))
      mapJobErrors(form, ["reason", "signOffReference"], outcome.error)
      if (needsJobRefresh(outcome.error)) {
        setStale(true)
        await refreshPlan()
      }
    }
  }

  return <>
    <PageHeader title="Initial allocation plan" description={detail.data && `Job card ${detail.data.job.jobCardReference} · ${detail.data.job.title}`}
      actions={<BackToJobs jobId={id} />} />
    {committed && <ActivationResult result={committed} />}
    {detail.isPending ? <LoadingState label="Loading job…" /> : detail.isError
      ? <ReadFailure error={detail.error} retry={() => void detail.refetch()} />
      : !isDraft || committed ? <JobCard title="Current job">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <JobStatus status={detail.data.job.status} />
          <Button variant="outline" asChild><Link to={jobReservationsPath(id)}>View reservations</Link></Button>
        </div>
        {!committed && <p className="text-sm text-muted-foreground">Initial allocation is available for draft jobs.</p>}
      </JobCard>
        : <>
          {problem && <JobFormProblem message={problem} />}
          {plan.isPending ? <LoadingState label="Loading allocation plan…" />
            : plan.isError ? <ReadFailure error={plan.error} retry={() => void refreshPlan()} />
              : <JobCard title="Proposed allocation" detail="Initial allocation uses the available quantity up to each requirement."
                actions={<Button variant="outline" size="sm" disabled={plan.isFetching || locked} onClick={() => void refreshPlan()}>
                  Refresh plan
                </Button>}>
                <AllocationFlags plan={plan.data} />
                {plan.data.emptyBom && <p className="text-sm">Add at least one material requirement to continue.</p>}
                {plan.data.lines.length > 0 && <AllocationLines plan={plan.data} />}
                <p className="text-xs text-muted-foreground">Preview as of <Timestamp value={plan.data.asOf} /></p>
              </JobCard>}
          {plan.data && !plan.isError && plan.data.canActivate && meetsRequirement(account, jobAccess.activate) &&
            <form noValidate onSubmit={form.handleSubmit(prepare)} className="max-w-3xl">
              <fieldset disabled={locked} className="min-w-0">
                <JobCard title="Digital BOM approval">
                  <NotesField id="activation-reason" label="Activation reason" required maxLength={1000}
                    error={errors.reason?.message} {...form.register("reason")} />
                  <TextField id="activation-reference" label="External sign-off reference (optional)" maxLength={128}
                    error={errors.signOffReference?.message} {...form.register("signOffReference")} />
                  <Button ref={trigger} type="submit" disabled={locked || stale || plan.isFetching}>Review activation</Button>
                </JobCard>
              </fieldset>
            </form>}
        </>}
    <JobConfirmation open={!!review && meetsRequirement(account, jobAccess.activate)} close={() => setReview(undefined)}
      confirm={() => void confirm()} trigger={trigger} title="Confirm job activation"
      description="Approve the reviewed BOM and apply these initial allocations in one transaction."
      action="Activate job" disabled={locked}>
      {review && <>
        <div className="space-y-1 text-sm wrap-break-word">
          <p>Draft revision {review.body.expectedRequirementRevision}</p>
          <p className="whitespace-pre-wrap">Reason · {review.body.reason}</p>
          {review.body.signOffReference && <p>External sign-off · {review.body.signOffReference}</p>}
        </div>
        <ReviewedAllocations plan={review.plan} />
      </>}
    </JobConfirmation>
  </>
}

function AllocationFlags({ plan }: { plan: AllocationPlanDto }) {
  const flags = [
    ["Activation service", plan.activationEnabled ? "Enabled" : "Disabled"],
    ["Your activation permission", plan.actorCanActivate ? "Allowed" : "Unavailable"],
    ["Plan eligibility", plan.planEligible ? "Eligible" : "Blocked"],
    ["Activation", plan.canActivate ? "Ready to confirm" : "Unavailable"],
  ] as const
  return <dl className="grid gap-3 text-sm sm:grid-cols-2 xl:grid-cols-4">{flags.map(([label, value]) =>
    <div key={label} className="border bg-muted/30 p-3"><dt className="text-xs text-muted-foreground">{label}</dt><dd>{value}</dd></div>)}</dl>
}

function AllocationLines({ plan }: { plan: AllocationPlanDto }) {
  return <JobTable label="Allocation by material" className="min-w-144">
    <TableHeader className="bg-muted/50"><TableRow>
      {["Material", "Required", "Available", "Proposed allocation", "Proposed shortage", "Eligibility"].map((label) =>
        <TableHead key={label} scope="col">{label}</TableHead>)}
    </TableRow></TableHeader>
    <TableBody>{plan.lines.map((line) => <TableRow key={line.requirementId}>
      <TableCell><MaterialName material={line.material} /></TableCell>
      <TableCell><Quantity value={line.requiredQuantity} unit={line.material.unitSymbol} /></TableCell>
      <TableCell><Quantity value={line.availableQuantity} unit={line.material.unitSymbol}
        absent={line.ineligibilityReason === "opening_required" ? "Pending opening" : "Unavailable"} /></TableCell>
      <TableCell><Quantity value={line.proposedAllocation} unit={line.material.unitSymbol} /></TableCell>
      <TableCell><Quantity value={line.proposedShortage} unit={line.material.unitSymbol} /></TableCell>
      <TableCell><Badge variant={line.eligible ? "outline" : "secondary"}>
        {line.eligible ? "Eligible" : line.ineligibilityReason === "material_inactive" ? "Inactive material"
          : line.ineligibilityReason === "opening_required" ? "Opening required" : "Blocked"}
      </Badge></TableCell>
    </TableRow>)}</TableBody>
  </JobTable>
}

function ReviewedAllocations({ plan }: { plan: AllocationPlanDto }) {
  return <ul aria-label="Reviewed allocations" className="max-h-[42dvh] divide-y overflow-y-auto border bg-muted/30">
    {plan.lines.map((line) => <li key={line.requirementId} className="grid gap-2 p-3 sm:grid-cols-[minmax(0,1fr)_2fr]">
      <MaterialName material={line.material} />
      <dl className="grid grid-cols-2 gap-2 text-sm sm:grid-cols-4">
        {([
          ["Required", line.requiredQuantity], ["Available", line.availableQuantity],
          ["Proposed allocation", line.proposedAllocation], ["Proposed shortage", line.proposedShortage],
        ] as const).map(([label, value]) => <div key={label} className="min-w-0">
          <dt className="text-xs text-muted-foreground">{label}</dt>
          <dd className="tabular-nums wrap-break-word">{value === null ? "Unavailable" : `${value} ${line.material.unitSymbol}`}</dd>
        </div>)}
      </dl>
    </li>)}
  </ul>
}

function ActivationResult({ result }: { result: ActivateJobResultDto }) {
  const materials = new Map(result.job.requirementRevision.lines.map((line) => [line.id, line.material]))
  return <JobCard title="Original activation result" detail="The approved BOM and quantities recorded at activation.">
    <dl className="grid gap-3 text-sm sm:grid-cols-2">
      <div><dt className="text-muted-foreground">Approved revision</dt><dd>{result.job.job.currentApprovedRevision}</dd></div>
      <div><dt className="text-muted-foreground">Approved at</dt><dd><Timestamp value={result.approvedAt} /></dd></div>
      <div><dt className="text-muted-foreground">Approved by</dt><dd><StaffReference id={result.approvedBy} /></dd></div>
      <div><dt className="text-muted-foreground">Reason</dt><dd className="whitespace-pre-wrap wrap-break-word">{result.reason}</dd></div>
      {result.signOffReference && <div><dt className="text-muted-foreground">External sign-off reference</dt>
        <dd className="wrap-break-word">{result.signOffReference}</dd></div>}
    </dl>
    <JobTable label="Committed initial allocations" className="min-w-88">
      <TableHeader className="bg-muted/50"><TableRow><TableHead scope="col">Material</TableHead>
        <TableHead scope="col">Allocated</TableHead><TableHead scope="col">Shortage at activation</TableHead></TableRow></TableHeader>
      <TableBody>{result.allocations.map((line) => {
        const material = materials.get(line.requirementId)
        return <TableRow key={line.requirementId}>
          <TableCell>{material ? <MaterialName material={material} /> : "Material details unavailable"}</TableCell>
          <TableCell><Quantity value={line.allocatedQuantity} unit={line.unitSymbol} /></TableCell>
          <TableCell><Quantity value={line.shortage} unit={line.unitSymbol} /></TableCell>
        </TableRow>
      })}</TableBody>
    </JobTable>
  </JobCard>
}
