import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useForm, useWatch } from "react-hook-form"
import { useNavigate, useParams } from "react-router"
import { z } from "zod"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { quantityMillionths, requiredQuantity } from "@/features/materials/quantity"
import { Confirmation, EvidenceItem, validReason } from "@/features/reconciliation/evidence"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { CreateJobReductionRequest, JobMaterialReadinessDto, JobReadinessDto, JobReservationDto, ReductionReservationReleaseDto } from "@/lib/api/generated/types.gen"
import { zCreateJobRequirementReductionBody } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { jobAccess, meetsRequirement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobReductionPath, jobReservationsPath } from "@/lib/navigation/job-paths"
import { jobReadiness, jobReservations } from "./api"
import { BackToJobs, JobCard, MaterialName, Quantity } from "./job-values"
import { reductionError, requestReduction } from "./reduction-api"

function releaseQuantity(value: bigint) {
  const digits = value.toString().padStart(7, "0")
  const fraction = digits.slice(-6).replace(/0+$/, "")
  return fraction ? `${digits.slice(0, -6)}.${fraction}` : digits.slice(0, -6)
}

type Fields = { quantity: string; scopeReference: string; reason: string; confirmed: boolean }

export function JobReductionRequestPage() {
  const { scope } = useVerifiedStaff()
  const { jobId, requirementId } = useParams()
  const id = z.uuid().safeParse(requirementId).data
  const query = useQuery({ ...jobReadiness(scope, jobId!), enabled: !!id })
  const view = query.data
  const line = view?.requirements.find((row) => row.requirementId === id)
  return <>
    <PageHeader title="Request requirement reduction" description={view ? `Job card ${view.jobCardReference}` : undefined}
      actions={<BackToJobs jobId={jobId} />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading approved requirements..." />
      : !line || !view ? <ReadFailure error={null} />
      : <ReductionForm key={id} view={view} line={line} refreshing={query.isFetching}
          refresh={async () => (await query.refetch()).isSuccess} />}
  </>
}

