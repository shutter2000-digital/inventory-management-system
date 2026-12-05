import { useQueries } from "@tanstack/react-query"
import { Badge } from "@/components/ui/badge"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { catalogueDetail } from "@/features/catalogue/api"
import { isZeroQuantity } from "@/features/materials/quantity"
import type { MaterialDto, OpeningBatchDto, OpeningBatchSummaryDto, OpeningLineDto } from "@/lib/api/generated/types.gen"
import { canReadStockHistory, hasStandardMaterialScope } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath } from "@/lib/navigation/inventory-paths"

export const openingStatusLabels: Record<OpeningBatchSummaryDto["status"], string> = {
  draft: "Draft", pending: "Pending approval", posted: "Posted", rejected: "Rejected",
}

export function BatchStatus({ status }: { status: OpeningBatchSummaryDto["status"] }) {
  return <Badge variant={status === "rejected" ? "destructive" : "outline"} className={status === "pending"
    ? "border-warning/35 bg-warning/10 text-warning" : status === "posted" ? "border-success/35 bg-success/10 text-success" : undefined}>
    {openingStatusLabels[status]}
  </Badge>
}

export function StaffReference({ id }: { id: string }) {
  const { account } = useVerifiedStaff()
  return id === account.userId ? <span>{account.displayName} (you)</span> : <span className="font-mono text-xs wrap-break-word">{id}</span>
}

export function useOpeningMaterials(lines: OpeningLineDto[]) {
  const { scope, account } = useVerifiedStaff()
  const ids = [...new Set(lines.map((line) => line.materialId))]
  const granted = hasStandardMaterialScope(account)
  const results = useQueries({ queries: granted ? ids.map((id) => catalogueDetail(scope, "materials", id)) : [] })
  const materials = new Map<string, MaterialDto>()
  for (const result of results) if (result.isSuccess) materials.set(result.data.id, result.data)
  return materials
}

export function BatchEvidence({ batch }: { batch: OpeningBatchDto }) {
  return <Card>
    <CardHeader><h2 className="font-semibold">Batch evidence</h2></CardHeader>
    <CardContent>
      <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-3 [&_dd]:wrap-break-word [&_dt]:text-muted-foreground">
        <div><dt>Observation date</dt><dd><time dateTime={batch.baselineDate}>{batch.baselineDate}</time></dd></div>
        <div><dt>Source reference</dt><dd className="whitespace-pre-wrap">{batch.sourceReference}</dd></div>
        <div><dt>Revision</dt><dd className="font-mono">{batch.version}</dd></div>
        <div><dt>Prepared by</dt><dd><StaffReference id={batch.preparedBy} /></dd></div>
        <div><dt>Prepared</dt><dd><Timestamp value={batch.preparedAt} /></dd></div>
        {batch.submittedAt && <div><dt>Submitted</dt><dd><Timestamp value={batch.submittedAt} /></dd></div>}
        {batch.decidedBy && <div><dt>Decided by</dt><dd><StaffReference id={batch.decidedBy} /></dd></div>}
        {batch.decidedAt && <div><dt>Decided</dt><dd><Timestamp value={batch.decidedAt} /></dd></div>}
        {batch.signOffReference && <div><dt>Sign-off reference</dt><dd className="whitespace-pre-wrap">{batch.signOffReference}</dd></div>}
        {batch.decisionReason && <div className="sm:col-span-2 xl:col-span-3">
          <dt>Decision reason</dt><dd className="whitespace-pre-wrap">{batch.decisionReason}</dd>
        </div>}
      </dl>
    </CardContent>
  </Card>
}

export function OpeningLines({ batch, label = "Opening material lines" }: { batch: OpeningBatchDto; label?: string }) {
  const { account } = useVerifiedStaff()
  const materials = useOpeningMaterials(batch.lines)
  return <Card className="min-w-0 gap-2">
    <CardHeader><h2 className="font-semibold">{label}</h2></CardHeader>
    <CardContent className="min-w-0 px-0">
      <Table className="min-w-120" aria-label={label}
        containerProps={{ tabIndex: 0, role: "region", "aria-label": `${label} scroll area` }}>
        <TableHeader><TableRow>
          <TableHead scope="col" className="pl-4">Line</TableHead><TableHead scope="col">Material</TableHead>
          <TableHead scope="col">Base unit</TableHead><TableHead scope="col" className="text-right">Quantity</TableHead>
          <TableHead scope="col">Source row</TableHead><TableHead scope="col" className="pr-4">Evidence</TableHead>
        </TableRow></TableHeader>
        <TableBody>{batch.lines.map((line) => {
          const material = materials.get(line.materialId)
          const unit = material?.baseUnitId === line.baseUnitId ? material.unit.symbol : null
          const zero = isZeroQuantity(line.quantity)
          return <TableRow key={line.id}>
            <TableCell className="pl-4 tabular-nums">{line.lineNo}</TableCell>
            <TableCell className="min-w-28 whitespace-normal wrap-break-word">
              {material ? <><span className="block font-medium">{material.name}</span>
                <span className="text-xs text-muted-foreground">{material.code}</span></>
                : <span className="font-mono text-xs">{line.materialId}</span>}
            </TableCell>
            <TableCell className="max-w-44 whitespace-normal wrap-break-word">{unit ?? <span className="font-mono text-xs">{line.baseUnitId}</span>}</TableCell>
            <TableCell className="text-right tabular-nums">{line.quantity}</TableCell>
            <TableCell className="max-w-48 whitespace-normal wrap-break-word">{line.sourceRowReference ?? "—"}</TableCell>
            <TableCell className="pr-4">
              {line.openingMovementId && canReadStockHistory(account) ? <RecordLink to={movementPath(line.openingMovementId)}>View movement</RecordLink>
                : batch.status === "posted" && zero ? <Badge variant="outline">Verified zero</Badge>
                  : zero ? <Badge variant="outline">Explicit zero</Badge>
                    : line.openingMovementId ? <span className="text-xs text-muted-foreground">Movement recorded</span> : "—"}
            </TableCell>
          </TableRow>
        })}</TableBody>
      </Table>
    </CardContent>
  </Card>
}
