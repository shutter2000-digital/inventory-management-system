import { useQuery } from "@tanstack/react-query"
import { z } from "zod"
import { FieldControl, TextField } from "@/components/inventory/field-control"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { AddRecord, RecordLink } from "@/components/inventory/record-links"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { OptionPicker } from "@/features/catalogue/option-picker"
import type { StockControlSummaryDto } from "@/lib/api/generated/types.gen"
import { canDecidePostIssueWaste, canRequestPostIssueWaste, canDecideWriteOff, canRequestWriteOff } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementsPath } from "@/lib/navigation/inventory-paths"
import { newWriteOffPath, wasteRequestPath, writeOffPath } from "@/lib/navigation/reconciliation-paths"
import { AdjustmentStatus, adjustmentLabels, recordedQuantity, useMaterialIdentity } from "./evidence"
import { stockControlListQuery, type StockControlFamily } from "./stock-control-api"

const statuses = z.enum(["pending", "posted", "rejected", "all"])
const columns: InventoryColumn<StockControlSummaryDto>[] = [
  { id: "material", header: "Material", cell: ({ row: { original: { id, family, material } } }) => <RecordLink to={family === "writeOff" ? writeOffPath(id) : wasteRequestPath(id)}>
    {material.code} / {material.name}
  </RecordLink> },
  { accessorKey: "quantity", header: "Quantity", cell: ({ row: { original: { quantity, material } } }) =>
    <span className="whitespace-nowrap">{recordedQuantity(quantity, material.unit.precision)} {material.unit.symbol}</span> },
  { accessorKey: "status", header: "Status", cell: ({ row }) => <AdjustmentStatus status={row.original.status} /> },
  { id: "requestedBy", header: "Requested by", cell: ({ row }) => row.original.requestedBy.displayName },
  { accessorKey: "requestedAt", header: "Requested", cell: ({ row }) => <Timestamp value={row.original.requestedAt} /> },
]

const wasteColumns: InventoryColumn<StockControlSummaryDto>[] = [
  columns[0],
  { id: "job", header: "Job", cell: ({ row }) => row.original.job?.reference ?? "Unavailable" },
  ...columns.slice(1),
]

export function WriteOffListPage() {
  return <StockControlList family="writeOff" />
}

export function PostIssueWasteListPage() {
  return <StockControlList family="postIssueWaste" />
}

function StockControlList({ family }: { family: StockControlFamily }) {
  const waste = family === "postIssueWaste"
  const { scope, account } = useVerifiedStaff()
  const filters = usePagedList(["requestedAt"], "desc")
  const canRequest = waste ? canRequestPostIssueWaste(account) : canRequestWriteOff(account)
  const canReview = waste ? canDecidePostIssueWaste(account) : canDecideWriteOff(account)
  const mine = canRequest && (!canReview || filters.params.get("scope") === "mine")
  const status = statuses.safeParse(filters.params.get("status")).data ?? "pending"
  const materialId = z.uuid().safeParse(filters.params.get("materialId")).data
  const material = useMaterialIdentity(materialId)
  const rawFrom = filters.params.get("from") ?? ""
  const rawTo = filters.params.get("to") ?? ""
  const from = z.iso.date().safeParse(rawFrom).data
  const to = z.iso.date().safeParse(rawTo).data
  const fromError = rawFrom && !from ? "Enter a valid date." : undefined
  const toError = rawTo && !to ? "Enter a valid date." : from && to && from > to ? "Use a date on or after the from date." : undefined
  const valid = !fromError && !toError
  const requests = useQuery({ ...stockControlListQuery(scope, family, {
    page: filters.query.page, pageSize: filters.query.pageSize, scope: mine ? "mine" : "review",
    status: status === "all" ? undefined : status, materialId, requestedFrom: from, requestedTo: to,
  }), enabled: valid })

  return <>
    <PageHeader title={waste ? "Post-issue waste" : "Stock write-offs"} description={waste
      ? "Request and review waste against the original job issue."
      : "Request and review deductions for damage found before stock is issued."}
      actions={canRequest && (waste ? <RecordLink to={movementsPath}>Find original issue</RecordLink>
        : <AddRecord to={newWriteOffPath}>New write-off request</AddRecord>)} />
    <InventoryTable caption={waste ? "Post-issue waste requests" : "Stock write-off requests"} columns={waste ? wasteColumns : columns} rowKey={(row) => row.id}
      result={valid ? requests.data : undefined} loading={valid && requests.isPending} refreshing={requests.isFetching}
      error={valid ? requests.error : undefined} filters={filters} sortable={[]} search={false} alignEnd={["quantity"]}
      refresh={valid ? () => void requests.refetch() : undefined}
      filtered={!!(status !== "pending" || materialId || rawFrom || rawTo || filters.params.get("scope"))}
      clearFilters={() => filters.clear({ scope: undefined, status: undefined, materialId: undefined, from: undefined, to: undefined })}
      additionalFilters={<>
        {canRequest && canReview && <ListFilter label="Request scope" choices={[["review", "Review queue"], ["mine", "My requests"]]}
          value={mine ? "mine" : "review"} onChange={(value) => filters.write({ scope: value, page: undefined })} />}
        <ListFilter label={waste ? "Waste status" : "Write-off status"} choices={[...Object.entries(adjustmentLabels), ["all", "All statuses"]]}
          value={status} onChange={(value) => filters.write({ status: value, page: undefined })} />
        <div className="min-w-0 w-full sm:w-56">
          <FieldControl label="Material" id="write-off-filter-material">
            <OptionPicker kind="materials" label="Filter by material" id="write-off-filter-material"
              value={materialId ?? ""} selectedLabel={material ? `${material.code} ? ${material.name}` : materialId ? "Selected material" : undefined}
              includeArchived allowClear="All materials" onSelect={(option) => filters.write({ materialId: option?.id, page: undefined })} />
          </FieldControl>
        </div>
        <TextField type="date" id="write-off-from" label="From date (Colombo)" error={fromError} value={rawFrom}
          onChange={(event) => filters.write({ from: event.target.value, page: undefined })} />
        <TextField type="date" id="write-off-to" label="To date (Colombo)" error={toError} value={rawTo}
          onChange={(event) => filters.write({ to: event.target.value, page: undefined })} />
      </>}
      emptyDescription="No requests match these filters." />
  </>
}
