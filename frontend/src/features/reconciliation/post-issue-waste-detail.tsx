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
import { canRequestPostIssueWaste, canRequestWasteReplacement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { newWasteReplacementPath } from "@/lib/navigation/job-paths"
import { newWasteRequestPath, postIssueWastePath, wasteRequestPath } from "@/lib/navigation/reconciliation-paths"
import { AdjustmentStatus, BackLink, EvidenceItem, recordedQuantity } from "./evidence"
import { WasteCapacity, WasteSourceLinks } from "./post-issue-waste-evidence"
import { decideWaste, wasteRequestQuery, type PostIssueWaste } from "./stock-control-api"
import { StockControlDecision } from "./stock-control-decision"

export function PostIssueWasteDetailPage() {
  const { scope } = useVerifiedStaff()
  const id = z.uuid().safeParse(useParams().wasteId).data
  const request = useQuery({ ...wasteRequestQuery(scope, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Post-issue waste evidence" actions={<BackLink to={postIssueWastePath}>Post-issue waste</BackLink>} />
    {!id || request.isError ? <ReadFailure error={request.error} retry={id ? () => void request.refetch() : undefined} />
      : request.isPending ? <LoadingState label="Loading post-issue waste evidence..." />
      : <WasteRecord key={id} record={request.data} refreshing={request.isFetching} refresh={async () => (await request.refetch()).isSuccess} />}
  </>
}

function WasteRecord({ record, refreshing, refresh }: {
  record: PostIssueWaste; refreshing: boolean; refresh: () => Promise<boolean>
}) {
  const { account } = useVerifiedStaff()
  const [committed, setCommitted] = useState<PostIssueWaste>()
  const review = committed ?? record
  const { summary, reviewedBasis, decision, effect } = review
  const { precision, symbol } = summary.material.unit
  const own = summary.requestedBy.id === account.userId

  return <>
    <Card>
      <CardHeader>
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="font-semibold">{summary.material.code} / {summary.material.name}</h2>
          <AdjustmentStatus status={summary.status} />
        </div>
      </CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <EvidenceItem name="Requested waste">{recordedQuantity(summary.quantity, precision)} {symbol}</EvidenceItem>
          <EvidenceItem name="Inspection reference">{review.evidence.reference}</EvidenceItem>
          <EvidenceItem name="Requested by">{summary.requestedBy.displayName}</EvidenceItem>
          <EvidenceItem name="Requested"><Timestamp value={summary.requestedAt} /></EvidenceItem>
          <EvidenceItem name="Verification note">{reviewedBasis?.verificationNote ?? "Unavailable"}</EvidenceItem>
          <EvidenceItem name="Request reason">{review.reason}</EvidenceItem>
        </dl>
        {reviewedBasis && <section className="space-y-3 border-t pt-4">
          <h3 className="text-sm font-medium">Disposition capacity at verification</h3>
          <WasteCapacity capacity={reviewedBasis.capacity} material={summary.material} />
          <WasteSourceLinks issueId={reviewedBasis.issueMovementId} job={summary.job} />
        </section>}
        {review.supersedesRequestId && <RecordLink to={wasteRequestPath(review.supersedesRequestId)}>View preceding request</RecordLink>}
      </CardContent>
    </Card>
    {decision && <Card>
      <CardHeader><h2 className="font-semibold">Recorded decision</h2></CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <EvidenceItem name="Decided by">{decision.decidedBy.displayName}</EvidenceItem>
          <EvidenceItem name="Decided"><Timestamp value={decision.decidedAt} /></EvidenceItem>
          <EvidenceItem name="Decision reason">{decision.reason}</EvidenceItem>
          <EvidenceItem name="Stock effect">Physical stock unchanged</EvidenceItem>
          {effect && <>
            <EvidenceItem name="Waste recorded">{recordedQuantity(effect.quantity, precision)} {symbol}</EvidenceItem>
            <EvidenceItem name="Effective date">{effect.effectiveDate}</EvidenceItem>
          </>}
        </dl>
        {effect && <section className="space-y-2 border-t pt-4">
          <h3 className="text-sm font-medium">Disposition capacity after approval</h3>
          <WasteCapacity capacity={effect.capacity} material={summary.material} />
          {summary.status === "posted" && summary.job && canRequestWasteReplacement(account) &&
            <Button asChild variant="outline"><Link to={newWasteReplacementPath(summary.job.id, effect.dispositionId)}>
              Request replacement
            </Link></Button>}
        </section>}
        {summary.status === "rejected" && reviewedBasis && own && canRequestPostIssueWaste(account) &&
          <Button asChild variant="outline">
            <Link to={`${newWasteRequestPath(reviewedBasis.issueMovementId)}?supersedes=${summary.id}`}>New request after fresh verification</Link>
          </Button>}
      </CardContent>
    </Card>}
    <StockControlDecision family="postIssueWaste" record={review} refreshing={refreshing} refresh={refresh}
      command={decideWaste} onCommitted={setCommitted} />
  </>
}
