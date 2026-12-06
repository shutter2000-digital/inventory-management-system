import { useQuery } from "@tanstack/react-query"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { AddRecord, RecordLink } from "@/components/inventory/record-links"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import type { OpeningBatchSummaryDto } from "@/lib/api/generated/types.gen"
import { zOpeningBatchSummaryDto } from "@/lib/api/generated/zod.gen"
import { hasPermission, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { batchPath, openingPath } from "@/lib/navigation/inventory-paths"
import { batchesQuery } from "./api"
import { StaffReference } from "@/components/inventory/staff-reference"
import { BatchStatus, openingStatusLabels } from "./batch-evidence"

const sorts = ["preparedAt"] as const
const choices = [["all", "All batch states"] as const, ...Object.entries(openingStatusLabels)]
const columns: InventoryColumn<OpeningBatchSummaryDto>[] = [
  { accessorKey: "sourceReference", header: "Source reference",
    cell: ({ row }) => <RecordLink to={batchPath(row.original.id)}>{row.original.sourceReference}</RecordLink> },
  { accessorKey: "baselineDate", header: "Observation date" },
  { accessorKey: "status", header: "Status", cell: ({ row }) => <BatchStatus status={row.original.status} /> },
  { accessorKey: "preparedBy", header: "Prepared by", cell: ({ row }) => <StaffReference id={row.original.preparedBy} /> },
  { accessorKey: "preparedAt", header: "Prepared", cell: ({ row }) => <Timestamp value={row.original.preparedAt} /> },
  { accessorKey: "submittedAt", header: "Submitted", cell: ({ row }) => row.original.submittedAt ? <Timestamp value={row.original.submittedAt} /> : "—" },
  { id: "decision", header: "Decided", cell: ({ row }) => row.original.decidedAt ? <Timestamp value={row.original.decidedAt} /> : "—" },
]

export function BatchesPage() {
  const { scope, account } = useVerifiedStaff()
  const filters = usePagedList(sorts, "desc")
  const status = zOpeningBatchSummaryDto.shape.status.safeParse(filters.params.get("status")).data
  const { page, pageSize, sort, direction } = filters.query
  const batches = useQuery(batchesQuery(scope, { page, pageSize, sort, direction, status }))
  return <>
    <PageHeader title="Opening stock" description="Prepare and independently approve a one-time starting balance for each material."
      actions={hasPermission(account, p.openingPrepare) && <AddRecord to={`${openingPath}/new`}>New opening batch</AddRecord>} />
    <InventoryTable caption="Opening batches" columns={columns} rowKey={(row) => row.id} minimumWidth="min-w-200"
      result={batches.data} loading={batches.isPending} refreshing={batches.isFetching} error={batches.error}
      filters={filters} sortable={sorts} search={false} refresh={() => void batches.refetch()}
      filtered={!!status} clearFilters={() => filters.clear({ status: undefined })}
      additionalFilters={<ListFilter label="Batch status" choices={choices} value={status ?? "all"}
        onChange={(value) => filters.setFilter("status", value)} />}
      emptyDescription="Opening drafts and submitted batches appear here." />
  </>
}
