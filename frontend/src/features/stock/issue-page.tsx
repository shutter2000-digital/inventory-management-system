import { useEffect, useId, useRef, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { Plus, X } from "lucide-react"
import { Controller, useFieldArray, useForm, useWatch, type Path, type UseFormReturn } from "react-hook-form"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { FieldControl, NotesField, TextField, fieldDescription } from "@/components/inventory/field-control"
import { ListFilter } from "@/components/inventory/list-table"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { jobDetail } from "@/features/jobs/api"
import { JobConfirmation, JobFormProblem } from "@/features/jobs/job-forms"
import { JobPicker } from "@/features/jobs/job-picker"
import { BackToJobs, JobCard, MaterialName, Quantity } from "@/features/jobs/job-values"
import { isZeroQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import { zPostStockIssueResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { hasPermission, permissions } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancesPath, movementsPath } from "@/lib/navigation/inventory-paths"
import { balanceQuery, issueAction, issueCommand } from "./api"
import {
  issueJobQuery, issueReservationsPageSize, issueReservationsQuery, newIssueLine,
  prepareIssue, readIssueContext, type IssueDraft, type IssueLine, type IssueReview, type ReservationChoice,
} from "./issue-review"
import { CommittedStockPosting, issueModeLabels } from "./issue-values"
import { mapPostingErrors, postingError } from "./posting-validation"

const modes = Object.entries(issueModeLabels) as readonly (readonly [IssueLine["kind"], string])[]

export function IssuePage() {
  const id = z.uuid().safeParse(useParams().jobId).data
  return id ? <JobIssue id={id} /> : <IssueForm />
}

function JobIssue({ id }: { id: string }) {
  const { scope } = useVerifiedStaff()
  const query = useQuery(jobDetail(scope, id))
  if (query.isPending) return <LoadingState label="Loading job…" />
  if (query.isError) return <><BackToJobs jobId={id} /><ReadFailure error={query.error} retry={() => void query.refetch()} /></>
  if (query.data.job.status !== "active") return <>
    <PageHeader title="Issue stock" actions={<BackToJobs jobId={id} />} />
    <JobCard title="Job is unavailable for issuing"><p className="text-sm">New job issues require an active job with approved requirements.</p></JobCard>
  </>
  return <IssueForm contextualJob={query.data.job} />
}

function IssueForm({ contextualJob }: { contextualJob?: NonNullable<IssueLine["job"]> }) {
  const { scope, account } = useVerifiedStaff()
  const queries = useQueryClient()
  const canReadJobs = hasPermission(account, permissions.jobsRead)
  const operation = useBusinessOperation()
  const { state } = operation
  const locked = isBusinessLocked(state)
  const [planning, setPlanning] = useState(false)
  const [review, setReview] = useState<IssueReview>()
  const [problem, setProblem] = useState<string>()
  const [attempted, setAttempted] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const [focusRequest, setFocusRequest] = useState<{ field: Path<IssueDraft> }>()
  const form = useForm<IssueDraft>({ defaultValues: { reference: "", notes: "", lines: [newIssueLine(contextualJob)] } })
  const { fields, append, remove } = useFieldArray({ control: form.control, name: "lines" })
  const { errors } = form.formState
  const { setFocus } = form
  const original = (state.phase === "committed" || state.phase === "replayed") && state.action === issueAction
    ? zPostStockIssueResponse.safeParse(state.result).data : undefined
  const posted = original && (attempted || !contextualJob || original.affectedJobs.includes(contextualJob.id)) ? original : undefined
  useEffect(() => {
    if (!planning && focusRequest) setFocus(focusRequest.field)
  }, [planning, focusRequest, setFocus])

  async function prepare(values: IssueDraft) {
    if (locked || planning || attempted) return
    setPlanning(true)
    setFocusRequest(undefined)
    form.clearErrors()
    setProblem(undefined)
    try {
      const contexts = await readIssueContext(queries, scope, values.lines, canReadJobs)
      if (scope.signal.aborted) return
      let firstError = true
      const proposed = prepareIssue(values, contexts, canReadJobs, (field, message) => {
        form.setError(field, { message })
        if (firstError && field !== "root.plan") setFocusRequest({ field })
        firstError = false
      })
      if (proposed) setReview(proposed)
    } catch {
      if (!scope.signal.aborted) setProblem("Could not refresh the selected stock or job. Review the selections and try again.")
    } finally {
      setPlanning(false)
    }
  }

  async function submit() {
    if (!review || locked) return
    setReview(undefined)
    const result = await operation.submit(issueCommand(review.body))
    if (result.status === "unresolved" || result.status === "committed" || result.status === "replayed") setAttempted(true)
    if (result.status !== "rejected") return
    setProblem(postingError(result.error))
    mapPostingErrors(form, result.error, issueField)
    if (result.error instanceof ApiError && result.error.status === 409) {
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "stock") })
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "jobs") })
    }
  }

  function startAnother() {
    operation.dismiss()
    setAttempted(false)
    setProblem(undefined)
    form.reset()
  }

  return <>
    <PageHeader title="Issue stock" description={contextualJob ? `Job card ${contextualJob.jobCardReference} · ${contextualJob.title}`
      : "Record stock handed over for approved work or an internal purpose."}
      actions={contextualJob ? <BackToJobs jobId={contextualJob.id} /> : <Button variant="outline" asChild><Link to={balancesPath}>Stock balances</Link></Button>} />
    {posted ? <CommittedStockPosting result={posted} account={account} replayed={state.phase === "replayed"} another={startAnother} />
      : attempted && !locked ? <JobCard title="Stock issue confirmed">
        <p className="text-sm">Use the authorized record in the operation result to review the committed posting.</p>
        <div className="flex flex-wrap gap-2"><Button variant="outline" asChild><Link to={movementsPath}>Stock movements</Link></Button>
          <Button onClick={startAnother}>New issue</Button></div>
      </JobCard> : <form noValidate onSubmit={(event) => void form.handleSubmit(prepare)(event)} className="min-w-0 space-y-5">
        {(problem || errors.root?.plan?.message) && <JobFormProblem message={(problem ?? errors.root?.plan?.message)!} />}
        <fieldset disabled={locked || planning} className="min-w-0 space-y-5">
          <JobCard title="Issue details">
            <TextField id="issue-reference" label="Issue reference (optional)" maxLength={128} error={errors.reference?.message}
              {...form.register("reference")} />
            <NotesField id="issue-notes" label="Issue notes (optional)" maxLength={1000} error={errors.notes?.message} {...form.register("notes")} />
          </JobCard>
          {fields.map((field, index) => <IssueLineEditor key={field.id} index={index} form={form} canReadJobs={canReadJobs}
            contextualJob={contextualJob} disabled={locked || planning} remove={fields.length > 1 ? () => remove(index) : undefined} />)}
          <div className="flex flex-wrap gap-2">
            <Button type="button" variant="outline" disabled={locked || planning || fields.length >= 100}
              onClick={() => append(newIssueLine(contextualJob))}><Plus aria-hidden="true" />Add issue line</Button>
            <Button ref={trigger} type="submit" disabled={locked || planning}>{planning ? "Refreshing review…" : "Review issue"}</Button>
          </div>
        </fieldset>
      </form>}
    <JobConfirmation open={!!review} close={() => setReview(undefined)} confirm={() => void submit()} trigger={trigger}
      title="Confirm stock issue" action="Post issue" disabled={locked}
      description="Confirm the physical handover and exact source for each line. All lines post together.">
      {review && <IssueReviewLines review={review} />}
    </JobConfirmation>
  </>
}

