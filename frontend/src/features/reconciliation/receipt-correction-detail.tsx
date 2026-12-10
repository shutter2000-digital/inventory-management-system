import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useParams } from "react-router"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { movementQuery } from "@/features/stock/api"
import type { ReceiptCorrectionDto } from "@/lib/api/generated/types.gen"
import { canRequestReceiptCorrection } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath, postingPath } from "@/lib/navigation/inventory-paths"
import { newReceiptCorrectionPath, receiptCorrectionsPath } from "@/lib/navigation/reconciliation-paths"
import { AdjustmentStatus, BackLink, EvidenceItem, MaterialLabel, recordedQuantity } from "./evidence"
import { decideReceiptCorrection, receiptCorrectionQuery } from "./receipt-correction-api"
import { StockControlDecision } from "./stock-control-decision"

export function ReceiptCorrectionDetailPage() {
  const { scope } = useVerifiedStaff()
  const id = z.uuid().safeParse(useParams().correctionId).data
  const request = useQuery({ ...receiptCorrectionQuery(scope, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Receipt correction evidence" actions={<BackLink to={receiptCorrectionsPath}>Receipt corrections</BackLink>} />
    {!id || request.isError ? <ReadFailure error={request.error} retry={id ? () => void request.refetch() : undefined} />
      : request.isPending ? <LoadingState label="Loading receipt correction..." />
      : <CorrectionRecord key={id} record={request.data} refreshing={request.isFetching} refresh={async () => (await request.refetch()).isSuccess} />}
  </>
}

function CorrectionRecord({ record, refreshing, refresh }: {
  record: ReceiptCorrectionDto; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { scope, account } = useVerifiedStaff()
  const [committed, setCommitted] = useState<ReceiptCorrectionDto>()
  const review = committed ?? record
  const { summary, currentTarget, decision } = review
  const source = useQuery(movementQuery(scope, summary.movementId))
  const original = source.isSuccess && source.data.kind === "receipt" && source.data.baseUnitId === review.baseUnitId
    ? source.data : undefined
  const amount = (value: string) => {
    const quantity = currentTarget ? recordedQuantity(value, Number(currentTarget.precision)) : value
    return original ? `${quantity} ${original.unit}` : quantity
  }

  return <>
    <Card>
      <CardHeader>
        <div className="flex flex-wrap items-center justify-between gap-2">
          <MaterialLabel materialId={summary.materialId} baseUnitId={review.baseUnitId} />
          <AdjustmentStatus status={summary.status} />
        </div>
      </CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <EvidenceItem name="Requested deduction">{amount(summary.quantity)}</EvidenceItem>
          <EvidenceItem name="Requested by"><StaffReference id={summary.requestedBy} /></EvidenceItem>
          <EvidenceItem name="Requested"><Timestamp value={summary.requestedAt} /></EvidenceItem>
          <EvidenceItem name="Delivery evidence reference">{review.evidence.reference}</EvidenceItem>
          <EvidenceItem name="Physical reconciliation reference">{review.reconciliationReference}</EvidenceItem>
          <EvidenceItem name="Request reason">{review.reason}</EvidenceItem>
          <EvidenceItem name="On hand when requested">{amount(review.reviewedOnHand)}</EvidenceItem>
          <EvidenceItem name="Reserved when requested">{amount(review.reviewedReserved)}</EvidenceItem>
          {currentTarget && <>
            <EvidenceItem name="Remaining uncorrected">{amount(currentTarget.remainingCorrectionQuantity)}</EvidenceItem>
            <EvidenceItem name="Currently available">{amount(currentTarget.available)}</EvidenceItem>
          </>}
        </dl>
        {source.isPending && <LoadingState label="Loading original receipt..." />}
        {source.isError && <ReadFailure error={source.error} retry={() => void source.refetch()} />}
        <div className="flex flex-wrap gap-2">
          <RecordLink to={movementPath(summary.movementId)}>View original receipt movement</RecordLink>
          {original && <RecordLink to={postingPath(original.postingId)}>View original posting</RecordLink>}
        </div>
      </CardContent>
    </Card>
    {decision && <Card>
      <CardHeader><h2 className="font-semibold">Recorded decision</h2></CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <EvidenceItem name="Decided by"><StaffReference id={decision.actorId} /></EvidenceItem>
          <EvidenceItem name="Decided"><Timestamp value={decision.recordedAt} /></EvidenceItem>
          <EvidenceItem name="Decision reason">{decision.reason}</EvidenceItem>
          {summary.status === "rejected" && <EvidenceItem name="Stock effect">Stock unchanged</EvidenceItem>}
          {decision.quantityDelta !== null && <EvidenceItem name="Quantity change">{amount(decision.quantityDelta)}</EvidenceItem>}
          {decision.onHandAfter !== null && <EvidenceItem name="On hand after posting">{amount(decision.onHandAfter)}</EvidenceItem>}
          {decision.reservedAfter !== null && <EvidenceItem name="Reserved after posting">{amount(decision.reservedAfter)}</EvidenceItem>}
          {decision.availableAfter !== null && <EvidenceItem name="Available after posting">{amount(decision.availableAfter)}</EvidenceItem>}
        </dl>
        <div className="flex flex-wrap gap-2">
          {decision.postingId && <RecordLink to={postingPath(decision.postingId)}>View correction posting</RecordLink>}
          {decision.movementId && <RecordLink to={movementPath(decision.movementId)}>View correction movement</RecordLink>}
          {summary.status === "rejected" && summary.requestedBy === account.userId && canRequestReceiptCorrection(account) &&
            <RecordLink to={newReceiptCorrectionPath(summary.movementId)}>Review receipt again</RecordLink>}
        </div>
      </CardContent>
    </Card>}
    <StockControlDecision family="receiptCorrection" record={review} refreshing={refreshing} refresh={refresh}
      correctionAmount={original ? amount(summary.quantity) : undefined} command={decideReceiptCorrection} onCommitted={setCommitted} />
  </>
}