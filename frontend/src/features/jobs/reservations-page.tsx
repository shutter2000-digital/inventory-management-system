import { useEffect, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useParams } from "react-router"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { maximumPage, pageSize, usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { isZeroQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import type { GetJobReservationsData, JobRequirementCommitmentDto, JobReservationDto, JobReservationsResponseDto } from "@/lib/api/generated/types.gen"
import { zGetJobReservationsQuery, zReallocateJobStockResponse, zReleaseJobReservationResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canReadStockHistory, jobAccess, meetsRequirement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath } from "@/lib/navigation/inventory-paths"
import { jobPath } from "@/lib/navigation/job-paths"
import { jobActions, jobReservations, reservationEvents } from "./api"
import { BackToJobs, JobCard, JobNavigation, JobStatus, JobTable, MaterialName, Quantity } from "./job-values"
import { ReservationForm, type ReservationSelection } from "./reservation-form"

type ReservationsQuery = NonNullable<GetJobReservationsData["query"]>
type CurrentSelection = { selection: ReservationSelection; snapshot: JobReservationsResponseDto; parameters: ReservationsQuery }
const sorts = ["createdAt"] as const
const noFilters = { requirementId: undefined, materialId: undefined, onlyOutstanding: undefined }
const balanceChoices = [["all", "All reservations"], ["true", "Outstanding"], ["false", "Fully released or consumed"]] as const
const quantities = [
  ["approvedQuantity", "Approved"],
  ["allocatedTotal", "Allocated total"],
  ["releasedTotal", "Released total"],
  ["consumedTotal", "Consumed total"],
  ["outstandingReserved", "Remaining reserved"],
  ["unallocatedDemand", "Unallocated demand"],
] as const

export function JobReservationsPage() {
  const id = useParams().jobId!
  const { account, scope } = useVerifiedStaff()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const filters = usePagedList(sorts, "desc")
  const requirementId = zGetJobReservationsQuery.shape.requirementId.safeParse(filters.params.get("requirementId")).data
  const materialId = zGetJobReservationsQuery.shape.materialId.safeParse(filters.params.get("materialId")).data
  const onlyOutstanding = zGetJobReservationsQuery.shape.onlyOutstanding.safeParse(filters.params.get("onlyOutstanding")).data
  const parameters: ReservationsQuery = {
    page: filters.query.page, pageSize, sort: filters.query.sort, direction: filters.query.direction,
    requirementId, materialId, onlyOutstanding,
  }
  const query = useQuery(jobReservations(scope, id, parameters))
  const view = query.data
  const [editor, setEditor] = useState<CurrentSelection>()
  const [history, setHistory] = useState<JobReservationDto>()
  const historyTrigger = useRef<HTMLButtonElement>(null)
  const active = view?.status === "active" && !!view.currentApprovedRevision && !query.isError

  function edit(selection: ReservationSelection) {
    if (!locked && active && view) setEditor({ selection, snapshot: view, parameters })
  }

  function closeHistory() {
    setHistory(undefined)
    historyTrigger.current?.focus()
  }

  const columns: InventoryColumn<JobReservationDto>[] = [
    { id: "material", header: "Material", cell: ({ row }) => <MaterialName material={row.original.material} /> },
    { id: "remainingQuantity", header: "Remaining", cell: ({ row }) =>
      <Quantity value={row.original.remainingQuantity} unit={row.original.material.unitSymbol} /> },
    { id: "events", header: "Events and actions", cell: ({ row }) => {
      const reservation = row.original
      const stillReserved = !isZeroQuantity(reservation.remainingQuantity)
      return <div className="flex flex-wrap gap-1">
        <Button type="button" size="sm" variant="outline" aria-expanded={history?.id === reservation.id} onClick={(event) => {
          historyTrigger.current = event.currentTarget
          setHistory(history?.id === reservation.id ? undefined : reservation)
        }}>View events</Button>
        {active && stillReserved && meetsRequirement(account, jobAccess.release) &&
          <Button type="button" size="sm" variant="outline" disabled={locked} onClick={() => edit({ kind: "release", reservation })}>Release</Button>}
        {active && stillReserved && meetsRequirement(account, jobAccess.reallocate) &&
          <Button type="button" size="sm" variant="outline" disabled={locked} onClick={() => edit({ kind: "reallocate", reservation })}>Reallocate</Button>}
      </div>
    } },
    ...([
      ["allocatedQuantity", "Allocated"], ["releasedQuantity", "Released"], ["consumedQuantity", "Consumed"],
    ] as const).map(([key, label]): InventoryColumn<JobReservationDto> => ({
      id: key, header: label, cell: ({ row }) => <Quantity value={row.original[key]} unit={row.original.material.unitSymbol} />,
    })),
    { id: "createdAt", header: "Reserved on", cell: ({ row }) => <Timestamp value={row.original.createdAt} /> },
  ]

  return <>
    <PageHeader title="Reservations" description={view && `Job card ${view.jobCardReference}`}
      actions={<>{view && <JobStatus status={view.status} />}<BackToJobs jobId={id} /></>} />
    <JobNavigation id={id} />
    <ReservationResult id={id} requirements={view?.requirements ?? []} state={operation.state} />
    {editor && meetsRequirement(account, jobAccess[editor.selection.kind]) && <ReservationForm
      key={editor.selection.kind === "reserve" ? `reserve-${editor.selection.requirementId}`
        : `${editor.selection.kind}-${editor.selection.reservation.id}`}
      initial={editor.snapshot} selection={editor.selection} parameters={editor.parameters} onClose={() => setEditor(undefined)} />}
    {view && !query.isError && <JobCard title="Approved material commitments"
      detail={view.status === "completed" || view.status === "cancelled" ? "Historical commitments for this job."
        : "Later receipts enter free stock. Use an explicit reservation to allocate them to the job."}>
      {view.hasApprovedRequirements
        ? <Commitments lines={view.requirements} canReserve={active && meetsRequirement(account, jobAccess.reserve)}
          locked={locked} reserve={(requirementId) => edit({ kind: "reserve", requirementId })} />
        : <p className="text-sm text-muted-foreground">No approved material requirements.</p>}
    </JobCard>}
    <InventoryTable caption="Reservations" columns={columns} result={view?.reservations} loading={query.isPending}
      refreshing={query.isFetching} error={query.error} filters={filters} search={false} sortable={sorts}
      rowKey={(row) => row.id} minimumWidth="min-w-172" refresh={() => void query.refetch()}
      filtered={!!(requirementId || materialId || onlyOutstanding)} clearFilters={() => filters.clear(noFilters)}
      emptyDescription="Allocations appear here after stock is reserved."
      additionalFilters={<>
        {view && !query.isError && view.requirements.length > 0 && <>
          <ListFilter label="Requirement" value={requirementId ?? "all"} choices={[
            ["all", "All requirements"], ...view.requirements.map((line) =>
              [line.requirementId, `${line.material.code} · ${line.material.name}`] as const),
            ...(requirementId && !view.requirements.some((line) => line.requirementId === requirementId)
              ? [[requirementId, "Selected requirement"] as const] : []),
          ]} onChange={(value) => filters.setFilter("requirementId", value)} />
          <ListFilter label="Material" value={materialId ?? "all"} choices={[
            ["all", "All materials"], ...view.requirements.map((line) =>
              [line.material.materialId, `${line.material.code} · ${line.material.name}`] as const),
            ...(materialId && !view.requirements.some((line) => line.material.materialId === materialId)
              ? [[materialId, "Selected material"] as const] : []),
          ]} onChange={(value) => filters.setFilter("materialId", value)} />
        </>}
        <ListFilter label="Reservation balance" value={onlyOutstanding ?? "all"} choices={balanceChoices}
          onChange={(value) => filters.setFilter("onlyOutstanding", value)} />
      </>} />
    {history && !query.isError && <ReservationHistory key={history.id} jobId={id} reservation={history} close={closeHistory} />}
  </>
}

function Commitments({ lines, canReserve, locked, reserve }: {
  lines: JobRequirementCommitmentDto[]; canReserve: boolean; locked: boolean; reserve: (id: string) => void
}) {
  const available = lines.some((line) => line.currentAvailableDisclosed)
  return <JobTable label="Commitments by material" className="min-w-175">
    <TableHeader className="bg-muted/50"><TableRow>
      <TableHead scope="col">Material</TableHead>
      {quantities.map(([key, label]) => <TableHead key={key} scope="col">{label}</TableHead>)}
      {available && <TableHead scope="col">Free stock</TableHead>}
      {canReserve && <TableHead scope="col"><span className="sr-only">Actions</span></TableHead>}
    </TableRow></TableHeader>
    <TableBody>{lines.map((line) => <TableRow key={line.requirementId}>
      <TableCell><MaterialName material={line.material} /></TableCell>
      {quantities.map(([key]) => <TableCell key={key}><Quantity value={line[key]} unit={line.material.unitSymbol} /></TableCell>)}
      {available && <TableCell><Quantity value={line.currentAvailableDisclosed ? line.currentAvailable : null} unit={line.material.unitSymbol}
        absent={line.currentAvailableDisclosed ? "Unavailable" : "Not disclosed"} /></TableCell>}
      {canReserve && <TableCell>{line.material.active && line.material.openingEstablished && !isZeroQuantity(line.unallocatedDemand) &&
        <Button type="button" variant="outline" size="sm" disabled={locked} onClick={() => reserve(line.requirementId)}>Reserve stock</Button>}</TableCell>}
    </TableRow>)}</TableBody>
  </JobTable>
}

function ReservationHistory({ jobId, reservation, close }: { jobId: string; reservation: JobReservationDto; close: () => void }) {
  const { account, scope } = useVerifiedStaff()
  const [page, setPage] = useState(1)
  const closeButton = useRef<HTMLButtonElement>(null)
  const history = useQuery(reservationEvents(scope, jobId, reservation.id, { page, pageSize, sort: "recordedAt", direction: "asc" }))
  const end = Math.min(maximumPage, Math.max(1, Math.ceil((history.data?.totalCount ?? 0) / pageSize)))
  useEffect(() => { closeButton.current?.focus() }, [])
  return <JobCard title="Reservation events" detail={`${reservation.material.code} · ${reservation.material.name}`}
    actions={<Button ref={closeButton} variant="outline" size="sm" onClick={close}>Close history</Button>}>
    {history.isPending ? <LoadingState label="Loading reservation events…" /> : history.isError
      ? <ReadFailure error={history.error} retry={() => void history.refetch()} /> : <>
        {history.data.items.length === 0 ? <p className="text-sm">No events on this page.</p>
          : <JobTable label="Reservation event history" className="min-w-148">
            <TableHeader className="bg-muted/50"><TableRow>{["Event", "Quantity", "Recorded by", "Effective date", "Recorded", "Reason"]
              .map((label) => <TableHead key={label} scope="col">{label}</TableHead>)}</TableRow></TableHeader>
            <TableBody>{history.data.items.map((event) => <TableRow key={event.id}>
              <TableCell className="capitalize">{event.kind}
                {event.issueMovementId && canReadStockHistory(account) && <div><RecordLink to={movementPath(event.issueMovementId)}>Issue movement</RecordLink></div>}
              </TableCell>
              <TableCell><Quantity value={event.quantity} unit={reservation.material.unitSymbol} /></TableCell>
              <TableCell className="max-w-56 whitespace-normal wrap-break-word">{event.actorDisplayName}</TableCell>
              <TableCell>{event.effectiveDate}</TableCell>
              <TableCell><Timestamp value={event.recordedAt} /></TableCell>
              <TableCell className="max-w-64 whitespace-pre-wrap wrap-break-word">{event.reason ?? "—"}</TableCell>
            </TableRow>)}</TableBody>
          </JobTable>}
        <nav aria-label="Reservation event pages" className="flex flex-wrap items-center gap-3 text-xs">
          <Button size="sm" variant="outline" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous events</Button>
          <span>Page {page} of {end}</span>
          <Button size="sm" variant="outline" disabled={page >= end} onClick={() => setPage(page + 1)}>Next events</Button>
        </nav>
      </>}
  </JobCard>
}

function ReservationResult({ id, state, requirements }: {
  id: string; state: ReturnType<typeof useBusinessOperation>["state"]; requirements: JobRequirementCommitmentDto[]
}) {
  if (state.phase !== "committed" && state.phase !== "replayed") return null
  const reallocation = state.action === jobActions.reallocate ? zReallocateJobStockResponse.safeParse(state.result).data : undefined
  const movement = state.action === jobActions.reserve || state.action === jobActions.release
    ? zReleaseJobReservationResponse.safeParse(state.result).data : undefined
  const transfer = reallocation && [reallocation.sourceJobId, reallocation.destinationJobId].includes(id) ? reallocation : undefined
  const local = movement?.jobId === id ? movement : undefined
  if (!transfer && !local) return null
  const result = transfer ?? local!
  const lines = transfer ? [...transfer.released, ...transfer.allocated] : local!.reservations
  const materials = new Map(requirements.map((line) => [line.material.materialId, line.material]))
  return <JobCard title={transfer ? "Original reallocation result" : state.action === jobActions.release ? "Original release result" : "Original reservation result"}>
    <div className="flex flex-wrap items-center gap-3 text-sm">
      <Timestamp value={result.committedAt} />
      {transfer && <>
        <RecordLink to={jobPath(transfer.sourceJobId)}>Source job</RecordLink>
        <RecordLink to={jobPath(transfer.destinationJobId)}>Destination job</RecordLink>
      </>}
    </div>
    {result.reason && <p className="text-sm whitespace-pre-wrap wrap-break-word">Reason · {result.reason}</p>}
    <JobTable label="Committed reservation changes" className="min-w-92">
      <TableHeader className="bg-muted/50"><TableRow>{["Material", "Change", "Quantity", "Remaining after change"].map((label) =>
        <TableHead key={label} scope="col">{label}</TableHead>)}</TableRow></TableHeader>
      <TableBody>{lines.map((line) => {
        const material = materials.get(line.materialId)
        return <TableRow key={line.eventId}>
          <TableCell>{material ? <MaterialName material={material} /> : "Material details unavailable"}</TableCell>
          <TableCell className="capitalize">{line.eventKind}</TableCell>
          <TableCell><Quantity value={line.deltaQuantity} unit={line.unitSymbol} /></TableCell>
          <TableCell><Quantity value={line.remainingQuantity} unit={line.unitSymbol} /></TableCell>
        </TableRow>
      })}</TableBody>
    </JobTable>
  </JobCard>
}