function issueField(path: string): Path<IssueDraft> | undefined {
  if (path === "reference" || path === "notes") return path
  const normalized = path.replace(/\.jobId$/, ".job").replace(/\.materialId$/, ".material").replace(/\.reservationId$/, ".reservation")
  return /^lines\.\d+\.(job|material|requirementId|quantity|purpose|allocations(?:\.\d+\.(?:quantity|reservation))?)$/.test(normalized)
    ? normalized as Path<IssueDraft> : undefined
}

type LineEditor = { index: number; form: UseFormReturn<IssueDraft>; disabled: boolean }
function IssueLineEditor({ index, form, disabled, canReadJobs, contextualJob, remove }: LineEditor & {
  canReadJobs: boolean; contextualJob?: NonNullable<IssueLine["job"]>; remove?: () => void
}) {
  const { scope } = useVerifiedStaff()
  const id = useId()
  const name = `lines.${index}` as const
  const line = useWatch({ control: form.control, name })
  const { fields, append, replace, remove: removeAllocation } = useFieldArray({ control: form.control, name: `${name}.allocations` })
  const selectedJob = canReadJobs && line.kind !== "unreservedNonJob" ? line.job : null
  const job = useQuery({ ...issueJobQuery(scope, selectedJob?.id ?? "unselected"), enabled: !!selectedJob })
  const commitment = job.data?.requirements.find((item) => item.requirementId === line.requirementId)
  const materialId = line.kind === "unreservedNonJob" ? line.material?.id : commitment?.material.materialId
  const balance = useQuery({ ...balanceQuery(scope, materialId ?? "unselected"), enabled: !!materialId })
  const unit = commitment?.material.unitSymbol ?? line.material?.unit.symbol
  const errors = form.formState.errors.lines?.[index]
  const nonJob = line.kind === "unreservedNonJob"
  const activeJob = !!selectedJob && job.data?.status === "active" && !job.isError
  const reserving = line.kind === "reserved"

  function changeMode(kind: IssueLine["kind"]) {
    if (kind === line.kind) return
    form.setValue(`${name}.kind`, kind)
    if (kind === "unreservedNonJob" || nonJob) {
      form.setValue(`${name}.job`, kind === "unreservedNonJob" ? null : contextualJob ?? null)
      form.setValue(`${name}.requirementId`, "")
      form.setValue(`${name}.material`, null)
    }
    form.setValue(`${name}.purpose`, "")
    replace([])
    form.clearErrors(name)
  }

  return <section aria-label={`Issue line ${index + 1}`} className="min-w-0">
    <JobCard title={`Issue line ${index + 1}`} actions={remove && <Button type="button" variant="ghost" size="sm" onClick={remove}
      disabled={disabled} aria-label={`Remove issue line ${index + 1}`}><X aria-hidden="true" />Remove line</Button>}>
      {canReadJobs ? <ListFilter label="Issue source" value={line.kind} choices={modes} disabled={disabled}
        onChange={(value) => changeMode(value as IssueLine["kind"])} /> : <p className="text-sm">{issueModeLabels.unreservedNonJob}</p>}
      <div className="grid min-w-0 gap-4 md:grid-cols-2">
        {nonJob ? <Controller control={form.control} name={`${name}.material`} render={({ field }) =>
          <FieldControl id={`${id}-material`} label="Material" required error={errors?.material?.message}>
            <OptionPicker kind="materials" id={`${id}-material`} label="Material" openingStatus="established"
              value={field.value?.id ?? ""} selectedLabel={field.value && `${field.value.code} · ${field.value.name}` || undefined}
              invalid={!!errors?.material?.message} describedBy={fieldDescription(`${id}-material`, undefined, errors?.material?.message)}
              onSelect={field.onChange} inputRef={field.ref} disabled={disabled} />
          </FieldControl>} /> : canReadJobs && <>
          {contextualJob ? <div className="space-y-1 text-sm"><p className="text-muted-foreground">Job</p>
            <p className="wrap-break-word">{contextualJob.jobCardReference} · {contextualJob.title}</p>
            {errors?.job?.message && <p role="alert" className="text-destructive">{errors.job.message}</p>}
          </div> : <Controller control={form.control} name={`${name}.job`} render={({ field }) =>
            <JobPicker label="Job" activeOnly value={field.value?.id} selectedLabel={field.value ? `${field.value.jobCardReference} · ${field.value.title}` : undefined}
              error={errors?.job?.message} inputRef={field.ref} disabled={disabled} onSelect={(value) => {
                field.onChange(value)
                form.setValue(`${name}.requirementId`, "")
                replace([])
                form.clearErrors(name)
              }} />} />}
          <Controller control={form.control} name={`${name}.requirementId`} render={({ field }) =>
            <ListFilter label="Requirement" value={field.value || "none"} inputRef={field.ref} disabled={!activeJob || disabled}
              error={errors?.requirementId?.message} choices={[
                ["none", "Choose an approved requirement"],
                ...(job.data?.requirements.map(({ requirementId, material }) => [requirementId, `${material.code} · ${material.name}`] as const) ?? []),
              ]} onChange={(value) => { field.onChange(value === "none" ? "" : value); replace([]); form.clearErrors(name) }} />} />
        </>}
        <TextField id={`${id}-quantity`} label={unit ? `Issue quantity (${unit})` : "Issue quantity"} required inputMode="decimal"
          maxLength={20} error={errors?.quantity?.message} {...form.register(`${name}.quantity`)} />
        {balance.isSuccess && <dl className="flex flex-wrap gap-x-6 gap-y-2 text-sm self-end">
          <div><dt className="text-muted-foreground">Free stock</dt>
            <dd><Quantity value={balance.data.openingEstablished ? balance.data.available : null} unit={balance.data.unit.symbol} absent="Pending opening" /></dd></div>
          {commitment && <div><dt className="text-muted-foreground">{reserving ? "Outstanding reserved" : "Unallocated demand"}</dt>
            <dd><Quantity value={reserving ? commitment.outstandingReserved : commitment.unallocatedDemand} unit={commitment.material.unitSymbol} /></dd></div>}
        </dl>}
      </div>
      {selectedJob && job.isPending && <LoadingState label="Loading approved requirements…" />}
      {selectedJob && job.isError && <ReadFailure error={job.error} retry={() => void job.refetch()} />}
      {selectedJob && job.isSuccess && !activeJob && <p role="status" className="text-sm">This job no longer accepts new issues.</p>}
      {materialId && balance.isError && <ReadFailure error={balance.error} retry={() => void balance.refetch()} />}
      {nonJob && <NotesField id={`${id}-purpose`} label="Internal purpose" required maxLength={1000} error={errors?.purpose?.message}
        {...form.register(`${name}.purpose`)} />}
      {reserving && activeJob && commitment && selectedJob && <div className="space-y-3 border-t pt-3">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="text-sm font-semibold">Reservations to consume</h3>
          <Button size="sm" type="button" variant="outline" disabled={disabled || fields.length >= 100}
            onClick={() => append({ reservation: null, quantity: "" })}><Plus aria-hidden="true" />Add reservation</Button>
        </div>
        {(errors?.allocations?.message || errors?.allocations?.root?.message) && <p className="text-sm text-destructive" role="alert">
          {errors.allocations.message ?? errors.allocations.root?.message}
        </p>}
        {fields.map((field, item) => <AllocationInput key={field.id} index={index} item={item} form={form} disabled={disabled}
          jobId={selectedJob.id} requirementId={commitment.requirementId} unit={commitment.material.unitSymbol} remove={() => removeAllocation(item)} />)}
      </div>}
    </JobCard>
  </section>
}

