import { useQuery } from "@tanstack/react-query"
import { z } from "zod"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import type { ReceiptCorrectionSummaryDto } from "@/lib/api/generated/types.gen"
import { canDecideReceiptCorrection, canRequestReceiptCorrection } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementsPath } from "@/lib/navigation/inventory-paths"
import { receiptCorrectionPath } from "@/lib/navigation/reconciliation-paths"
import { AdjustmentStatus, adjustmentLabels, useMaterialIdentity } from "./evidence"
import { receiptCorrectionListQuery } from "./receipt-correction-api"

const statuses = z.enum(["pending", "posted", "rejected", "all"])
const columns: InventoryColumn<ReceiptCorrectionSummaryDto>[] = [
  { id: "material", header: "Receipt correction", cell: ({ row }) => <RequestLink request={row.original} /> },
  { accessorKey: "status", header: "Status", cell: ({ row }) => <AdjustmentStatus status={row.original.status} /> },
  { id: "requestedBy", header: "Requested by", cell: ({ row }) => <StaffReference id={row.original.requestedBy} /> },
  { accessorKey: "requestedAt", header: "Requested", cell: ({ row }) => <Timestamp value={row.original.requestedAt} /> },
]

function RequestLink({ request }: { request: ReceiptCorrectionSummaryDto }) {
  const material = useMaterialIdentity(request.materialId)
  return <RecordLink to={receiptCorrectionPath(request.id)}>
    {material ? `${material.code} / ${material.name}` : `Request ${request.id.slice(0, 8)}`}
  </RecordLink>
}

export function ReceiptCorrectionListPage() {
  const { scope, account } = useVerifiedStaff()
  const filters = usePagedList(["requestedAt"], "desc")
  const canRequest = canRequestReceiptCorrection(account)
  const canReview = canDecideReceiptCorrection(account)
  const mine = canRequest && (!canReview || filters.params.get("scope") === "mine")
  const status = statuses.safeParse(filters.params.get("status")).data ?? "pending"
  const requests = useQuery(receiptCorrectionListQuery(scope, {
    page: filters.query.page, pageSize: filters.query.pageSize, scope: mine ? "mine" : "review",
    status: status === "all" ? undefined : status,
  }))

  return <>
    <PageHeader title="Receipt corrections" description="Review requests to deduct excess stock recorded on a receipt."
      actions={canRequest && <RecordLink to={`${movementsPath}?type=receipt`}>Find a receipt</RecordLink>} />
    <InventoryTable caption="Receipt correction requests" columns={columns} rowKey={(row) => row.id}
      result={requests.data} loading={requests.isPending} refreshing={requests.isFetching}
      error={requests.error} filters={filters} sortable={[]} search={false}
      refresh={() => void requests.refetch()}
      filtered={status !== "pending" || !!filters.params.get("scope")}
      clearFilters={() => filters.clear({ scope: undefined, status: undefined })}
      additionalFilters={<>
        {canRequest && canReview && <ListFilter label="Request scope" choices={[["review", "Review queue"], ["mine", "My requests"]]}
          value={mine ? "mine" : "review"} onChange={(value) => filters.write({ scope: value, page: undefined })} />}
        <ListFilter label="Correction status" choices={[...Object.entries(adjustmentLabels), ["all", "All statuses"]]}
          value={status} onChange={(value) => filters.write({ status: value, page: undefined })} />
      </>} emptyDescription="No receipt correction requests match these filters." />
  </>
}