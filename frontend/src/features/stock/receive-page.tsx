import { useEffect, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { ArrowLeft, CheckCircle2 } from "lucide-react"
import { useFieldArray, useForm, useWatch, type Path } from "react-hook-form"
import { Link } from "react-router"
import { FieldControl, NotesField, TextField, fieldDescription } from "@/components/inventory/field-control"
import { CopyOperationReference } from "@/components/inventory/copy-operation-reference"
import { ListFilter } from "@/components/inventory/list-table"
import { MaterialLines, type MaterialLineInput } from "@/components/inventory/material-lines"
import { Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { mapStockFormErrors, stockWriteError, supportedPayload } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { requiredQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import type { OperationReference, OperationResultDto, ReceiptRequest, SupplierDto } from "@/lib/api/generated/types.gen"
import { zPostStockReceiptBody, zPostStockReceiptResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { hasPermission, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancesPath, movementPath, postingPath } from "@/lib/navigation/inventory-paths"
import { postingQuery, receiptAction, receiptCommand } from "./api"
import { BalanceSnapshot } from "./balance-values"

type SupplierChoice = Pick<SupplierDto, "id" | "name" | "code">
type ReceiptDraft = {
  supplierMode: "linked" | "exception"
  supplier: SupplierChoice | null
  deliveryReference: string
  notes: string
  lines: MaterialLineInput[]
}
type Review = { body: ReceiptRequest; lines: MaterialLineInput[]; supplier: SupplierChoice | null }
const emptyLine = (): MaterialLineInput => ({ material: null, quantity: "" })

export function ReceivePage() {
  const { account } = useVerifiedStaff()
  const canSelectSupplier = hasPermission(account, p.suppliersRead)
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm<ReceiptDraft>({
    defaultValues: { supplierMode: canSelectSupplier ? "linked" : "exception", supplier: null,
      deliveryReference: "", notes: "", lines: [emptyLine()] },
  })
  const { fields, append, remove } = useFieldArray({ control: form.control, name: "lines" })
  const [lines, supplier, supplierMode] = useWatch({ control: form.control, name: ["lines", "supplier", "supplierMode"] })
  const [review, setReview] = useState<Review>()
  const [problem, setProblem] = useState<string>()
  const feedback = useRef<HTMLDivElement>(null)
  const errors = form.formState.errors
  const state = operation.state
  const completed = state.phase !== "idle" && state.action === receiptAction
    && (state.phase === "committed" || state.phase === "replayed" || state.phase === "recovered") ? state : undefined
  const result = completed?.result ? zPostStockReceiptResponse.safeParse(completed.result).data : undefined

  useEffect(() => { if (problem) feedback.current?.focus() }, [problem])

  function prepare(values: ReceiptDraft) {
    if (locked) return
    form.clearErrors()
    setProblem(undefined)
    let invalid = false
    function issue(field: Path<ReceiptDraft>, message: string) {
      form.setError(field, { type: "validation", message }, { shouldFocus: !invalid })
      invalid = true
    }

    const deliveryReference = values.deliveryReference.trim().normalize("NFC")
    if (!deliveryReference || deliveryReference.length > 128 || [...deliveryReference].some((character) => {
      const code = character.codePointAt(0)!
      return code <= 31 || (code >= 127 && code <= 159)
    })) issue("deliveryReference", "Enter a single-line delivery reference of up to 128 characters.")
    const linked = values.supplierMode === "linked"
    if (linked && (!canSelectSupplier || !values.supplier)) issue("supplier", "Select an active supplier.")
    const notes = values.notes.trim()
    if (!linked && !notes) issue("notes", "Explain why a supplier is unavailable or does not apply.")
    if (notes.length > 1000) issue("notes", "Use up to 1,000 characters.")
    const requestLines = values.lines.flatMap((line, index) => {
      if (!line.material) { issue(`lines.${index}.material`, "Select a material with approved opening."); return [] }
      const quantity = requiredQuantity(line.quantity, line.material.precision ?? 6, false)
      if (quantity.error) issue(`lines.${index}.quantity`, quantity.error)
      return quantity.value ? [{ materialId: line.material.id, quantity: quantity.value }] : []
    })
    if (invalid) {
      setProblem("Review the highlighted fields before posting.")
      return
    }
    const payload = zPostStockReceiptBody.safeParse({
      deliveryReference, lines: requestLines, ...(linked ? { supplierId: values.supplier?.id, notes: notes || null } : { notes }),
    })
    if (!payload.success || !supportedPayload(payload.data)) {
      setProblem("Use one to 100 valid lines and keep the request under 128 KiB.")
      return
    }
    setReview({ body: payload.data, lines: values.lines, supplier: linked ? values.supplier : null })
  }

  async function post() {
    if (!review || locked) return
    const outcome = await operation.submit(receiptCommand(review.body))
    if (outcome.status === "rejected") {
      setReview(undefined)
      setProblem(stockWriteError(outcome.error))
      const lineFields = review.lines.flatMap((_, index): Path<ReceiptDraft>[] => [`lines.${index}.material`, `lines.${index}.quantity`])
      mapStockFormErrors(form, outcome.error, ["deliveryReference", "supplier", "notes", ...lineFields])
    }
  }

  function startAnother() {
    operation.dismiss()
    form.reset()
    setReview(undefined)
    setProblem(undefined)
  }

  return <>
    <PageHeader title={completed ? "Receipt committed" : review ? "Review receipt" : "Receive stock"} scrollToHeading
      description={completed ? "The inventory transaction is recorded." : review
        ? "Confirm the received delivery and quantities before posting." : "Record a delivery that you have physically received and checked."}
      actions={<Button variant="outline" asChild><Link to={balancesPath}><ArrowLeft aria-hidden="true" />Stock balances</Link></Button>} />
    {completed ? <ReceiptResult operationId={completed.id} result={result} references={completed.references ?? []}
      replayed={completed.phase === "replayed"} onAnother={startAnother} />
      : review ? <ReceiptReview review={review} disabled={locked} submitting={state.phase === "submitting"}
        onEdit={() => setReview(undefined)} onPost={() => void post()} />
        : <form className="min-w-0 space-y-5" noValidate onSubmit={form.handleSubmit(prepare)} aria-busy={state.phase === "submitting"}
          onChange={() => { if (problem === "Review the highlighted fields before posting.") setProblem(undefined) }}>
          {problem && <div tabIndex={-1} ref={feedback} role="alert">
            <ErrorState title="Receipt needs attention" description={problem} />
          </div>}
          <fieldset disabled={locked} className="min-w-0 space-y-5">
            <Card>
              <CardHeader><h2 className="font-semibold">Delivery evidence</h2></CardHeader>
              <CardContent className="grid min-w-0 grid-cols-1 gap-4 md:grid-cols-2 xl:grid-cols-3">
                {canSelectSupplier ? <ListFilter label="Supplier arrangement" value={supplierMode} choices={[
                  ["linked", "Link an active supplier"], ["exception", "Supplier unavailable or not applicable"],
                ]} onChange={(value) => {
                  form.setValue("supplierMode", value === "exception" ? "exception" : "linked")
                  form.clearErrors(["supplier", "notes"])
                }} /> : <p className="text-sm text-muted-foreground">
                  Your account cannot select suppliers. Use this form only when the delivery genuinely has no applicable supplier.
                </p>}
                {supplierMode === "linked" && canSelectSupplier && <FieldControl id="receipt-supplier" label="Supplier" required error={errors.supplier?.message}>
                  <OptionPicker kind="suppliers" id="receipt-supplier" label="Supplier" value={supplier?.id ?? ""}
                    selectedLabel={supplier ? `${supplier.code} · ${supplier.name}` : undefined}
                    invalid={!!errors.supplier} describedBy={fieldDescription("receipt-supplier", undefined, errors.supplier?.message)}
                    disabled={locked}
                    onSelect={(record) => {
                      form.setValue("supplier", record ? { id: record.id, code: record.code, name: record.name } : null)
                      form.clearErrors("supplier")
                    }} />
                </FieldControl>}
                <TextField id="delivery-reference" label="Delivery reference" required maxLength={128}
                  error={errors.deliveryReference?.message} {...form.register("deliveryReference")} />
                <div className="md:col-span-2 xl:col-span-3">
                  <NotesField id="receipt-notes" label={supplierMode === "exception" ? "Supplier exception explanation" : "Notes"}
                    required={supplierMode === "exception"} maxLength={1000} error={errors.notes?.message}
                    description={supplierMode === "exception" ? "Record why there is no supplier for this delivery." : undefined}
                    {...form.register("notes")} />
                </div>
              </CardContent>
            </Card>
            <MaterialLines rows={fields.map((field, index) => ({
              key: field.id, line: lines[index] ?? field, quantity: {
                ...form.register(`lines.${index}.quantity`), error: errors.lines?.[index]?.quantity?.message,
              },
              materialError: errors.lines?.[index]?.material?.message,
              onMaterial: (material) => {
                form.setValue(`lines.${index}.material`, material)
                form.clearErrors([`lines.${index}.material`, `lines.${index}.quantity`])
              },
            }))} disabled={locked} onAdd={() => append(emptyLine())} onRemove={remove} />
            <div className="flex flex-wrap items-center justify-between gap-3 border-t pt-4">
              <p className="text-sm text-muted-foreground">Receipts use the current Colombo business date at posting.</p>
              <Button type="submit">Review receipt</Button>
            </div>
          </fieldset>
        </form>}
  </>
}

function ReceiptReview({ review, disabled, submitting, onEdit, onPost }: {
  review: Review; disabled: boolean; submitting: boolean; onEdit: () => void; onPost: () => void
}) {
  return <>
    <Card>
      <CardHeader><h2 className="font-semibold">Delivery summary</h2></CardHeader>
      <CardContent>
        <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-3 [&_dd]:wrap-break-word [&_dt]:text-muted-foreground">
          <div><dt>Supplier</dt><dd>{review.supplier ? `${review.supplier.code} · ${review.supplier.name}` : "Supplier-less receipt"}</dd></div>
          <div><dt>Delivery reference</dt><dd>{review.body.deliveryReference}</dd></div>
          <div><dt>Business date</dt><dd>Current Colombo date at posting</dd></div>
          {review.body.notes && <div className="sm:col-span-2 xl:col-span-3">
            <dt>{review.supplier ? "Notes" : "Supplier exception explanation"}</dt><dd className="whitespace-pre-wrap">{review.body.notes}</dd>
          </div>}
        </dl>
      </CardContent>
    </Card>
    <Card className="min-w-0 gap-2">
      <CardHeader><h2 className="font-semibold">Received quantities</h2></CardHeader>
      <CardContent className="min-w-0 px-0">
        <Table aria-label="Receipt review lines" className="min-w-80"
          containerProps={{ tabIndex: 0, role: "region", "aria-label": "Receipt review scroll area" }}>
          <TableHeader><TableRow><TableHead scope="col" className="pl-4">Line</TableHead>
            <TableHead scope="col">Material</TableHead><TableHead scope="col">Unit</TableHead>
            <TableHead scope="col" className="pr-4 text-right">Quantity</TableHead></TableRow></TableHeader>
          <TableBody>{review.lines.map((line, index) => <TableRow key={index}>
            <TableCell className="pl-4 tabular-nums">{index + 1}</TableCell>
            <TableCell className="whitespace-normal wrap-break-word">
              <div className="font-medium">{line.material?.name}</div>
              <div className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">{line.material?.code}
                {review.lines.some((other, position) => position !== index && other.material?.id === line.material?.id)
                  && <Badge variant="outline">Repeated material</Badge>}
              </div>
            </TableCell>
            <TableCell className="whitespace-normal">{line.material?.unit}</TableCell>
            <TableCell className="pr-4 text-right font-medium tabular-nums">{review.body.lines[index].quantity}</TableCell>
          </TableRow>)}</TableBody>
        </Table>
      </CardContent>
    </Card>
    <Alert>
      <AlertTitle>Confirm the physical delivery</AlertTitle>
      <AlertDescription>Posting confirms you received and verified every line. Committed receipt history is read-only.</AlertDescription>
    </Alert>
    <div className="flex flex-wrap justify-end gap-2">
      <Button variant="outline" disabled={disabled} onClick={onEdit}>Back to edit</Button>
      <Button disabled={disabled} onClick={onPost}>{submitting ? "Posting receipt…" : "Post receipt"}</Button>
    </div>
  </>
}

function ReceiptResult({ operationId, result, references, replayed, onAnother }: {
  operationId: string; result?: OperationResultDto; references: OperationReference[]; replayed: boolean; onAnother: () => void
}) {
  const { scope } = useVerifiedStaff()
  const postingId = result?.postingId ?? references.find((reference) => reference.type === "stock_posting")?.id
  const movements = result?.movementIds ?? references.filter((reference) => reference.type === "stock_movement").map((reference) => reference.id)
  const posting = useQuery({ ...postingQuery(scope, postingId ?? "unselected"), enabled: !!postingId })
  return <>
    <Alert role="status">
      <CheckCircle2 className="text-success" aria-hidden="true" />
      <AlertTitle>{replayed ? "Original receipt confirmed" : result ? "Stock posted" : "Committed receipt found"}</AlertTitle>
      <AlertDescription>{result ? "This is the committed result of the submitted receipt."
        : "The original receipt committed. Open its posting to review the recorded movements."}</AlertDescription>
    </Alert>
    <Card>
      <CardHeader><h2 className="font-semibold">Receipt references</h2></CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-4 [&_dd]:wrap-break-word [&_dt]:text-muted-foreground">
          {posting.data?.deliveryReference && <div><dt>Delivery reference</dt><dd>{posting.data.deliveryReference}</dd></div>}
          {posting.data && <div><dt>Effective date</dt><dd>{posting.data.effectiveDate}</dd></div>}
          {posting.data && <div><dt>Recorded</dt><dd><Timestamp value={posting.data.recordedAt} /></dd></div>}
        </dl>
        <div className="flex flex-wrap gap-2">
          {postingId && <Button variant="outline" asChild><Link to={postingPath(postingId)}>View posting</Link></Button>}
          <Button variant="outline" asChild><Link to={balancesPath}>View current balances</Link></Button>
          <CopyOperationReference operationId={operationId} />
        </div>
        {movements.length > 0 && <details>
          <summary className="cursor-pointer text-sm font-medium">Movement references ({movements.length})</summary>
          <ul className="mt-2 flex flex-wrap gap-3">
            {movements.map((id, index) => <li key={id}><RecordLink to={movementPath(id)}>Movement {index + 1}</RecordLink></li>)}
          </ul>
        </details>}
      </CardContent>
    </Card>
    {result && <BalanceSnapshot balances={result.balances} />}
    <div><Button onClick={onAnother}>Start another receipt</Button></div>
  </>
}