function AllocationInput({ index, item, form, disabled, jobId, requirementId, unit, remove }: LineEditor & {
  item: number; jobId: string; requirementId: string; unit: string; remove: () => void
}) {
  const id = useId()
  const { scope } = useVerifiedStaff()
  const name = `lines.${index}.allocations.${item}` as const
  const selected = useWatch({ control: form.control, name: `${name}.reservation` })
  const [open, setOpen] = useState(false)
  const [page, setPage] = useState(1)
  const choices = useQuery({ ...issueReservationsQuery(scope, jobId, requirementId, page), enabled: open && !disabled })
  const selectedPage = useQuery({ ...issueReservationsQuery(scope, jobId, requirementId, selected?.page ?? 1), enabled: !!selected })
  const record = selectedPage.data?.reservations.items.find((row) => row.id === selected?.id)
  const end = Math.min(5001, Math.max(1, Math.ceil((choices.data?.reservations.totalCount ?? 0) / issueReservationsPageSize)))
  const errors = form.formState.errors.lines?.[index]?.allocations?.[item]
  return <div className="grid grid-cols-[minmax(0,1fr)_auto] items-end gap-3 sm:grid-cols-[minmax(0,1.5fr)_minmax(0,1fr)_auto]">
    <div className="col-span-2 sm:col-span-1">
      <Controller control={form.control} name={`${name}.reservation`} render={({ field }) =>
        <FieldControl id={`${id}-reservation`} label={`Reservation ${item + 1}`} error={errors?.reservation?.message}>
          <Popover open={open && !disabled} onOpenChange={setOpen}>
            <PopoverTrigger asChild><Button ref={field.ref} id={`${id}-reservation`} type="button" variant="outline"
              disabled={disabled} aria-label={`Reservation ${item + 1}`} aria-invalid={!!errors?.reservation?.message}
              aria-describedby={fieldDescription(`${id}-reservation`, undefined, errors?.reservation?.message)}
              className="h-auto min-h-9 justify-start whitespace-normal text-left">
              {record ? <>Reserved <Timestamp value={record.createdAt} /> · <Quantity value={record.remainingQuantity} unit={unit} /> remaining</>
                : selected ? "Selected reservation" : "Choose a reservation"}
            </Button></PopoverTrigger>
            <PopoverContent align="start" aria-label="Choose reservation" className="w-[min(24rem,calc(100vw-2rem))] max-h-(--radix-popover-content-available-height) space-y-2 overflow-y-auto">
              {choices.isPending ? <LoadingState label="Loading reservations…" /> : choices.isError
                ? <ReadFailure error={choices.error} retry={() => void choices.refetch()} /> : <>
                  {choices.data.reservations.items.length === 0 && <p className="text-sm">No reservations on this page.</p>}
                  {choices.data.reservations.items.map((row) => <Button key={row.id} type="button" variant="ghost"
                    disabled={isZeroQuantity(row.remainingQuantity)} className="h-auto w-full justify-start whitespace-normal py-2 text-left"
                    onClick={() => { field.onChange({ id: row.id, page, createdAt: row.createdAt } satisfies ReservationChoice); setOpen(false) }}>
                    <span><Quantity value={row.remainingQuantity} unit={unit} /> remaining · <Timestamp value={row.createdAt} /></span>
                  </Button>)}
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <Button type="button" variant="outline" size="sm" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous reservations</Button>
                    <span className="text-xs">Page {page} of {end}</span>
                    <Button type="button" variant="outline" size="sm" disabled={page >= end} onClick={() => setPage(page + 1)}>Next reservations</Button>
                  </div>
                </>}
            </PopoverContent>
          </Popover>
        </FieldControl>} />
    </div>
    <TextField id={`${id}-amount`} label={`Reservation quantity (${unit})`} required inputMode="decimal" maxLength={20}
      error={errors?.quantity?.message} {...form.register(`${name}.quantity`)} />
    <Button type="button" variant="ghost" size="icon" disabled={disabled} aria-label={`Remove reservation ${item + 1}`}
      onClick={remove}><X aria-hidden="true" /></Button>
  </div>
}

