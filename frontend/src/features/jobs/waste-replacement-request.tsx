import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { useNavigate, useParams } from "react-router"
import { z } from "zod"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { quantityMillionths, requiredQuantity } from "@/features/materials/quantity"
import { Confirmation, EvidenceItem, validReason } from "@/features/reconciliation/evidence"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { CreateWasteReplacementDto, JobMaterialDto, WasteReplacementSourceDto } from "@/lib/api/generated/types.gen"
import { zCreateJobWasteReplacementBody } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobRevisionPath, wasteReplacementPath } from "@/lib/navigation/job-paths"
import { jobRevision } from "./api"
import { BackToJobs, JobCard, MaterialName, Quantity } from "./job-values"
import { replacementError, replacementProblem, requestReplacement, wasteReplacementSource } from "./waste-replacement-api"

export function WasteReplacementRequestPage() {
  const { scope } = useVerifiedStaff()
  const { jobId, wasteId } = useParams()
  const id = z.uuid().safeParse(wasteId).data
  const query = useQuery({ ...wasteReplacementSource(scope, jobId!, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Request waste replacement" actions={<BackToJobs jobId={jobId} />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading approved waste and current stock..." />
      : <ReplacementSource key={id} source={query.data} refreshing={query.isFetching}
          refresh={async () => (await query.refetch()).isSuccess} />}
  </>
}

function ReplacementSource({ source, refreshing, refresh }: {
  source: WasteReplacementSourceDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { scope } = useVerifiedStaff()
  const snapshot = useQuery(jobRevision(scope, source.jobId, source.approvedRevision))
  if (snapshot.isPending) return <LoadingState label="Loading approved requirement..." />
  if (snapshot.isError) return <ReadFailure error={snapshot.error} retry={() => void snapshot.refetch()} />
  const line = snapshot.data.lines.find((row) => row.id === source.requirementId && row.material.baseUnitId === source.baseUnitId)
  return line ? <ReplacementForm source={source} material={line.material} refreshing={refreshing} refresh={refresh} />
    : <ReadFailure error={null} />
}

function ReplacementForm({ source, material, refreshing, refresh }: {
  source: WasteReplacementSourceDto; material: JobMaterialDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm({ defaultValues: { quantity: "", reason: "" } })
  const fields = form.formState.errors
  const [review, setReview] = useState<CreateWasteReplacementDto>()
  const [problem, setProblem] = useState<string>()
  const [needsRefresh, setNeedsRefresh] = useState(false)
  const [attempted, setAttempted] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const unit = material.unitSymbol
  const [unused, usable, stock] = [source.unusedWasteQuantity, source.remainingUsableDemand, source.available].map(quantityMillionths)
  const disabled = locked || refreshing || needsRefresh
  const changed = !!review && (!source.eligible || source.basisToken !== review.expectedBasisToken)
  const limits = [
    ["Approved waste", source.wasteQuantity], ["Unused waste quantity", source.unusedWasteQuantity],
    ["Remaining usable demand", source.remainingUsableDemand], ["Available stock", source.available],
  ] as const

  function prepare(values: { quantity: string; reason: string }) {
    if (disabled || !source.eligible) return
    setProblem(undefined)
    const parsed = requiredQuantity(values.quantity, Number(source.precision), false)
    if (parsed.value === null) return form.setError("quantity", { message: parsed.error }, { shouldFocus: true })
    const amount = quantityMillionths(parsed.value)
    const limit = amount > unused || amount > usable ? "job.replacementCapacity" : amount > stock ? "stock.insufficientAvailable" : undefined
    if (limit) return form.setError("quantity", { message: replacementProblem(limit) }, { shouldFocus: true })
    if (!validReason(values.reason))
      return form.setError("reason", { message: "Enter a meaningful replacement reason." }, { shouldFocus: true })
    const body = zCreateJobWasteReplacementBody.safeParse({
      wasteId: source.wasteId, quantity: parsed.value, expectedBasisToken: source.basisToken, reason: values.reason.trim(),
    })
    if (body.success) setReview(body.data)
    else setProblem("Check the replacement quantity and reviewed source.")
  }

  async function submit() {
    if (!review || disabled || changed) return
    setReview(undefined)
    const result = await operation.submit(requestReplacement(source.jobId, review))
    if (result.status === "committed" || result.status === "replayed") {
      void navigate(wasteReplacementPath(result.data.jobId, result.data.id))
    } else if (result.status === "unresolved") {
      setAttempted(true)
    } else if (result.status === "rejected") {
      setProblem(replacementError(result.error))
      if (result.error instanceof ApiError && result.error.status === 409) setNeedsRefresh(true)
    }
  }

  async function refreshSource() {
    if (await refresh()) {
      setNeedsRefresh(false)
      setProblem(undefined)
    }
  }

  if (attempted) return <Alert>
    <AlertTitle>Review the operation status</AlertTitle>
    <AlertDescription>Use the operation panel to check whether the replacement request was recorded.</AlertDescription>
  </Alert>

  const blocker = unused <= 0n ? "The approved waste has no unused replacement quantity."
    : usable <= 0n ? "The requirement has no remaining usable demand."
    : stock <= 0n ? "There is no available stock to issue."
    : replacementProblem("job.replacementUnavailable")

  return <>
    <JobCard title="Approved waste and current stock"
      actions={<Button variant="outline" type="button" disabled={locked || refreshing} onClick={() => void refreshSource()}>Refresh source</Button>}>
      <MaterialName material={material} />
      <dl className="grid gap-4 text-sm sm:grid-cols-2 lg:grid-cols-4">
        {limits.map(([label, value]) => <EvidenceItem key={label} name={label}><Quantity value={value} unit={unit} /></EvidenceItem>)}
      </dl>
      <RecordLink to={jobRevisionPath(source.jobId, source.approvedRevision)}>Approved BOM revision {source.approvedRevision}</RecordLink>
      {!source.eligible && <Alert><AlertTitle>Replacement unavailable</AlertTitle><AlertDescription>{blocker}</AlertDescription></Alert>}
    </JobCard>
    {problem && <ErrorState title="Replacement request could not be recorded" description={problem} />}
    {source.eligible && <JobCard title="Requested replacement">
      <form className="space-y-4" noValidate onSubmit={(event) => void form.handleSubmit(prepare)(event)}>
        <fieldset className="space-y-4" disabled={locked}>
          <TextField id="replacement-quantity" label={`Replacement quantity (${unit})`} inputMode="decimal" required
            error={fields.quantity?.message} {...form.register("quantity")} />
          <NotesField id="replacement-reason" label="Replacement reason" required maxLength={1000}
            error={fields.reason?.message} {...form.register("reason")} />
        </fieldset>
        <Button ref={trigger} type="submit" disabled={disabled}>Review replacement request</Button>
      </form>
    </JobCard>}
    <Confirmation open={!!review} title="Submit waste replacement?" description="An independent Director decides the exact replacement issue."
      action="Submit request" trigger={trigger} blocked={changed || disabled}
      onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {changed ? <p role="alert">The reviewed source changed. Close this review and check the current quantities.</p>
        : review && <dl className="grid gap-3 text-sm sm:grid-cols-2">
          <EvidenceItem name="Replacement quantity"><Quantity value={review.quantity} unit={unit} /></EvidenceItem>
          <EvidenceItem name="Reason">{review.reason}</EvidenceItem>
        </dl>}
    </Confirmation>
  </>
}