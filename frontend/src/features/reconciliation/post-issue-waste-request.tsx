import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { useNavigate, useParams, useSearchParams } from "react-router"
import { z } from "zod"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { mapStockFormErrors } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { quantityMillionths, requiredQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { CreatePostIssueWasteRequest, PostIssueWasteSourceDto } from "@/lib/api/generated/types.gen"
import { zCreatePostIssueWasteRequestBody } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { dispositionsPath } from "@/lib/navigation/inventory-paths"
import { postIssueWastePath, wasteRequestPath } from "@/lib/navigation/reconciliation-paths"
import { BackLink, Confirmation, EvidenceItem, recordedQuantity, validReason } from "./evidence"
import { WasteCapacity, WasteSourceLinks } from "./post-issue-waste-evidence"
import { requestWaste, wasteError, wasteProblem, wasteRequestQuery, wasteSourceQuery } from "./stock-control-api"

type Fields = { quantity: string; verificationNote: string; reason: string; reference: string }

export function PostIssueWasteRequestPage() {
  const id = z.uuid().safeParse(useParams().issueMovementId).data
  const [search] = useSearchParams()
  const predecessor = search.get("supersedes")
  return <>
    <PageHeader title="New post-issue waste request"
      actions={<BackLink to={id ? dispositionsPath(id) : postIssueWastePath}>Back to issue</BackLink>} />
    {id ? <SourceRequest key={`${id}:${predecessor ?? ""}`} id={id} predecessor={predecessor} /> : <ReadFailure error={null} />}
  </>
}

function SourceRequest({ id, predecessor }: { id: string; predecessor: string | null }) {
  const { scope, account } = useVerifiedStaff()
  const previousId = z.uuid().safeParse(predecessor).data
  const previous = useQuery({ ...wasteRequestQuery(scope, previousId ?? "unselected"), enabled: !!previousId })
  const source = useQuery(wasteSourceQuery(scope, id))
  if (source.isError || previous.isError) {
    const retry = () => {
      if (source.isError) void source.refetch()
      if (previous.isError) void previous.refetch()
    }
    return <ReadFailure error={source.error ?? previous.error} retry={retry} />
  }
  if (source.isPending || (previousId && previous.isPending)) return <LoadingState label="Loading original issue..." />
  const prior = previous.data
  if (predecessor && (!previousId || prior?.summary.status !== "rejected"
    || prior.summary.requestedBy.id !== account.userId || prior.reviewedBasis?.issueMovementId !== id)) {
    return <ReadFailure error={null} />
  }
  return <WasteRequestForm source={source.data} predecessor={previousId} refreshing={source.isFetching}
    refresh={() => void source.refetch()} />
}

function WasteRequestForm({ source, predecessor, refreshing, refresh }: {
  source: PostIssueWasteSourceDto; predecessor?: string; refreshing: boolean; refresh: () => void
}) {
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm<Fields>({ defaultValues: { quantity: "", verificationNote: "", reason: "", reference: "" } })
  const fields = form.formState.errors
  const trigger = useRef<HTMLButtonElement>(null)
  const [review, setReview] = useState<CreatePostIssueWasteRequest>()
  const [problem, setProblem] = useState<string>()
  const [attempted, setAttempted] = useState(false)
  const { capacity, material } = source
  const remaining = quantityMillionths(capacity.remainingDispositionCapacity)
  const eligible = source.eligible && remaining > 0n
  const changed = !!review && (!eligible || review.expectedSourceToken !== source.sourceToken
    || review.expectedJobVersion !== source.jobVersion)

  function prepare(values: Fields) {
    if (!eligible || locked || attempted || refreshing) return
    setProblem(undefined)
    const quantity = requiredQuantity(values.quantity, material.unit.precision, false)
    if (quantity.value === null) return form.setError("quantity", { message: quantity.error }, { shouldFocus: true })
    if (quantityMillionths(quantity.value) > remaining) {
      return form.setError("quantity", { message: "Quantity exceeds the original issue's remaining disposition capacity." }, { shouldFocus: true })
    }
    if (!validReason(values.verificationNote))
      return form.setError("verificationNote", { message: "Describe the verified waste." }, { shouldFocus: true })
    if (!validReason(values.reason))
      return form.setError("reason", { message: "Enter a meaningful reason." }, { shouldFocus: true })
    const reference = values.reference.trim()
    if (!reference || /\p{Cc}/u.test(reference))
      return form.setError("reference", { message: "Enter a valid inspection reference." }, { shouldFocus: true })
    const request = zCreatePostIssueWasteRequestBody.safeParse({
      issueMovementId: source.issueMovementId, quantity: quantity.value, expectedSourceToken: source.sourceToken,
      expectedJobVersion: source.jobVersion, verificationNote: values.verificationNote.trim(), reason: values.reason.trim(),
      evidence: { kind: "inspection", reference }, ...(predecessor ? { supersedesRequestId: predecessor } : {}),
    })
    if (!request.success) return setProblem("Check the request fields and original issue details.")
    setReview(request.data)
  }

  async function submit() {
    if (!review || locked || changed || refreshing) return
    setReview(undefined)
    const outcome = await operation.submit(requestWaste(review))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      void navigate(wasteRequestPath(outcome.data.summary.id))
    } else if (outcome.status === "unresolved") {
      setAttempted(true)
    } else if (outcome.status === "rejected") {
      setProblem(wasteError(outcome.error))
      mapStockFormErrors(form, outcome.error, ["quantity", "verificationNote", "reason"])
      if (outcome.error instanceof ApiError && outcome.error.status === 409) refresh()
    }
  }

  if (attempted) return <Alert>
    <AlertTitle>Review the operation status</AlertTitle>
    <AlertDescription>Use the operation panel to check whether the request was recorded before making another request.</AlertDescription>
  </Alert>

  return <>
    <Card className="max-w-3xl">
      <CardHeader><h2 className="font-semibold">{material.code} / {material.name}</h2></CardHeader>
      <CardContent className="space-y-4">
        <WasteCapacity capacity={capacity} material={material} />
        <WasteSourceLinks issueId={source.issueMovementId} job={source.job} />
        {predecessor && <p className="text-sm">This request supersedes an earlier rejected request.</p>}
        {!eligible && <Alert>
          <AlertTitle>Original issue unavailable for a waste request</AlertTitle>
          <AlertDescription>{wasteProblem(source.blocker ?? "stock.dispositionCapacity")}</AlertDescription>
        </Alert>}
      </CardContent>
    </Card>
    {eligible && <Card className="max-w-3xl">
      <CardContent>
        <form onSubmit={(event) => void form.handleSubmit(prepare)(event)} className="space-y-4">
          <fieldset disabled={locked} className="space-y-4">
            <TextField id="waste-quantity" label={`Waste quantity (${material.unit.symbol})`} required inputMode="decimal"
              error={fields.quantity?.message} {...form.register("quantity")} />
            <TextField id="waste-inspection" label="Inspection reference" required maxLength={128}
              error={fields.reference?.message} {...form.register("reference")} />
            <NotesField id="waste-verification" label="Verification note" required maxLength={1000}
              error={fields.verificationNote?.message} {...form.register("verificationNote")} />
            <NotesField id="waste-reason" label="Request reason" required maxLength={1000}
              error={fields.reason?.message} {...form.register("reason")} />
          </fieldset>
          {problem && <ErrorState title="Waste request could not be recorded" description={problem} />}
          <Button type="submit" ref={trigger} disabled={locked || refreshing}>Review waste request</Button>
        </form>
      </CardContent>
    </Card>}
    <Confirmation open={!!review} title="Submit post-issue waste request?"
      description="An independent Director reviews this request against the original job issue."
      action="Submit request" trigger={trigger} blocked={changed || refreshing || locked}
      onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {changed ? <p role="alert">The source changed. Close this review and check the current capacity.</p> : review &&
        <dl className="grid grid-cols-2 gap-3 text-sm">
          <EvidenceItem name="Job">{source.job.reference}</EvidenceItem>
          <EvidenceItem name="Waste quantity">{recordedQuantity(review.quantity, material.unit.precision)} {material.unit.symbol}</EvidenceItem>
          <EvidenceItem name="Inspection reference">{review.evidence.reference}</EvidenceItem>
          <EvidenceItem name="Reason">{review.reason}</EvidenceItem>
        </dl>}
    </Confirmation>
  </>
}
