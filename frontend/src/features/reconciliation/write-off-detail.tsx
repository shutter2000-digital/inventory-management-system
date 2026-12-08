import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { canReadStockHistory, canRequestWriteOff } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath, postingPath } from "@/lib/navigation/inventory-paths"
import { newWriteOffPath, writeOffPath, writeOffsPath } from "@/lib/navigation/reconciliation-paths"
import { AdjustmentStatus, BackLink, EvidenceItem, recordedQuantity } from "./evidence"
import { decideWriteOff, writeOffQuery, type WriteOff } from "./stock-control-api"
import { StockControlDecision } from "./stock-control-decision"

export function WriteOffDetailPage() {
  const { scope } = useVerifiedStaff()
  const id = z.uuid().safeParse(useParams().writeOffId).data
  const request = useQuery({ ...writeOffQuery(scope, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Write-off evidence" actions={<BackLink to={writeOffsPath}>Stock write-offs</BackLink>} />
    {!id || request.isError ? <ReadFailure error={request.error} retry={id ? () => void request.refetch() : undefined} />
      : request.isPending ? <LoadingState label="Loading write-off evidence..." />
      : <WriteOffRecord key={id} record={request.data} refreshing={request.isFetching} refresh={async () => (await request.refetch()).isSuccess} />}
  </>
}

function WriteOffRecord({ record, refreshing, refresh }: {
  record: WriteOff; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { account } = useVerifiedStaff()
  const [committed, setCommitted] = useState<WriteOff>()
  const review = committed ?? record
  const { summary, reviewedBasis, effect, decision } = review
  const { symbol, precision } = summary.material.unit
  const quantity = (value: string, signed = false) => `${recordedQuantity(value, precision, signed)} ${symbol}`
  const own = summary.requestedBy.id === account.userId
  return <>
    <Card>
      <CardHeader className="gap-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="font-semibold">{summary.material.code} / {summary.material.name}</h2>
          <AdjustmentStatus status={summary.status} />
        </div>
      </CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <EvidenceItem name="Damaged quantity">{quantity(summary.quantity)}</EvidenceItem>
          <EvidenceItem name="Inspection reference">{review.evidence.reference}</EvidenceItem>
          <EvidenceItem name="Requested by">{summary.requestedBy.displayName}</EvidenceItem>
          <EvidenceItem name="Requested"><Timestamp value={summary.requestedAt} /></EvidenceItem>
          <EvidenceItem name="Inspection note">{reviewedBasis?.inspectionNote ?? "Unavailable"}</EvidenceItem>
          <EvidenceItem name="Request reason">{review.reason}</EvidenceItem>
        </dl>
        {reviewedBasis && <section className="space-y-2 border-t pt-4">
          <h3 className="text-sm font-medium">Stock at the recorded inspection</h3>
          <dl className="grid grid-cols-3 gap-3 text-sm">
            <EvidenceItem name="On hand">{quantity(reviewedBasis.onHand)}</EvidenceItem>
            <EvidenceItem name="Reserved">{quantity(reviewedBasis.reserved)}</EvidenceItem>
            <EvidenceItem name="Available">{quantity(reviewedBasis.available)}</EvidenceItem>
          </dl>
        </section>}
        {review.supersedesRequestId && <RecordLink to={writeOffPath(review.supersedesRequestId)}>View preceding request</RecordLink>}
      </CardContent>
    </Card>
    {decision && <Card>
      <CardHeader><h2 className="font-semibold">Recorded decision</h2></CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <EvidenceItem name="Decided by">{decision.decidedBy.displayName}</EvidenceItem>
          <EvidenceItem name="Decided"><Timestamp value={decision.decidedAt} /></EvidenceItem>
          <EvidenceItem name="Decision reason">{decision.reason}</EvidenceItem>
          <EvidenceItem name="Stock effect">{effect ? quantity(effect.quantityDelta, true) : "Stock unchanged"}</EvidenceItem>
          {effect && <>
            <EvidenceItem name="On hand after posting">{quantity(effect.onHand)}</EvidenceItem>
            <EvidenceItem name="Available after posting">{quantity(effect.available)}</EvidenceItem>
          </>}
        </dl>
        {effect && canReadStockHistory(account) && <div className="flex flex-wrap gap-4">
          <RecordLink to={postingPath(effect.postingId)}>View stock posting</RecordLink>
          <RecordLink to={movementPath(effect.movementId)}>View stock movement</RecordLink>
        </div>}
        {summary.status === "rejected" && own && canRequestWriteOff(account) && <Button asChild variant="outline">
          <Link to={`${newWriteOffPath}?supersedes=${summary.id}`}>New request after fresh inspection</Link>
        </Button>}
      </CardContent>
    </Card>}
    <StockControlDecision family="writeOff" record={review} refreshing={refreshing} refresh={refresh}
      command={decideWriteOff} onCommitted={setCommitted} />
  </>
}
