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
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { quantityMillionths, requiredQuantity } from "@/features/materials/quantity"
import { movementQuery } from "@/features/stock/api"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { ReceiptCorrectionCreateDto, ReceiptCorrectionTargetDto, StockMovementDto } from "@/lib/api/generated/types.gen"
import { zCreateCorrectionRequestBody } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath, postingPath } from "@/lib/navigation/inventory-paths"
import { receiptCorrectionPath, receiptCorrectionsPath } from "@/lib/navigation/reconciliation-paths"
import { BackLink, Confirmation, EvidenceItem, recordedQuantity, validReason } from "./evidence"
import { receiptCorrectionError, receiptCorrectionProblem, receiptCorrectionTargetQuery, requestReceiptCorrection } from "./receipt-correction-api"

type Fields = { quantity: string; delivery: string; reconciliation: string; reason: string }

export function ReceiptCorrectionRequestPage() {
  const { scope } = useVerifiedStaff()
  const id = z.uuid().safeParse(useParams().movementId).data
  const target = useQuery({ ...receiptCorrectionTargetQuery(scope, id ?? "unselected"), enabled: !!id })
  const movement = useQuery({ ...movementQuery(scope, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="New receipt correction" actions={<BackLink to={id ? movementPath(id) : receiptCorrectionsPath}>Back to receipt</BackLink>} />
    {!id || target.isError || movement.isError ? <ReadFailure error={target.error ?? movement.error}
      retry={id ? () => { void target.refetch(); void movement.refetch() } : undefined} />
      : target.isPending || movement.isPending ? <LoadingState label="Checking original receipt..." />
      : <CorrectionForm key={id} source={target.data} movement={movement.data} refreshing={target.isFetching}
        refresh={async () => (await target.refetch()).isSuccess} />}
  </>
}

function CorrectionForm({ source, movement, refreshing, refresh }: {
  source: ReceiptCorrectionTargetDto; movement: StockMovementDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm<Fields>({ defaultValues: { quantity: "", delivery: "", reconciliation: "", reason: "" } })
  const fields = form.formState.errors
  const trigger = useRef<HTMLButtonElement>(null)
  const [review, setReview] = useState<ReceiptCorrectionCreateDto>()
  const [problem, setProblem] = useState<string>()
  const [attempted, setAttempted] = useState(false)
  const [needsRefresh, setNeedsRefresh] = useState(false)
  const precision = Number(source.precision)
  const remaining = quantityMillionths(source.remainingCorrectionQuantity)
  const available = quantityMillionths(source.available)
  const eligible = source.eligible && remaining > 0n && available > 0n
  const line = review?.lines[0]
  const changed = !!line && (!eligible || line.expectedTargetToken !== source.targetToken
    || line.expectedStockVersion !== source.stockVersion || line.expectedPhysicalVersion !== source.physicalVersion)
  const blocked = locked || refreshing || needsRefresh
  const amount = (value: string) => `${recordedQuantity(value, precision)} ${movement.unit}`

  function prepare(values: Fields) {
    if (!eligible || blocked || attempted) return
    setProblem(undefined)
    const quantity = requiredQuantity(values.quantity, precision, false)
    if (quantity.value === null) return form.setError("quantity", { message: quantity.error }, { shouldFocus: true })
    const units = quantityMillionths(quantity.value)
    const limit = units > remaining ? "correction.sourceCapacity" : units > available ? "stock.insufficientAvailable" : undefined
    if (limit) return form.setError("quantity", { message: receiptCorrectionProblem(limit) }, { shouldFocus: true })
    for (const field of ["delivery", "reconciliation"] as const) {
      if (!/[\p{L}\p{N}]/u.test(values[field]) || /\p{Cc}/u.test(values[field]))
        return form.setError(field, { message: "Enter a valid evidence reference." }, { shouldFocus: true })
    }
    if (!validReason(values.reason))
      return form.setError("reason", { message: "Enter a meaningful request reason." }, { shouldFocus: true })
    const parsed = zCreateCorrectionRequestBody.safeParse({
      reason: values.reason.trim(), evidence: { kind: "delivery", reference: values.delivery.trim() },
      lines: [{ targetMovementId: source.movementId, quantity: quantity.value,
        expectedTargetToken: source.targetToken, expectedStockVersion: source.stockVersion,
        expectedPhysicalVersion: source.physicalVersion, reservationTreatment: "none",
        reconciliationReference: values.reconciliation.trim() }],
    })
    if (parsed.success) setReview(parsed.data)
    else setProblem("Check the evidence references and the original receipt.")
  }

  async function submit() {
    if (!review || blocked || changed || attempted) return
    setReview(undefined)
    const result = await operation.submit(requestReceiptCorrection(review))
    if (result.status === "committed" || result.status === "replayed") {
      void navigate(receiptCorrectionPath(result.data.summary.id))
    } else if (result.status === "unresolved") {
      setAttempted(true)
    } else if (result.status === "rejected") {
      setProblem(receiptCorrectionError(result.error))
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
    <AlertDescription>Check the operation panel to see whether the request was recorded before trying again.</AlertDescription>
  </Alert>

  return <>
    <Card className="max-w-3xl">
      <CardHeader><h2 className="font-semibold">{movement.materialCode} / {movement.materialName}</h2></CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-3">
          <EvidenceItem name="Originally received">{amount(source.receivedQuantity)}</EvidenceItem>
          <EvidenceItem name="Remaining uncorrected">{amount(source.remainingCorrectionQuantity)}</EvidenceItem>
          <EvidenceItem name="Currently available">{amount(source.available)}</EvidenceItem>
        </dl>
        <RecordLink to={postingPath(source.postingId)}>View original posting</RecordLink>
        {!eligible && <Alert>
          <AlertTitle>Receipt unavailable for correction</AlertTitle>
          <AlertDescription>{receiptCorrectionProblem(source.laterDeduction ? "correction.laterDeduction"
            : remaining <= 0n ? "correction.sourceCapacity" : available <= 0n ? "stock.insufficientAvailable" : "control.variantUnavailable")}</AlertDescription>
        </Alert>}
      </CardContent>
    </Card>
    {problem && <ErrorState title="Correction request could not be recorded" description={problem} />}
    {needsRefresh && <div>
      <Button variant="outline" disabled={refreshing} onClick={() => void refreshSource()}>Refresh receipt evidence</Button>
    </div>}
    {eligible && <Card className="max-w-3xl">
      <CardContent>
        <form className="space-y-4" onSubmit={(event) => void form.handleSubmit(prepare)(event)}>
          <fieldset className="space-y-4" disabled={locked}>
            <TextField id="correction-quantity" label={`Correction quantity (${movement.unit})`} inputMode="decimal" required
              error={fields.quantity?.message} {...form.register("quantity")} />
            <TextField id="correction-delivery" label="Delivery evidence reference" required maxLength={128}
              error={fields.delivery?.message} {...form.register("delivery")} />
            <TextField id="correction-reconciliation" label="Physical reconciliation reference" required maxLength={128}
              error={fields.reconciliation?.message} {...form.register("reconciliation")} />
            <NotesField id="correction-reason" label="Request reason" required maxLength={1000}
              error={fields.reason?.message} {...form.register("reason")} />
          </fieldset>
          <Button type="submit" ref={trigger} disabled={blocked}>Review receipt correction</Button>
        </form>
      </CardContent>
    </Card>}
    <Confirmation open={!!review} title="Submit receipt correction?"
      description="An independent Director reviews the evidence before any stock is deducted."
      action="Submit request" trigger={trigger} blocked={changed || blocked}
      onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {changed ? <p role="alert">The receipt or stock basis changed. Close this review and check the current quantities.</p>
        : review && line && <dl className="grid gap-3 text-sm sm:grid-cols-2">
          <EvidenceItem name="Correction quantity">{amount(line.quantity)}</EvidenceItem>
          <EvidenceItem name="Delivery evidence">{review.evidence.reference}</EvidenceItem>
          <EvidenceItem name="Physical reconciliation">{line.reconciliationReference}</EvidenceItem>
          <EvidenceItem name="Reason">{review.reason}</EvidenceItem>
        </dl>}
    </Confirmation>
  </>
}