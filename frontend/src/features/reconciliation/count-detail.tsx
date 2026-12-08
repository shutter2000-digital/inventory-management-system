import { useQuery } from "@tanstack/react-query"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { isZeroQuantity } from "@/features/materials/quantity"
import { zRecordStockCountResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { meetsRequirement, reconciliationAccess } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { countsPath, materialAdjustmentsPath, requestAdjustmentPath } from "@/lib/navigation/reconciliation-paths"
import { countQuery, reconciliationActions } from "./api"
import { BackLink, CommittedEvidence, CountEvidence } from "./evidence"

export function CountDetailPage() {
  const id = z.uuid().safeParse(useParams().countId).data
  const { scope, account } = useVerifiedStaff()
  const query = useQuery({ ...countQuery(scope, id ?? "unselected"), enabled: !!id })
  const { state } = useBusinessOperation()
  const committed = (state.phase === "committed" || state.phase === "replayed") && state.action === reconciliationActions.record
    && zRecordStockCountResponse.safeParse(state.result).data?.id === id ? state : undefined
  const count = query.isSuccess ? query.data : undefined
  const discrepancy = count && !isZeroQuantity(count.difference)
  return <>
    <PageHeader title="Count evidence" actions={<BackLink to={countsPath}>Counts</BackLink>} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : !count ? <LoadingState label="Loading count evidence…" /> : <>
        {committed ? <CommittedEvidence title={committed.phase === "replayed" ? "Original count confirmed" : "Physical count recorded"}
          operationId={committed.id}>
          <p>The observation was recorded. On-hand stock and reservations were unchanged.</p>
        </CommittedEvidence> : <Alert>
          <AlertTitle>{discrepancy ? "Discrepancy recorded" : "Count matches expected stock"}</AlertTitle>
          <AlertDescription>Recording a physical count leaves on-hand stock and reservations unchanged.</AlertDescription>
        </Alert>}
        <CountEvidence count={count} />
        <div className="flex flex-wrap gap-2">
          {discrepancy && meetsRequirement(account, reconciliationAccess.request) && <Button asChild>
            <Link to={requestAdjustmentPath(count.id)}>Request adjustment</Link>
          </Button>}
          {meetsRequirement(account, reconciliationAccess.adjustments) && <Button asChild variant="outline">
            <Link to={materialAdjustmentsPath(count.materialId)}>Adjustment history</Link>
          </Button>}
        </div>
      </>}
  </>
}
