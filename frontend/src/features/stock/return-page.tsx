import { useEffect, useId, useRef, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { Plus, X } from "lucide-react"
import { Controller, useFieldArray, useForm, useWatch, type Path, type UseFormReturn } from "react-hook-form"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { AttestationField, NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { supportedPayload } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { JobConfirmation, JobFormProblem } from "@/features/jobs/job-forms"
import { JobCard, MaterialName, Quantity } from "@/features/jobs/job-values"
import { requiredQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { IssueDispositionsDto, StockMovementDto, StockReturnRequest } from "@/lib/api/generated/types.gen"
import { zPostStockReturnBody, zPostStockReturnResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { hasPermission, permissions } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { dispositionsPath, movementsPath, returnsPath } from "@/lib/navigation/inventory-paths"
import { dispositionsQuery, movementQuery, returnAction, returnCommand } from "./api"
import { IssueSourceFacts } from "./dispositions-page"
import { IssueSourcePicker } from "./issue-source-picker"
import { canViewIssueDispositions, CommittedStockPosting, issueSourceLabel } from "./issue-values"
import { addWithinLimit, hasMeaningfulText, mapPostingErrors, postingError } from "./posting-validation"

type ReturnLine = { issueMovementId: string; quantity: string; reason: string }
type Draft = { lines: ReturnLine[]; physicallyVerified: boolean }
type ReturnSource = { movement: StockMovementDto; capacity: IssueDispositionsDto }
type Review = { body: StockReturnRequest; sources: Map<string, ReturnSource> }
const newLine = (issueMovementId = ""): ReturnLine => ({ issueMovementId, quantity: "", reason: "" })
const capacityPage = { page: 1, pageSize: 1 }

export function ReturnPage() {
  const { movementId } = useParams()
  const id = z.uuid().safeParse(movementId).data
  return movementId && !id ? <>
    <PageHeader title="Return usable stock" actions={<Button asChild variant="outline"><Link to={returnsPath}>Start a return</Link></Button>} />
    <ReadFailure error={null} />
  </> : <ReturnForm key={id ?? "new"} id={id} />
}

function ReturnForm({ id }: { id?: string }) {
  const { account, scope } = useVerifiedStaff()
  const queries = useQueryClient()
  const operation = useBusinessOperation()
  const { state } = operation
  const locked = isBusinessLocked(state)
  const [planning, setPlanning] = useState(false)
  const [review, setReview] = useState<Review>()
  const [problem, setProblem] = useState<string>()
  const [attempted, setAttempted] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const [focusRequest, setFocusRequest] = useState<{ field: Path<Draft> }>()
  const form = useForm<Draft>({ defaultValues: { lines: [newLine(id)], physicallyVerified: false } })
  const { fields, append, remove } = useFieldArray({ control: form.control, name: "lines" })
  const canReadJobs = hasPermission(account, permissions.jobsRead)
  const { errors } = form.formState
  const { setFocus } = form
  const original = (state.phase === "committed" || state.phase === "replayed") && state.action === returnAction
    ? zPostStockReturnResponse.safeParse(state.result).data : undefined
  const posted = original && (attempted || !id || original.lines.some((line) => line.issueMovementId === id)) ? original : undefined
  useEffect(() => {
    if (!planning && focusRequest) setFocus(focusRequest.field)
  }, [planning, focusRequest, setFocus])

  async function prepare(values: Draft) {
    if (locked || planning || attempted) return
    form.clearErrors()
    setProblem(undefined)
    setFocusRequest(undefined)
    if (!values.physicallyVerified) {
      form.setError("physicallyVerified", { message: "Confirm that you physically checked the returned material." }, { shouldFocus: true })
      return
    }
    setPlanning(true)
    const sources = new Map<string, ReturnSource>()
    try {
      await Promise.all([...new Set(values.lines.map((line) => line.issueMovementId).filter(Boolean))].map(async (key) => {
        const movement = await queries.fetchQuery(movementQuery(scope, key))
        if (!canViewIssueDispositions(account, movement)) return
        const capacity = await queries.fetchQuery(dispositionsQuery(scope, key, capacityPage))
        sources.set(key, { movement, capacity })
      }))
      if (scope.signal.aborted) return
      const totals = new Map<string, bigint>()
      let invalid = false
      const issue = (field: Path<Draft>, message: string) => {
        form.setError(field, { message })
        if (!invalid) setFocusRequest({ field })
        invalid = true
      }
      const lines = values.lines.map((line, index) => {
        const source = sources.get(line.issueMovementId)
        if (!source) { issue(`lines.${index}.issueMovementId`, "Choose an authorized original issue."); return }
        const quantity = requiredQuantity(line.quantity, source.capacity.unit.precision, false)
        const reason = line.reason.trim()
        if (!quantity.value) { issue(`lines.${index}.quantity`, quantity.error ?? "Enter a quantity."); return }
        if (!addWithinLimit(totals, line.issueMovementId, quantity.value, source.capacity.remainingDispositionCapacity)) {
          issue(`lines.${index}.quantity`, "Combined return quantities exceed the remaining capacity of this issue.")
          return
        }
        if (!hasMeaningfulText(reason)) { issue(`lines.${index}.reason`, "Describe how the material’s reusable condition was verified."); return }
        return { issueMovementId: line.issueMovementId, quantity: quantity.value, reason }
      })
      if (invalid) return
      const body = zPostStockReturnBody.safeParse({ lines })
      if (!body.success || !supportedPayload(body.data)) {
        setProblem("Use 1 to 100 valid return lines and keep the request under 128 KiB.")
        return
      }
      setReview({ body: body.data, sources })
    } catch {
      if (!scope.signal.aborted) setProblem("Could not refresh the selected original issues. Review the sources and try again.")
    } finally {
      setPlanning(false)
    }
  }

  async function submit() {
    if (!review || locked) return
    setReview(undefined)
    const result = await operation.submit(returnCommand(review.body))
    if (result.status === "unresolved" || result.status === "committed" || result.status === "replayed") setAttempted(true)
    if (result.status !== "rejected") return
    setProblem(postingError(result.error))
    mapPostingErrors(form, result.error, (path) => /^lines\.\d+\.(issueMovementId|quantity|reason)$/.test(path) ? path as Path<Draft> : undefined)
    if (result.error instanceof ApiError && result.error.status === 409) {
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "stock") })
    }
  }

  function startAnother() {
    operation.dismiss()
    setAttempted(false)
    setProblem(undefined)
    form.reset({ lines: [newLine(id)], physicallyVerified: false })
  }

  return <>
    <PageHeader title="Return usable stock" description="Return physically verified reusable material against its original issue."
      actions={<Button variant="outline" asChild><Link to={id ? dispositionsPath(id) : movementsPath}>{id ? "Issue dispositions" : "Stock movements"}</Link></Button>} />
    {posted ? <CommittedStockPosting result={posted} account={account} replayed={state.phase === "replayed"} another={startAnother} />
      : attempted && !locked ? <JobCard title="Reusable return confirmed">
        <p className="text-sm">Use the authorized record in the operation result to review the committed posting.</p>
        <div className="flex flex-wrap gap-2"><Button variant="outline" asChild><Link to={movementsPath}>Stock movements</Link></Button>
          <Button onClick={startAnother}>New return</Button></div>
      </JobCard> : <form noValidate onSubmit={(event) => void form.handleSubmit(prepare)(event)} className="min-w-0 space-y-5">
        {problem && <JobFormProblem message={problem} />}
        <fieldset disabled={locked || planning} className="min-w-0 space-y-5">
          {fields.map((field, index) => <ReturnLineEditor key={field.id} index={index} form={form} canReadJobs={canReadJobs}
            disabled={locked || planning} remove={fields.length > 1 ? () => remove(index) : undefined} />)}
          <Button type="button" variant="outline" disabled={locked || planning || fields.length >= 100}
            onClick={() => append(newLine())}><Plus aria-hidden="true" />Add return line</Button>
          <JobCard title="Physical verification" detail="For guide rails, bottom bars and slats, check the fit and condition of each usable length. A continuous 1.00 m remnant is general guidance for those materials.">
            <Controller control={form.control} name="physicallyVerified" render={({ field }) =>
              <AttestationField id="return-verified" label="I physically verified that the selected material is reusable."
                ref={field.ref} checked={field.value} error={errors.physicallyVerified?.message} required
                onCheckedChange={(checked) => field.onChange(checked === true)} />} />
            <Button ref={trigger} type="submit" disabled={locked || planning}>{planning ? "Refreshing sources…" : "Review return"}</Button>
          </JobCard>
        </fieldset>
      </form>}
    <JobConfirmation open={!!review} close={() => setReview(undefined)} confirm={() => void submit()} trigger={trigger}
      title="Confirm reusable return" action="Post return" disabled={locked}
      description="Confirm the original issues, exact usable quantities and recorded reasons. Returned stock enters general availability.">
      {review && <ol aria-label="Reviewed return lines" className="max-h-[46dvh] divide-y overflow-y-auto border bg-muted/30">
        {review.body.lines.map((line, index) => {
          const { movement, capacity } = review.sources.get(line.issueMovementId)!
          return <li key={index} className="space-y-2 p-3 text-sm">
            <div className="flex flex-wrap items-start justify-between gap-2">
              <MaterialName material={{ name: movement.materialName, code: movement.materialCode }} />
              <span className="font-semibold"><Quantity value={line.quantity} unit={capacity.unit.symbol} /></span>
            </div>
            <p className="wrap-break-word">{issueSourceLabel(movement, canReadJobs)}
              {canReadJobs && movement.jobCardReference && ` · ${movement.jobCardReference}`} · {movement.effectiveDate} · Line {movement.lineNo}</p>
            <p>Capacity before return · <Quantity value={capacity.remainingDispositionCapacity} unit={capacity.unit.symbol} /></p>
            <p className="whitespace-pre-wrap wrap-break-word">Verification · {line.reason}</p>
          </li>
        })}
      </ol>}
    </JobConfirmation>
  </>
}

function ReturnLineEditor({ index, form, canReadJobs, disabled, remove }: {
  index: number; form: UseFormReturn<Draft>; canReadJobs: boolean; disabled: boolean; remove?: () => void
}) {
  const { account, scope } = useVerifiedStaff()
  const fieldId = useId()
  const name = `lines.${index}` as const
  const id = useWatch({ control: form.control, name: `${name}.issueMovementId` })
  const movement = useQuery({ ...movementQuery(scope, id || "unselected"), enabled: !!id })
  const source = movement.isSuccess && canViewIssueDispositions(account, movement.data) ? movement.data : undefined
  const capacity = useQuery({ ...dispositionsQuery(scope, id || "unselected", capacityPage), enabled: !!source })
  const errors = form.formState.errors.lines?.[index]
  return <section aria-label={`Return line ${index + 1}`}>
    <JobCard title={`Return line ${index + 1}`} actions={remove && <Button type="button" variant="ghost" size="sm" onClick={remove}
      aria-label={`Remove return line ${index + 1}`} disabled={disabled}><X aria-hidden="true" />Remove line</Button>}>
      <Controller control={form.control} name={`${name}.issueMovementId`} render={({ field }) =>
        <IssueSourcePicker label="Original issue" value={field.value} selectedLabel={source && `${source.materialCode} · ${source.materialName}`}
          disabled={disabled} error={errors?.issueMovementId?.message} inputRef={field.ref}
          onSelect={(row) => { field.onChange(row.id); form.clearErrors(name) }} />} />
      {id && movement.isPending && <LoadingState label="Loading original issue…" />}
      {id && movement.isError && <ReadFailure error={movement.error} retry={() => void movement.refetch()} />}
      {id && movement.isSuccess && !source && <p role="alert" className="text-sm">This original issue is unavailable to your account.</p>}
      {source && capacity.isPending && <LoadingState label="Loading return capacity…" />}
      {source && capacity.isError && <ReadFailure error={capacity.error} retry={() => void capacity.refetch()} />}
      {source && capacity.isSuccess && <>
        <IssueSourceFacts source={source} capacity={capacity.data} canReadJobs={canReadJobs} />
        <RecordLink to={dispositionsPath(source.id)}>View disposition history</RecordLink>
      </>}
      <TextField id={`${fieldId}-quantity`} required
        label={capacity.isSuccess ? `Return quantity (${capacity.data.unit.symbol})` : "Return quantity"}
        inputMode="decimal" maxLength={20} error={errors?.quantity?.message} {...form.register(`${name}.quantity`)} />
      <NotesField id={`${fieldId}-reason`} label="Return reason" required maxLength={1000} error={errors?.reason?.message}
        {...form.register(`${name}.reason`)} />
    </JobCard>
  </section>
}
