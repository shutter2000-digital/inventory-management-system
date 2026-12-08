import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { useNavigate, useSearchParams } from "react-router"
import { z } from "zod"
import { FieldControl, NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { mapStockFormErrors } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { quantityMillionths, requiredQuantity } from "@/features/materials/quantity"
import { balanceQuery } from "@/features/stock/api"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { CreateWriteOffRequest, StockBalanceDto } from "@/lib/api/generated/types.gen"
import { zCreateInStockWriteOffRequestBody } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { writeOffPath, writeOffsPath } from "@/lib/navigation/reconciliation-paths"
import { BackLink, Confirmation, EvidenceItem, recordedQuantity, validReason } from "./evidence"
import { requestWriteOff, writeOffError, writeOffQuery } from "./stock-control-api"

type Fields = { quantity: string; inspectionNote: string; reason: string; reference: string }

export function WriteOffRequestPage() {
  const { scope, account } = useVerifiedStaff()
  const [search] = useSearchParams()
  const rawPredecessor = search.get("supersedes")
  const predecessorId = z.uuid().safeParse(rawPredecessor).data
  const predecessor = useQuery({ ...writeOffQuery(scope, predecessorId ?? "unselected"), enabled: !!predecessorId })
  const previous = predecessor.data?.summary
  const eligible = previous?.status === "rejected" && previous.requestedBy.id === account.userId

  return <>
    <PageHeader title="New write-off request" actions={<BackLink to={writeOffsPath}>Stock write-offs</BackLink>} />
    {!rawPredecessor ? <WriteOffForm /> : predecessorId && predecessor.isPending
      ? <LoadingState label="Loading the rejected request..." />
      : eligible && predecessorId && !predecessor.isError ? <WriteOffForm key={predecessorId} predecessorId={predecessorId}
        fixedMaterial={{ id: previous.material.id, label: `${previous.material.code} / ${previous.material.name}` }} />
        : <ReadFailure error={predecessor.error} retry={predecessor.isError ? () => void predecessor.refetch() : undefined} />}
  </>
}

function WriteOffForm({ predecessorId, fixedMaterial }: { predecessorId?: string; fixedMaterial?: { id: string; label: string } }) {
  const { scope } = useVerifiedStaff()
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const [materialId, setMaterialId] = useState(fixedMaterial?.id ?? "")
  const [label, setLabel] = useState(fixedMaterial?.label)
  const [review, setReview] = useState<CreateWriteOffRequest>()
  const [problem, setProblem] = useState<string>()
  const [attempted, setAttempted] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const form = useForm<Fields>({ defaultValues: { quantity: "", inspectionNote: "", reason: "", reference: "" } })
  const stock = useQuery({ ...balanceQuery(scope, materialId), enabled: !!materialId })
  const balance = stock.isSuccess ? stock.data : undefined
  const eligible = !!balance?.active && balance.openingEstablished
  const changed = !!review && (!eligible || review.materialId !== balance.materialId ||
    review.expectedStockVersion !== balance.version || review.expectedPhysicalVersion !== balance.physicalVersion)

  function prepare(values: Fields) {
    if (!balance || !eligible || locked || attempted || stock.isFetching) return
    setProblem(undefined)
    const quantity = requiredQuantity(values.quantity, balance.unit.precision, false)
    if (quantity.value === null) return form.setError("quantity", { message: quantity.error }, { shouldFocus: true })
    if (quantityMillionths(quantity.value) > quantityMillionths(balance.onHand))
      return form.setError("quantity", { message: "Quantity exceeds recorded stock on hand." }, { shouldFocus: true })
    if (!validReason(values.inspectionNote))
      return form.setError("inspectionNote", { message: "Describe the verified damage." }, { shouldFocus: true })
    if (!validReason(values.reason))
      return form.setError("reason", { message: "Enter a meaningful reason." }, { shouldFocus: true })
    const reference = values.reference.trim()
    if (!reference || /\p{Cc}/u.test(reference)) {
      return form.setError("reference", { message: "Enter a valid inspection reference." }, { shouldFocus: true })
    }
    const request = zCreateInStockWriteOffRequestBody.safeParse({
      materialId, quantity: quantity.value, expectedStockVersion: balance.version, expectedPhysicalVersion: balance.physicalVersion,
      inspectionNote: values.inspectionNote.trim(), reason: values.reason.trim(),
      evidence: { kind: "inspection", reference }, ...(predecessorId ? { supersedesRequestId: predecessorId } : {}),
    })
    if (!request.success) return setProblem("Check the request fields and the current stock balance.")
    setReview(request.data)
  }

  async function submit() {
    if (!review || locked || changed || stock.isFetching) return
    setReview(undefined)
    const outcome = await operation.submit(requestWriteOff(review))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      void navigate(writeOffPath(outcome.data.summary.id))
    } else if (outcome.status === "unresolved") {
      setAttempted(true)
    } else if (outcome.status === "rejected") {
      setProblem(writeOffError(outcome.error))
      mapStockFormErrors(form, outcome.error, ["quantity", "inspectionNote", "reason"])
      if (outcome.error instanceof ApiError && outcome.error.status === 409) void stock.refetch()
    }
  }

  const fields = form.formState.errors
  if (attempted) return <Alert>
    <AlertTitle>Review the operation status</AlertTitle>
    <AlertDescription>Use the operation panel to check whether the request was recorded before making another request.</AlertDescription>
  </Alert>
  return <>
    <Card className="max-w-3xl">
      <CardContent>
        <form onSubmit={(event) => void form.handleSubmit(prepare)(event)} className="space-y-4">
          {predecessorId && <p className="text-sm">This request supersedes an earlier rejected request.</p>}
          <fieldset disabled={locked} className="space-y-4">
            {fixedMaterial ? <p className="font-medium">{fixedMaterial.label}</p> : <FieldControl label="Material" id="write-off-material">
              <OptionPicker kind="materials" id="write-off-material" label="Material" value={materialId} selectedLabel={label}
                openingStatus="established" onSelect={(option) => {
                  setMaterialId(option?.id ?? "")
                  setLabel(option ? `${option.code} / ${option.name}` : undefined)
                  setProblem(undefined)
                  form.resetField("quantity")
                }} />
            </FieldControl>}
            {materialId && stock.isPending && <LoadingState label="Loading stock..." />}
            {stock.isError && <ReadFailure error={stock.error} retry={() => void stock.refetch()} />}
            {balance && (eligible ? <StockSnapshot balance={balance} /> : <Alert>
              <AlertTitle>Material unavailable for write-off</AlertTitle>
              <AlertDescription>Choose an active material with verified opening stock.</AlertDescription>
            </Alert>)}
            <TextField id="write-off-quantity" label={balance ? `Damaged quantity (${balance.unit.symbol})` : "Damaged quantity"}
              required inputMode="decimal" error={fields.quantity?.message} {...form.register("quantity")} />
            <TextField id="write-off-reference" label="Inspection reference" required maxLength={128}
              error={fields.reference?.message} {...form.register("reference")} />
            <NotesField id="write-off-inspection" label="Inspection note" required maxLength={1000}
              error={fields.inspectionNote?.message} {...form.register("inspectionNote")} />
            <NotesField id="write-off-reason" label="Request reason" required maxLength={1000}
              error={fields.reason?.message} {...form.register("reason")} />
          </fieldset>
          {problem && <ErrorState title="Write-off request could not be recorded" description={problem} />}
          <Button type="submit" ref={trigger} disabled={!eligible || stock.isFetching || locked}>Review write-off request</Button>
        </form>
      </CardContent>
    </Card>
    <Confirmation open={!!review} title="Submit write-off request?"
      description="An independent Director reviews this inspection before any stock deduction."
      action="Submit request" trigger={trigger} blocked={changed || locked || stock.isFetching}
      onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {changed ? <p role="alert">The stock position changed. Close this review and check the new balance.</p> : review && balance &&
        <dl className="grid grid-cols-2 gap-3 text-sm">
          <EvidenceItem name="Material">{balance.code} / {balance.name}</EvidenceItem>
          <EvidenceItem name="Damaged quantity">{recordedQuantity(review.quantity, balance.unit.precision)} {balance.unit.symbol}</EvidenceItem>
          <EvidenceItem name="Inspection reference">{review.evidence.reference}</EvidenceItem>
          <EvidenceItem name="Reason">{review.reason}</EvidenceItem>
        </dl>}
    </Confirmation>
  </>
}

function StockSnapshot({ balance }: { balance: StockBalanceDto }) {
  return <dl className="grid grid-cols-3 gap-3 text-sm">
    <EvidenceItem name="On hand">{recordedQuantity(balance.onHand, balance.unit.precision)} {balance.unit.symbol}</EvidenceItem>
    <EvidenceItem name="Reserved">{recordedQuantity(balance.reserved, balance.unit.precision)} {balance.unit.symbol}</EvidenceItem>
    <EvidenceItem name="Available">{recordedQuantity(balance.available, balance.unit.precision)} {balance.unit.symbol}</EvidenceItem>
  </dl>
}
