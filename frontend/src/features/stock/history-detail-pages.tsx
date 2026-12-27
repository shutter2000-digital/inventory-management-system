import { useQuery } from "@tanstack/react-query"
import { Link, useParams } from "react-router"
import { ArrowLeft } from "lucide-react"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { PrintRecord } from "@/components/inventory/print-record"
import { RecordLink } from "@/components/inventory/record-links"
import { LifecycleBadge } from "@/components/inventory/status-badge"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { recordPath, supplierSummaryQuery } from "@/features/catalogue/api"
import type { StockMovementDto } from "@/lib/api/generated/types.gen"
import { canReadStockDetail, canRequestReceiptCorrection, hasPermission, meetsRequirement, openingAccess, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancePath, batchPath, dispositionsPath, movementPath, movementsPath, postingPath } from "@/lib/navigation/inventory-paths"
import { newReceiptCorrectionPath } from "@/lib/navigation/reconciliation-paths"
import { jobPath, jobReservationsPath } from "@/lib/navigation/job-paths"
import { movementQuery, postingQuery } from "./api"
import { canViewIssueDispositions, issueSourceLabel } from "./issue-values"
import { MovementKind, SignedQuantity } from "./movement-values"

export function PostingDetailPage() {
  const id = z.uuid().safeParse(useParams().postingId).data
  const { account, scope } = useVerifiedStaff()
  const jobs = hasPermission(account, p.jobsRead)
  const query = useQuery({ ...postingQuery(scope, id ?? "unselected"), enabled: !!id })
  const posting = query.isSuccess ? query.data : undefined
  return <>
    <PageHeader title="Posting details" actions={<>
      <HistoryBack />
      {posting?.kind === "issue" && !query.isFetching && <PrintRecord title="Issue slip" report="movements">
        <p>Posting {posting.id}</p>
        <p>Effective {posting.effectiveDate} · Recorded <Timestamp value={posting.recordedAt} /> by {posting.actor.displayName}</p>
        {jobs && posting.issueReference && <p>Issue reference {posting.issueReference}</p>}
        <p className="my-2">Original quantities issued in recorded units. Later returns and waste appear in history.</p>
        <table className="w-full text-left">
          <thead><tr><th>Line</th><th>Material</th><th>Source</th><th>Issued</th></tr></thead>
          <tbody>{posting.movements.map(row => <tr className="break-inside-avoid border-t" key={row.id}>
            <td>{row.lineNo}</td><td>{row.materialCode} · {row.materialName}</td>
            <td>{issueSourceLabel(row, jobs)}{jobs && row.jobCardReference && <div>{row.jobCardReference}</div>}</td>
            <td>{row.quantityDelta.replace(/^-/, "")} {row.unit}</td>
          </tr>)}</tbody>
        </table>
        <p className="mt-8">Issued by ____________________  Received by ____________________  Date __________</p>
      </PrintRecord>}
    </>} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading posting…" /> : null}
    {posting && <>
      <HistoryEvidence kind={posting.kind} effectiveDate={posting.effectiveDate} recordedAt={posting.recordedAt}
        actor={posting.actor.displayName} supplierId={posting.supplierId} reference={posting.deliveryReference}
        reason={posting.reason} openingBatchId={posting.openingBatchId} issueReference={posting.issueReference} />
      <Card className="min-w-0 gap-2">
        <CardHeader>
          <h2 className="font-semibold">Recorded movements</h2>
          <p className="text-sm text-muted-foreground">Lines appear in posting order with their historical units and current material labels.</p>
        </CardHeader>
        <CardContent className="min-w-0 px-0">
          <Table className="min-w-108" aria-label="Posting movements"
            containerProps={{ tabIndex: 0, role: "region", "aria-label": "Posting movements scroll area" }}>
            <TableHeader><TableRow>
              <TableHead scope="col" className="pl-4">Line</TableHead><TableHead scope="col">Material</TableHead>
              <TableHead scope="col">Quantity</TableHead><TableHead scope="col" className="pr-4">Details</TableHead>
            </TableRow></TableHeader>
            <TableBody>{posting.movements.map((row) => <TableRow key={row.id}>
              <TableCell className="pl-4 tabular-nums">{row.lineNo}</TableCell>
              <TableCell className="max-w-72 whitespace-normal wrap-break-word"><p>{row.materialName}</p>
                <p className="text-xs text-muted-foreground">{row.materialCode}</p></TableCell>
              <TableCell><SignedQuantity value={row.quantityDelta} unit={row.unit} /></TableCell>
              <TableCell className="pr-4"><div className="flex flex-wrap gap-x-3"><RecordLink to={movementPath(row.id)}>View movement</RecordLink>
                <MovementSourceLinks row={row} /></div></TableCell>
            </TableRow>)}</TableBody>
          </Table>
        </CardContent>
      </Card>
    </>}
  </>
}