function ReductionForm({ view, line, refreshing, refresh }: {
  view: JobReadinessDto; line: JobMaterialReadinessDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { account, scope } = useVerifiedStaff()
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm<Fields>({ defaultValues: { quantity: "", scopeReference: "", reason: "", confirmed: false } })
  const fields = form.formState.errors
  const [review, setReview] = useState<CreateJobReductionRequest>()
  const [problem, setProblem] = useState<string>()
  const [needsRefresh, setNeedsRefresh] = useState(false)
  const [attempted, setAttempted] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const { material, approvedQuantity, outstandingReserved, effectiveNetIssued } = line
  const unit = material.unitSymbol
  const netIssued = quantityMillionths(effectiveNetIssued)
  const committed = netIssued + quantityMillionths(outstandingReserved)
  const canRelease = meetsRequirement(account, jobAccess.release)
  const [page, setPage] = useState(1)
  const [allocations, setAllocations] = useState<Record<string, { row: JobReservationDto; text: string }>>({})
  const quantity = useWatch({ control: form.control, name: "quantity" })
  const latestAmount = requiredQuantity(quantity, material.quantityPrecision, false).value
  const plannedRelease = latestAmount !== null ? committed - quantityMillionths(latestAmount) : 0n
  const chooseReleases = canRelease && plannedRelease > 0n && latestAmount !== null
    && quantityMillionths(latestAmount) >= netIssued && view.status === "active"
  const holds = useQuery({ ...jobReservations(scope, view.jobId, {
    page, pageSize: 10, requirementId: line.requirementId, onlyOutstanding: "true", direction: "asc", sort: "createdAt",
  }), enabled: chooseReleases })
  const blocked = view.status !== "active" || !view.currentApprovedRevision || !view.reviewToken || !line.requirementVersion
    || approvedQuantity === null ? "Only a current approved requirement on an active job can be reduced."
    : quantityMillionths(line.effectivePostIssueWaste) > 0n ? "Recorded waste requires settlement before a reduction."
    : line.executedOverrun ? "This requirement has issued overrun material and cannot be reduced."
    : (canRelease ? netIssued : committed) >= quantityMillionths(approvedQuantity)
      ? "There is no reducible quantity that covers the current commitments."
    : undefined
  const changed = !!review && (!!blocked || review.expectedJobVersion !== view.jobVersion
    || review.expectedApprovedRevision !== view.currentApprovedRevision
    || review.expectedRequirementVersion !== line.requirementVersion || review.reviewToken !== view.reviewToken)

  function prepare(values: Fields) {
    if (blocked || needsRefresh || refreshing || locked) return
    setProblem(undefined)
    const quantity = requiredQuantity(values.quantity, material.quantityPrecision, false)
    if (quantity.value === null) return form.setError("quantity", { message: quantity.error }, { shouldFocus: true })
    const amount = quantityMillionths(quantity.value)
    if (amount >= quantityMillionths(approvedQuantity!))
      return form.setError("quantity", { message: "Enter less than the approved quantity." }, { shouldFocus: true })
    if (amount < netIssued || (!canRelease && amount < committed))
      return form.setError("quantity", { message: canRelease ? "The new quantity must cover all net issues."
        : "The new quantity must cover net issues and outstanding reservations." }, { shouldFocus: true })
    const releasePlan: ReductionReservationReleaseDto[] = []
    if (amount < committed) {
      let total = 0n
      for (const { row, text } of Object.values(allocations)) {
        if (!text.trim()) continue
        const release = requiredQuantity(text, material.quantityPrecision, false)
        if (release.value === null || quantityMillionths(release.value) > quantityMillionths(row.remainingQuantity)) {
          setProblem("Enter a positive exact release within the reservation's remaining quantity.")
          return
        }
        releasePlan.push({ reservationId: row.id, expectedReservationVersion: row.version, quantity: release.value })
        total += quantityMillionths(release.value)
      }
      if (total !== committed - amount || releasePlan.length > 100) {
        setProblem("Select up to 100 named reservation releases that add up to the exact required quantity.")
        return
      }
    }
    const scopeReference = values.scopeReference.trim()
    if (!/[\p{L}\p{Nd}]/u.test(scopeReference) || /\p{Cc}/u.test(values.scopeReference))
      return form.setError("scopeReference", { message: "Enter a single-line scope or drawing reference." }, { shouldFocus: true })
    if (!validReason(values.reason))
      return form.setError("reason", { message: "Enter a meaningful request reason." }, { shouldFocus: true })
    if (!values.confirmed)
      return form.setError("confirmed", { message: "Confirm the documented change in scope." }, { shouldFocus: true })
    const parsed = zCreateJobRequirementReductionBody.safeParse({
      requirementId: line.requirementId, expectedJobVersion: view.jobVersion,
      expectedApprovedRevision: view.currentApprovedRevision, expectedRequirementVersion: line.requirementVersion,
      reviewToken: view.reviewToken, proposedApprovedQuantity: quantity.value, reason: values.reason.trim(),
      scopeReference, confirmScopeRevision: values.confirmed, releasePlan: releasePlan.length > 0 ? releasePlan : undefined,
    })
    if (parsed.success) setReview(parsed.data)
    else setProblem("Check the reviewed requirement and evidence fields.")
  }

  async function submit() {
    if (!review || changed || locked || needsRefresh || refreshing) return
    setReview(undefined)
    const result = await operation.submit(requestReduction(view.jobId, review))
    if (result.status === "committed" || result.status === "replayed") {
      void navigate(jobReductionPath(result.data.jobId, result.data.id))
    } else if (result.status === "unresolved") {
      setAttempted(true)
    } else if (result.status === "rejected") {
      setProblem(reductionError(result.error))
      if (result.error instanceof ApiError && result.error.status === 409) setNeedsRefresh(true)
    }
  }

  async function refreshReview() {
    setAllocations({})
    if (chooseReleases) await holds.refetch()
    if (await refresh()) {
      setNeedsRefresh(false)
      setProblem(undefined)
    }
  }

  if (attempted) return <Alert>
    <AlertTitle>Review the operation status</AlertTitle>
    <AlertDescription>Use the operation panel to check whether the request was recorded.</AlertDescription>
  </Alert>

  return <>
    <JobCard title="Current approved requirement" detail={view.currentApprovedRevision ? `BOM revision ${view.currentApprovedRevision}` : undefined}
      actions={<Button type="button" variant="outline" disabled={refreshing || locked} onClick={() => void refreshReview()}>Refresh requirement</Button>}>
      <MaterialName material={material} />
      <dl className="grid gap-4 text-sm sm:grid-cols-3">
        <EvidenceItem name="Approved quantity"><Quantity value={approvedQuantity} unit={unit} /></EvidenceItem>
        <EvidenceItem name="Net issued"><Quantity value={effectiveNetIssued} unit={unit} /></EvidenceItem>
        <EvidenceItem name="Outstanding reserved"><Quantity value={outstandingReserved} unit={unit} /></EvidenceItem>
      </dl>
      {quantityMillionths(outstandingReserved) > 0n && <RecordLink to={jobReservationsPath(view.jobId)}>View job reservations</RecordLink>}
      {blocked && <Alert><AlertTitle>Reduction unavailable</AlertTitle><AlertDescription>{blocked}</AlertDescription></Alert>}
    </JobCard>
    {problem && <ErrorState title="Reduction request could not be recorded" description={problem} />}
    {!blocked && <JobCard title="Proposed scope change">
      <form className="space-y-4" noValidate onSubmit={(event) => void form.handleSubmit(prepare)(event)}>
        <fieldset className="space-y-4" disabled={locked}>
          <TextField id="reduction-quantity" label={`New approved quantity (${unit})`} inputMode="decimal" required
            error={fields.quantity?.message} {...form.register("quantity")} />
          {chooseReleases && <fieldset className="space-y-3 rounded-md border p-4">
            <legend className="px-1 text-sm font-medium">Reservations to release</legend>
            <p className="text-sm">Release exactly <Quantity value={releaseQuantity(plannedRelease)} unit={unit} /> from this requirement.</p>
            {holds.isPending && <LoadingState label="Loading unused reservations..." />}
            {holds.isError && <ReadFailure error={holds.error} retry={() => void holds.refetch()} />}
            {holds.data?.reservations.items.map((row, index) => <div className="grid gap-2 border-b pb-2 sm:grid-cols-2" key={row.id}>
              <p className="text-sm"><Timestamp value={row.createdAt} /> · Remaining <Quantity value={row.remainingQuantity} unit={unit} /></p>
              <TextField id={`release-${row.id}`} label={`Release from reservation ${(page - 1) * 10 + index + 1}`} inputMode="decimal"
                value={allocations[row.id]?.text ?? ""}
                onChange={(event) => {
                  const text = event.target.value
                  setAllocations((current) => ({ ...current, [row.id]: { row, text } }))
                }} />
            </div>)}
            {holds.data && holds.data.reservations.totalCount > 10 && <div className="flex items-center gap-2">
              <Button type="button" variant="outline" size="sm" disabled={page === 1 || holds.isFetching}
                onClick={() => setPage(page - 1)}>Previous reservations</Button>
              <Button type="button" variant="outline" size="sm" disabled={page * 10 >= holds.data.reservations.totalCount || holds.isFetching}
                onClick={() => setPage(page + 1)}>Next reservations</Button>
            </div>}
          </fieldset>}
          <TextField id="reduction-scope" label="Revised scope or drawing reference" required maxLength={128}
            error={fields.scopeReference?.message} {...form.register("scopeReference")} />
          <NotesField id="reduction-reason" label="Request reason" required maxLength={1000}
            error={fields.reason?.message} {...form.register("reason")} />
          <div className="space-y-1">
            <label className="flex items-start gap-2 text-sm">
              <input type="checkbox" className="mt-0.5 size-4 accent-primary" aria-invalid={!!fields.confirmed}
                aria-describedby={fields.confirmed ? "reduction-confirmed-error" : undefined} {...form.register("confirmed")} />
              I confirm the documented change in scope.
            </label>
            {fields.confirmed && <p id="reduction-confirmed-error" role="alert" className="text-sm text-destructive">{fields.confirmed.message}</p>}
          </div>
        </fieldset>
        <Button type="submit" ref={trigger} disabled={locked || refreshing || needsRefresh}>Review reduction request</Button>
      </form>
    </JobCard>}
    <Confirmation open={!!review} title="Submit requirement reduction?" description="An independent Director decides this request."
      action="Submit request" trigger={trigger} blocked={changed || locked || refreshing || needsRefresh}
      onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {changed ? <p role="alert">The approved requirement changed. Close this review and check the current quantities.</p>
        : review && <dl className="grid gap-3 text-sm sm:grid-cols-2">
          <EvidenceItem name="New approved quantity"><Quantity value={review.proposedApprovedQuantity} unit={unit} /></EvidenceItem>
          {review.releasePlan?.map((row, index) => <EvidenceItem name={`Unused reservation release ${index + 1}`} key={row.reservationId}>
            <Quantity value={row.quantity} unit={unit} />
            {allocations[row.reservationId] && <> from allocation on <Timestamp value={allocations[row.reservationId].row.createdAt} /></>}
          </EvidenceItem>)}
          <EvidenceItem name="Scope evidence">{review.scopeReference}</EvidenceItem>
          <EvidenceItem name="Reason">{review.reason}</EvidenceItem>
        </dl>}
    </Confirmation>
  </>
}
