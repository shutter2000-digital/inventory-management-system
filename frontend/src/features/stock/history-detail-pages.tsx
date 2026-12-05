import { useQuery } from "@tanstack/react-query"
import { Link, useParams } from "react-router"
import { ArrowLeft } from "lucide-react"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { LifecycleBadge } from "@/components/inventory/status-badge"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { recordPath, supplierSummaryQuery } from "@/features/catalogue/api"
import type { StockMovementDto } from "@/lib/api/generated/types.gen"
import { canReadStockDetail, hasPermission, meetsRequirement, openingAccess, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancePath, batchPath, movementPath, movementsPath, postingPath } from "@/lib/navigation/inventory-paths"
import { movementQuery, postingQuery } from "./api"
import { MovementKind, SignedQuantity } from "./movement-values"

export function PostingDetailPage() {
  const id = z.uuid().safeParse(useParams().postingId).data
  const { scope } = useVerifiedStaff()
  const query = useQuery({ ...postingQuery(scope, id ?? "unselected"), enabled: !!id })
  const posting = query.isSuccess ? query.data : undefined
  return <>
    <PageHeader title="Posting details" actions={<HistoryBack />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading posting…" /> : null}
    {posting && <>
      <HistoryEvidence id={posting.id} kind={posting.kind} effectiveDate={posting.effectiveDate} recordedAt={posting.recordedAt}
        actor={posting.actor.displayName} supplierId={posting.supplierId} reference={posting.deliveryReference}
        reason={posting.reason} openingBatchId={posting.openingBatchId} />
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
              <TableCell className="pr-4"><RecordLink to={movementPath(row.id)}>View movement</RecordLink></TableCell>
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
            <div><dt>Historical unit ID</dt><dd className="font-mono">{row.baseUnitId}</dd></div>
            <div><dt>Physical revision</dt><dd className="font-mono">{row.physicalVersion}</dd></div>
            <div><dt>Posting line</dt><dd>{row.lineNo}</dd></div>
            {row.openingLineId && <div><dt>Opening line</dt><dd className="font-mono">{row.openingLineId}</dd></div>}
          </dl>
          <div className="flex flex-wrap gap-2">
            {canReadStockDetail(account) && <Button asChild variant="outline"><Link to={balancePath(row.materialId)}>View balance</Link></Button>}
            <Button asChild variant="outline"><Link to={`${movementsPath}?material=${row.materialId}`}>View material history</Link></Button>
          </div>
        </CardContent>
      </Card>
      <HistoryEvidence id={row.id} kind={row.kind} effectiveDate={row.effectiveDate} recordedAt={row.recordedAt}
        actor={row.actor.displayName} supplierId={row.supplierId} reference={row.reference} reason={row.reason}
        openingBatchId={row.openingBatchId} movement />
    </>}
  </>
}

function HistoryBack() {
  return <Button asChild variant="outline"><Link to={movementsPath}><ArrowLeft aria-hidden="true" />Stock movements</Link></Button>
}

function HistoryEvidence({ id, kind, effectiveDate, recordedAt, actor, supplierId, reference, reason, openingBatchId, movement }: {
  id: string; kind: StockMovementDto["kind"]; effectiveDate: string; recordedAt: string; actor: string
  supplierId: string | null; reference: string | null; reason: string | null; openingBatchId: string | null; movement?: boolean
}) {
  const { account, scope } = useVerifiedStaff()
  const suppliers = hasPermission(account, p.suppliersRead)
  const supplier = useQuery({ ...supplierSummaryQuery(scope, supplierId ?? "unselected"), enabled: suppliers && !!supplierId })
  return <Card>
    <CardHeader><h2 className="font-semibold">Record and source</h2></CardHeader>
    <CardContent>
      <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-3 [&_dd]:wrap-break-word [&_dt]:text-muted-foreground">
        <div><dt>{movement ? "Movement ID" : "Posting ID"}</dt><dd className="font-mono">{id}</dd></div>
        <div><dt>Kind</dt><dd><MovementKind kind={kind} /></dd></div>
        <div><dt>Effective date</dt><dd><time dateTime={effectiveDate}>{effectiveDate}</time></dd></div>
        <div><dt>Recorded</dt><dd><Timestamp value={recordedAt} /></dd></div>
        <div><dt>Recorded by</dt><dd>{actor}</dd></div>
        {kind === "receipt" && (suppliers ? <>
          <div><dt>Supplier</dt><dd>{supplierId ? <>
            <RecordLink to={recordPath("suppliers", supplierId)}>{supplier.data?.name ?? supplierId}</RecordLink>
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
            : <span className="font-mono">{openingBatchId}</span>}
        </dd></div>}
      </dl>
    </CardContent>
  </Card>
}