function IssueReviewLines({ review }: { review: IssueReview }) {
  return <>
    {review.body.reference && <p className="text-sm wrap-break-word">Issue reference · {review.body.reference}</p>}
    {review.body.notes && <p className="text-sm whitespace-pre-wrap wrap-break-word">{review.body.notes}</p>}
    <ol aria-label="Reviewed issue lines" className="max-h-[45dvh] divide-y overflow-auto border bg-muted/30">
      {review.lines.map(({ line, context }, index) => {
        const balance = context.balance!
        const unit = context.requirement?.material.unitSymbol ?? balance.unit.symbol
        return <li key={index} className="space-y-2 p-3 text-sm">
          <div className="flex flex-wrap justify-between gap-2"><MaterialName material={balance} />
            <p className="font-semibold"><Quantity value={line.quantity} unit={unit} /></p></div>
          <p>{issueModeLabels[line.kind]}{context.job && ` · ${context.job.jobCardReference}`}</p>
          <p>Free stock · <Quantity value={balance.available} unit={balance.unit.symbol} />
            {line.kind === "unreservedJob" && context.requirement && <> · Unallocated demand <Quantity value={context.requirement.unallocatedDemand} unit={unit} /></>}</p>
          {line.allocations?.map((allocation) => {
            const reservation = context.reservations.get(allocation.reservationId)!
            return <p key={allocation.reservationId}>Reservation from <Timestamp value={reservation.createdAt} />
              {" · "}<Quantity value={allocation.quantity} unit={unit} /> of <Quantity value={reservation.remainingQuantity} unit={unit} /></p>
          })}
          {line.purpose && <p className="whitespace-pre-wrap wrap-break-word">Purpose · {line.purpose}</p>}
        </li>
      })}
    </ol>
  </>
}
