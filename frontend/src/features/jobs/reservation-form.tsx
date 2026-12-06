import { useEffect, useId, useRef, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { ChevronsUpDown } from "lucide-react"
import { useForm } from "react-hook-form"
import { FieldControl, NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { useDebouncedSearch } from "@/components/inventory/use-list-filters"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover"
import { isZeroQuantity, requiredQuantity } from "@/features/materials/quantity"
import { isBusinessLocked, type BusinessCommand } from "@/lib/api/business-operations"
import type {
  GetJobReservationsData, JobReallocationOperationDto, JobReservationDto, JobReservationOperationDto, JobReservationsResponseDto, JobSummaryDto,
} from "@/lib/api/generated/types.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canReadStockDetail, jobAccess, meetsRequirement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobReadiness, jobReservations, jobsList, reallocateStock, releaseReservation, reserveStock } from "./api"
import { JobConfirmation, JobFormProblem, jobWriteError, mapJobErrors, needsJobRefresh, reasonableEvidence, validJobPayload } from "./job-forms"
import { JobCard, MaterialName, Quantity } from "./job-values"

export type ReservationSelection = { kind: "reserve"; requirementId: string }
  | { kind: "release" | "reallocate"; reservation: JobReservationDto }
type Review = {
  command: BusinessCommand<JobReservationOperationDto | JobReallocationOperationDto>
  quantity: string
  reason: string
  destinationReference?: string
  sourceRemaining?: string
  destinationDemand?: string
  unallocatedDemand?: string
  freeStock?: string | null
}
type Values = { quantity: string; reason: string }
const labels = {
  reserve: { title: "Reserve stock", description: "Allocate free stock to this approved requirement.", confirm: "Confirm reservation" },
  release: { title: "Release reservation", description: "Return the selected quantity to free stock.", confirm: "Confirm release" },
  reallocate: { title: "Reallocate reservation", description: "Transfer reserved stock to another job in a single transaction.", confirm: "Confirm reallocation" },
} as const

function exceeds(quantity: string, limit: string) {
  function millionths(value: string) {
    const [whole, fraction = ""] = value.split(".")
    return BigInt(whole + fraction.padEnd(6, "0"))
  }
  return millionths(quantity) > millionths(limit)
}

export function ReservationForm({ initial, parameters, selection, onClose }: {
  initial: JobReservationsResponseDto; parameters: NonNullable<GetJobReservationsData["query"]>
  selection: ReservationSelection; onClose: () => void
}) {
  const { account, scope } = useVerifiedStaff()
  const queries = useQueryClient()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const [source, setSource] = useState(initial)
  const [target, setTarget] = useState<JobSummaryDto>()
  const [review, setReview] = useState<Review>()
  const [problem, setProblem] = useState<string>()
  const [stale, setStale] = useState(false)
  const [refreshing, setRefreshing] = useState(false)
  const [refreshed, setRefreshed] = useState(false)
  const [attempted, setAttempted] = useState(false)
  const form = useForm<Values>({ defaultValues: { quantity: "", reason: "" } })
  const { errors } = form.formState
  const trigger = useRef<HTMLButtonElement>(null)
  const heading = useRef<HTMLDivElement>(null)
  const { kind } = selection
  const { jobId, currentApprovedRevision, jobCardReference } = source
  const requirementId = selection.kind === "reserve" ? selection.requirementId : selection.reservation.requirementId
  const requirement = source.requirements.find((line) => line.requirementId === requirementId)
  const reservation = selection.kind === "reserve" ? undefined
    : source.reservations.items.find((row) => row.id === selection.reservation.id)
  const material = reservation?.material ?? requirement?.material
  const materialId = material?.materialId
  const unit = material?.unitSymbol ?? ""
  const approved = source.status === "active" && !!currentApprovedRevision
  const canAct = meetsRequirement(account, jobAccess[kind])
  const observeStock = kind === "reserve" && canReadStockDetail(account)
  const readiness = useQuery({ ...jobReadiness(scope, jobId), enabled: observeStock })
  const stock = observeStock && readiness.data?.currentAvailabilityDisclosed && !readiness.isError
    ? readiness.data.requirements.find((line) => line.requirementId === requirementId) : undefined
  const destination = useQuery({ ...jobReservations(scope, target?.id ?? jobId, { page: 1, pageSize: 1, materialId }),
    enabled: kind === "reallocate" && !!target && !!materialId })
  const destinationView = target && !destination.isError && destination.data?.status === "active" ? destination.data : undefined
  const destinationLine = destinationView?.requirements.find((item) => item.material.materialId === materialId)
  const hasRemaining = !!reservation && !isZeroQuantity(reservation.remainingQuantity)
  const usable = approved && canAct && !!material?.openingEstablished && (kind === "release" ? hasRemaining : material.active)
    && (kind === "reserve" ? !!requirement && !isZeroQuantity(requirement.unallocatedDemand) : hasRemaining)
  const canReview = usable && !stale && !refreshing && !locked && !attempted
    && (kind !== "reallocate" || (!!destinationView?.currentApprovedRevision && !!destinationLine && !destination.isFetching))
    && (!observeStock || !readiness.isFetching)
  const resolved = attempted && !locked

  useEffect(() => { heading.current?.focus(); heading.current?.scrollIntoView?.({ block: "nearest" }) }, [])

  function prepare(values: Values) {
    if (!canReview || !material || !currentApprovedRevision) return
    form.clearErrors()
    const precision = Math.min(material.quantityPrecision, destinationLine?.material.quantityPrecision ?? material.quantityPrecision)
    const quantity = requiredQuantity(values.quantity, precision, false)
    const reason = reasonableEvidence(values.reason, kind !== "reserve")
    let quantityError = quantity.error
    if (quantity.value) {
      if (reservation && exceeds(quantity.value, reservation.remainingQuantity)) quantityError = "Enter a quantity within the source reservation."
      else if (kind === "reserve" && requirement && exceeds(quantity.value, requirement.unallocatedDemand)) quantityError = "Enter a quantity within the unallocated demand."
      else if (stock?.currentAvailable != null && exceeds(quantity.value, stock.currentAvailable)) quantityError = "Enter a quantity within current free stock."
      else if (destinationLine && exceeds(quantity.value, destinationLine.unallocatedDemand)) quantityError = "Enter a quantity within the destination’s unallocated demand."
    }
    if (quantityError) form.setError("quantity", { message: quantityError }, { shouldFocus: true })
    if (reason) form.setError("reason", { message: reason }, { shouldFocus: !quantityError })
    if (quantityError || !quantity.value || reason) return

    const text = values.reason.trim()
    const line = { requirementId, materialId: material.materialId, quantity: quantity.value }
    let command: Review["command"]
    if (kind === "reserve") {
      command = reserveStock(jobId, {
        expectedJobVersion: source.version, expectedApprovedRevision: currentApprovedRevision, reason: text || null,
        lines: [{ ...line, ...(stock?.stockVersion != null ? { expectedStockVersion: stock.stockVersion } : {}) }],
      })
    } else if (kind === "release" && reservation) {
      command = releaseReservation(jobId, {
        expectedJobVersion: source.version, reason: text,
        lines: [{ ...line, reservationId: reservation.id, expectedReservationVersion: reservation.version }],
      })
    } else if (kind === "reallocate" && reservation && destinationView?.currentApprovedRevision && destinationLine) {
      command = reallocateStock({
        sourceJobId: jobId, destinationJobId: destinationView.jobId, reason: text, expectedSourceJobVersion: source.version,
        expectedDestinationJobVersion: destinationView.version, expectedDestinationApprovedRevision: destinationView.currentApprovedRevision,
        lines: [{
          sourceRequirementId: requirementId, materialId: material.materialId, quantity: quantity.value,
          sourceReservationId: reservation.id, expectedSourceReservationVersion: reservation.version,
          destinationRequirementId: destinationLine.requirementId,
        }],
      })
    } else return
    const size = validJobPayload(command.body)
    if (size) { setProblem(size); return }
    setProblem(undefined)
    setReview({
      command, quantity: quantity.value, reason: text,
      destinationReference: destinationView?.jobCardReference, destinationDemand: destinationLine?.unallocatedDemand,
      sourceRemaining: reservation?.remainingQuantity, unallocatedDemand: kind === "reserve" ? requirement?.unallocatedDemand : undefined,
      freeStock: stock?.currentAvailable,
    })
  }

  async function confirm() {
    if (!review || locked || !canAct) return
    setReview(undefined)
    const outcome = await operation.submit(review.command)
    if (outcome.status === "committed" || outcome.status === "replayed") onClose()
    else if (outcome.status === "unresolved") setAttempted(true)
    else if (outcome.status === "rejected") {
      setStale(needsJobRefresh(outcome.error))
      setProblem(jobWriteError(outcome.error))
      setRefreshed(false)
      mapJobErrors(form, ["quantity", "reason"], outcome.error, (path) => path === "lines[0].quantity" ? "quantity" : path)
    }
  }

  async function refresh() {
    setRefreshing(true)
    try {
      const [record] = await Promise.all([
        queries.fetchQuery(jobReservations(scope, jobId, parameters)),
        target && destination.refetch({ throwOnError: true }),
        observeStock && readiness.refetch({ throwOnError: true }),
      ])
      setSource(record)
      setStale(false)
      setProblem(undefined)
      setRefreshed(true)
      form.clearErrors()
    } catch {
      setProblem("Could not refresh the review. Try again before confirming.")
    } finally {
      setRefreshing(false)
    }
  }

  if (!canAct) return null
  const copy = labels[kind]
  return <div ref={heading} tabIndex={-1} className="min-w-0 scroll-mt-20">
    <JobCard title={copy.title} detail={copy.description}
      actions={<Button type="button" variant="ghost" onClick={onClose}>{resolved ? "Close" : "Close form"}</Button>}>
      {resolved ? <p role="status" className="text-sm">The original change was confirmed. Review the current commitments below.</p>
        : <form noValidate onSubmit={form.handleSubmit(prepare)} className="space-y-4">
          {problem && <JobFormProblem message={problem}>
            {stale && <Button type="button" variant="outline" disabled={refreshing || locked} onClick={() => void refresh()}>Refresh review</Button>}
          </JobFormProblem>}
          {refreshed && <p role="status" className="text-sm">Review refreshed. Check the current quantities before confirming again.</p>}
          {!usable && <p role="status" className="text-sm text-muted-foreground">
            This job or reservation no longer supports this action. Check the current records.
          </p>}
          {material && <dl className="grid gap-3 text-sm sm:grid-cols-2 lg:grid-cols-4">
            <div><dt className="text-muted-foreground">Job card</dt><dd className="wrap-break-word">{jobCardReference}</dd></div>
            <div><dt className="text-muted-foreground">Material</dt><dd><MaterialName material={material} /></dd></div>
            {reservation && <div><dt className="text-muted-foreground">Source reservation remaining</dt>
              <dd><Quantity value={reservation.remainingQuantity} unit={unit} /></dd>
              <dd className="text-xs text-muted-foreground">Reserved <Timestamp value={reservation.createdAt} /></dd></div>}
            {kind === "reserve" && requirement && <div><dt className="text-muted-foreground">Unallocated demand</dt>
              <dd><Quantity value={requirement.unallocatedDemand} unit={unit} /></dd></div>}
            {stock && <div><dt className="text-muted-foreground">Free stock</dt>
              <dd><Quantity value={stock.currentAvailable} unit={unit} absent="Unavailable" /></dd></div>}
          </dl>}
          <fieldset disabled={locked || refreshing || !usable} className="min-w-0 space-y-4">
            {kind === "reallocate" && <div className="max-w-lg space-y-3">
              <DestinationPicker sourceId={jobId} target={target} disabled={locked || refreshing || !usable} onSelect={setTarget} />
              {target && (destination.isPending ? <LoadingState label="Loading destination requirements…" /> : destination.isError
                ? <ReadFailure error={destination.error} retry={() => void destination.refetch()} /> : destinationLine
                  ? <p className="text-sm">Destination unallocated demand · <Quantity value={destinationLine.unallocatedDemand} unit={unit} /></p>
                  : <p role="status" className="text-sm">Choose an active destination with an approved requirement for this material.</p>)}
            </div>}
            <div className="flex flex-wrap items-end gap-2">
              <div className="w-52"><TextField id="reservation-quantity" label={unit ? `Quantity (${unit})` : "Quantity"} inputMode="decimal"
                required maxLength={20} error={errors.quantity?.message} {...form.register("quantity")} /></div>
              {kind === "release" && reservation && <Button type="button" variant="outline" onClick={() => {
                form.setValue("quantity", reservation.remainingQuantity, { shouldDirty: true }); form.clearErrors("quantity")
              }}>Use full remaining quantity</Button>}
            </div>
            <NotesField id="reservation-reason" label={kind === "reserve" ? "Reason (optional)" : "Reason"} required={kind !== "reserve"}
              maxLength={1000} error={errors.reason?.message} {...form.register("reason")} />
            <Button ref={trigger} type="submit" disabled={!canReview}>Review {kind === "reserve" ? "reservation" : kind === "release" ? "release" : "reallocation"}</Button>
          </fieldset>
        </form>}
    </JobCard>
    <JobConfirmation open={!!review && !resolved} close={() => setReview(undefined)} confirm={() => void confirm()}
      trigger={trigger} title={copy.confirm} description={copy.description} action={copy.title} disabled={locked}>
      {review && <dl className="grid gap-3 text-sm">
        <div><dt className="text-muted-foreground">{kind === "reallocate" ? "Source job" : "Job card"}</dt><dd className="wrap-break-word">{jobCardReference}</dd></div>
        {review.destinationReference && <div><dt className="text-muted-foreground">Destination job</dt><dd className="wrap-break-word">{review.destinationReference}</dd></div>}
        {material && <div><dt className="text-muted-foreground">Material</dt><dd><MaterialName material={material} /></dd></div>}
        {review.sourceRemaining !== undefined && <div><dt className="text-muted-foreground">Source reservation remaining</dt>
          <dd><Quantity value={review.sourceRemaining} unit={unit} /></dd></div>}
        {review.destinationDemand !== undefined && <div><dt className="text-muted-foreground">Destination unallocated demand</dt>
          <dd><Quantity value={review.destinationDemand} unit={unit} /></dd></div>}
        {review.unallocatedDemand !== undefined && <div><dt className="text-muted-foreground">Unallocated demand</dt>
          <dd><Quantity value={review.unallocatedDemand} unit={unit} /></dd></div>}
        {review.freeStock !== undefined && <div><dt className="text-muted-foreground">Free stock</dt>
          <dd><Quantity value={review.freeStock} unit={unit} absent="Unavailable" /></dd></div>}
        <div><dt className="text-muted-foreground">Reviewed quantity</dt><dd><Quantity value={review.quantity} unit={unit} /></dd></div>
        {review.reason && <div><dt className="text-muted-foreground">Reason</dt><dd className="whitespace-pre-wrap wrap-break-word">{review.reason}</dd></div>}
      </dl>}
    </JobConfirmation>
  </div>
}

function DestinationPicker({ sourceId, target, disabled, onSelect }: {
  sourceId: string; target?: JobSummaryDto; disabled: boolean; onSelect: (target: JobSummaryDto) => void
}) {
  const { scope } = useVerifiedStaff()
  const id = useId()
  const searchId = useId()
  const selectionId = useId()
  const [open, setOpen] = useState(false)
  const [input, setInput] = useState("")
  const [page, setPage] = useState(1)
  const { search, waiting } = useDebouncedSearch(input)
  const jobs = useQuery({ ...jobsList(scope, { status: "active", page, pageSize: 20, search, sort: "jobCardReference", direction: "asc" }),
    enabled: open && !disabled && !waiting })
  const candidates = jobs.data?.items.filter((item) => item.id !== sourceId) ?? []
  const end = Math.min(5001, Math.max(1, Math.ceil((jobs.data?.totalCount ?? 0) / 20)))
  return <FieldControl id={id} label="Destination job" required>
    <Popover open={open && !disabled} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <Button id={id} type="button" variant="outline" disabled={disabled} aria-label="Destination job" aria-describedby={selectionId}
          className="h-auto min-h-9 w-full min-w-0 justify-between py-2 text-left font-normal whitespace-normal">
          <span id={selectionId} className="min-w-0 wrap-break-word">{target ? `${target.jobCardReference} · ${target.title}` : "Choose an active job"}</span>
          <ChevronsUpDown aria-hidden="true" />
        </Button>
      </PopoverTrigger>
      <PopoverContent aria-label="Choose destination job" align="start"
        className="w-[min(23rem,calc(100vw-2rem))] max-h-(--radix-popover-content-available-height) space-y-2 overflow-y-auto">
        <TextField id={searchId} type="search" label="Search active jobs" value={input} maxLength={128}
          onChange={(event) => { setInput(event.target.value); setPage(1) }} />
        {waiting || jobs.isPending ? <LoadingState label="Loading active jobs…" /> : jobs.isError
          ? <ReadFailure error={jobs.error} retry={() => void jobs.refetch()} /> : <>
            {candidates.length === 0 && <p className="text-sm text-muted-foreground">No other active jobs on this page.</p>}
            <ul aria-label="Available destination jobs" className="max-h-52 overflow-y-auto">
              {candidates.map((job) => <li key={job.id}><Button type="button" variant="ghost"
                className="h-auto min-h-8 w-full justify-start py-2 text-left whitespace-normal"
                onClick={() => { onSelect(job); setOpen(false) }}>
                <span className="min-w-0 wrap-break-word">{job.jobCardReference} · {job.title}</span>
              </Button></li>)}
            </ul>
            {(page > 1 || end > 1) && <div className="flex flex-wrap items-center justify-between gap-2">
              <Button size="sm" type="button" variant="outline" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous jobs</Button>
              <span className="text-xs">Page {page} of {end}</span>
              <Button size="sm" type="button" variant="outline" disabled={page >= end} onClick={() => setPage(page + 1)}>Next jobs</Button>
            </div>}
          </>}
      </PopoverContent>
    </Popover>
  </FieldControl>
}