export function MovementDetailPage() {
  const id = z.uuid().safeParse(useParams().movementId).data
  const { account, scope } = useVerifiedStaff()
  const query = useQuery({ ...movementQuery(scope, id ?? "unselected"), enabled: !!id })
  const row = query.isSuccess ? query.data : undefined
  return <>
    <PageHeader title="Movement details" actions={<>
      <HistoryBack />{row && <Button asChild variant="outline"><Link to={postingPath(row.postingId)}>View posting</Link></Button>}
    </>} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading movement…" /> : null}
    {row && <>
      <Card>
        <CardContent className="space-y-3">
          <h2 className="text-lg font-semibold wrap-break-word">{row.materialName}</h2>
          <p className="text-sm text-muted-foreground">Current material label · {row.materialCode}</p>
          <p className="text-2xl"><SignedQuantity value={row.quantityDelta} unit={row.unit} /></p>
          <dl className="grid gap-3 text-sm sm:grid-cols-2 xl:grid-cols-3 [&_dd]:wrap-break-word [&_dt]:text-muted-foreground">
            <div><dt>Recorded unit</dt><dd>{row.unit}</dd></div>
            <div><dt>Posting line</dt><dd>{row.lineNo}</dd></div>
            {row.kind === "issue" && <div><dt>Issue source</dt><dd>{issueSourceLabel(row, hasPermission(account, p.jobsRead))}</dd></div>}
          </dl>
          <div className="flex flex-wrap gap-2">
            {canReadStockDetail(account) && <Button asChild variant="outline"><Link to={balancePath(row.materialId)}>View balance</Link></Button>}
            <Button asChild variant="outline"><Link to={`${movementsPath}?material=${row.materialId}`}>View material history</Link></Button>
            <MovementSourceLinks row={row} />
          </div>
          {hasPermission(account, p.jobsRead) && !!row.consumedReservations?.length &&
            <div className="space-y-1 border-t pt-3 text-sm"><h3 className="font-medium">Reservations consumed</h3>
              <ul>{row.consumedReservations.map((event, index) => <li key={event.eventId}>
                Allocation {index + 1} · {event.quantity} {row.unit}
              </li>)}</ul>
              {row.jobId && <RecordLink to={jobReservationsPath(row.jobId)}>View job reservations</RecordLink>}
            </div>}
        </CardContent>
      </Card>
      <HistoryEvidence kind={row.kind} effectiveDate={row.effectiveDate} recordedAt={row.recordedAt}
        actor={row.actor.displayName} supplierId={row.supplierId} reference={row.reference} reason={row.reason}
        openingBatchId={row.openingBatchId} />
    </>}
  </>
}

function HistoryBack() {
  return <Button asChild variant="outline"><Link to={movementsPath}><ArrowLeft aria-hidden="true" />Stock movements</Link></Button>
}

function MovementSourceLinks({ row }: { row: StockMovementDto }) {
  const { account } = useVerifiedStaff()
  return <>
    {hasPermission(account, p.jobsRead) && row.jobId &&
      <RecordLink to={jobPath(row.jobId)}>{row.jobCardReference ?? "View job"}</RecordLink>}
    {row.kind === "receipt" && canRequestReceiptCorrection(account) &&
      <RecordLink to={newReceiptCorrectionPath(row.id)}>Request receipt correction</RecordLink>}
    {canViewIssueDispositions(account, row) && <RecordLink to={dispositionsPath(row.id)}>View issue dispositions</RecordLink>}
    {row.originalMovementId && <RecordLink to={dispositionsPath(row.originalMovementId)}>Original issue dispositions</RecordLink>}
  </>
}

function HistoryEvidence({ kind, effectiveDate, recordedAt, actor, supplierId, reference, reason, openingBatchId, issueReference }: {
  kind: StockMovementDto["kind"]; effectiveDate: string; recordedAt: string; actor: string
  supplierId: string | null; reference: string | null; reason: string | null; openingBatchId: string | null
  issueReference?: string | null
}) {
  const { account, scope } = useVerifiedStaff()
  const suppliers = hasPermission(account, p.suppliersRead)
  const supplier = useQuery({ ...supplierSummaryQuery(scope, supplierId ?? "unselected"), enabled: suppliers && !!supplierId })
  return <Card>
    <CardHeader><h2 className="font-semibold">Record and source</h2></CardHeader>
    <CardContent>
      <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-3 [&_dd]:wrap-break-word [&_dt]:text-muted-foreground">
        <div><dt>Kind</dt><dd><MovementKind kind={kind} /></dd></div>
        <div><dt>Effective date</dt><dd><time dateTime={effectiveDate}>{effectiveDate}</time></dd></div>
        <div><dt>Recorded</dt><dd><Timestamp value={recordedAt} /></dd></div>
        <div><dt>Recorded by</dt><dd>{actor}</dd></div>
        {issueReference && <div><dt>Issue reference</dt><dd>{issueReference}</dd></div>}
        {kind === "receipt" && (suppliers ? <>
          <div><dt>Supplier</dt><dd>{supplierId ? <>
            <RecordLink to={recordPath("suppliers", supplierId)}>{supplier.data?.name ?? "View supplier"}</RecordLink>
            {supplier.data && <div className="flex flex-wrap items-center gap-2">
              <span>{supplier.data.code}</span><LifecycleBadge active={supplier.data.active} />
            </div>}
          </> : "Unlinked"}</dd></div>
          <div><dt>Delivery reference</dt><dd>{reference ?? "Unavailable"}</dd></div>
        </> : <div><dt>Receipt source</dt><dd>Restricted to accounts with supplier access.</dd></div>)}
        {reason && (kind !== "receipt" || suppliers) && <div><dt>{kind === "receipt" ? "Receipt notes" : "Reason or purpose"}</dt>
          <dd className="whitespace-pre-wrap">{reason}</dd></div>}
        {openingBatchId && <div><dt>Opening batch</dt><dd>
          {meetsRequirement(account, openingAccess) ? <RecordLink to={batchPath(openingBatchId)}>View opening batch</RecordLink>
            : "Opening stock recorded"}
        </dd></div>}
      </dl>
    </CardContent>
  </Card>
}
