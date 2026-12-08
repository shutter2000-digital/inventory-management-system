import { useQuery } from "@tanstack/react-query"
import { z } from "zod"
import { FieldControl, TextField } from "@/components/inventory/field-control"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { AddRecord, RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { OptionPicker } from "@/features/catalogue/option-picker"
import type { AdjustmentDto, StockCountDto } from "@/lib/api/generated/types.gen"
import { canRecordCount, hasStandardMaterialScope } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { adjustmentPath, countPath, newCountPath } from "@/lib/navigation/reconciliation-paths"
import { adjustmentsQuery, countsQuery } from "./api"
import { AdjustmentStatus, adjustmentLabels, MaterialLabel, recordedQuantity, useMaterialIdentity } from "./evidence"

const countSort = ["recordedAt"] as const
const adjustmentSort = ["requestedAt"] as const
const statuses = z.enum(["pending", "posted", "rejected", "all"])

function useReconciliationList<S extends string>(sort: readonly [S]) {
  const filters = usePagedList(sort, "desc")
  const materialId = z.uuid().safeParse(filters.params.get("materialId")).data
  const fromText = filters.params.get("from") ?? ""
  const toText = filters.params.get("to") ?? ""
  const from = z.iso.date().safeParse(fromText).data
  const to = z.iso.date().safeParse(toText).data
  const fromError = fromText && !from ? "Enter a valid date." : undefined
  const toError = toText && !to ? "Enter a valid date." : from && to && from > to ? "Use a date on or after the from date." : undefined
  const { page, pageSize, direction } = filters.query
  return {
    filters, query: { page, pageSize, sort: filters.query.sort, direction, materialId, from, to },
    fromText, toText, fromError, toError, valid: !fromError && !toError, filtered: !!(materialId || fromText || toText),
  }
}

function ReconciliationFilters({ list }: { list: ReturnType<typeof useReconciliationList> }) {
  const { account } = useVerifiedStaff()
  const materialId = list.query.materialId
  const material = useMaterialIdentity(materialId)
  return <>
    {hasStandardMaterialScope(account) && <div className="min-w-0 w-full sm:w-56">
      <FieldControl label="Material" id="reconciliation-filter-material">
        <OptionPicker kind="materials" label="Filter by material" id="reconciliation-filter-material"
          value={materialId ?? ""} selectedLabel={material ? `${material.code} · ${material.name}` : materialId ? "Selected material" : undefined}
          includeArchived allowClear="All materials"
          onSelect={(option) => list.filters.write({ materialId: option?.id, page: undefined })} />
      </FieldControl>
    </div>}
    <div className="min-w-0"><TextField id="reconciliation-from" label="From date (Colombo)" type="date"
      value={list.fromText} error={list.fromError} onChange={(e) => list.filters.write({ from: e.target.value, page: undefined })} /></div>
    <div className="min-w-0"><TextField id="reconciliation-to" label="To date (Colombo)" type="date"
      value={list.toText} error={list.toError} onChange={(e) => list.filters.write({ to: e.target.value, page: undefined })} /></div>
  </>
}

const countColumns: InventoryColumn<StockCountDto>[] = [
  { id: "material", header: "Material", cell: ({ row: { original } }) => <RecordLink to={countPath(original.id)}>
    <MaterialLabel materialId={original.materialId} baseUnitId={original.baseUnitId} />
  </RecordLink> },
  { accessorKey: "expectedOnHand", header: "Expected stock",
    cell: ({ row: { original } }) => recordedQuantity(original.expectedOnHand, original.quantityPrecision) },
  { accessorKey: "observedQuantity", header: "Counted stock",
    cell: ({ row: { original } }) => recordedQuantity(original.observedQuantity, original.quantityPrecision) },
  { accessorKey: "difference", header: "Difference",
    cell: ({ row: { original } }) => recordedQuantity(original.difference, original.quantityPrecision, true) },
  { accessorKey: "countedBy", header: "Counted by", cell: ({ row }) => <StaffReference id={row.original.countedBy} /> },
  { accessorKey: "recordedAt", header: "Recorded", cell: ({ row }) => <Timestamp value={row.original.recordedAt} /> },
]

const adjustmentColumns: InventoryColumn<AdjustmentDto>[] = [
  { id: "material", header: "Material", cell: ({ row: { original } }) => <RecordLink to={adjustmentPath(original.id)}>
    <MaterialLabel materialId={original.materialId} baseUnitId={original.baseUnitId} />
  </RecordLink> },
  { accessorKey: "status", header: "Status", cell: ({ row }) => <AdjustmentStatus status={row.original.status} /> },
  { accessorKey: "quantityDelta", header: "Requested adjustment",
    cell: ({ row: { original } }) => recordedQuantity(original.quantityDelta, original.quantityPrecision, true) },
  { accessorKey: "requestedBy", header: "Requested by", cell: ({ row }) => <StaffReference id={row.original.requestedBy} /> },
  { accessorKey: "requestedAt", header: "Requested", cell: ({ row }) => <Timestamp value={row.original.requestedAt} /> },
]

export function CountsPage() {
  const { scope, account } = useVerifiedStaff()
  const list = useReconciliationList(countSort)
  const counts = useQuery({ ...countsQuery(scope, list.query), enabled: list.valid })
  return <>
    <PageHeader title="Counts" description="Record physical observations and review past discrepancies."
      actions={canRecordCount(account) && <AddRecord to={newCountPath}>New count</AddRecord>} />
    <InventoryTable caption="Physical counts" columns={countColumns} rowKey={(row) => row.id}
      result={list.valid ? counts.data : undefined} loading={list.valid && counts.isPending}
      refreshing={counts.isFetching} error={counts.error} filters={list.filters} sortable={countSort} search={false}
      alignEnd={["expectedOnHand", "observedQuantity", "difference"]}
      refresh={list.valid ? () => void counts.refetch() : undefined} filtered={list.filtered}
      clearFilters={() => list.filters.clear({ materialId: undefined, from: undefined, to: undefined })}
      additionalFilters={<ReconciliationFilters list={list} />} emptyDescription="Recorded physical counts appear here." />
  </>
}

export function AdjustmentsPage() {
  const { scope } = useVerifiedStaff()
  const list = useReconciliationList(adjustmentSort)
  const status = statuses.safeParse(list.filters.params.get("status")).data ?? "pending"
  const adjustments = useQuery({
    ...adjustmentsQuery(scope, { ...list.query, status: status === "all" ? undefined : status }), enabled: list.valid,
  })
  function setStatus(value: string) {
    list.filters.write({ status: value === "pending" ? undefined : value, page: undefined })
  }
  return <>
    <PageHeader title="Adjustments" description="Review pending requests and find posted or rejected decisions." />
    <InventoryTable caption="Stock adjustments" columns={adjustmentColumns} rowKey={(row) => row.id}
      result={list.valid ? adjustments.data : undefined} loading={list.valid && adjustments.isPending}
      refreshing={adjustments.isFetching} error={adjustments.error} filters={list.filters} sortable={adjustmentSort} search={false}
      alignEnd={["quantityDelta"]} refresh={list.valid ? () => void adjustments.refetch() : undefined}
      filtered={list.filtered || status === "posted" || status === "rejected"}
      clearFilters={() => list.filters.clear({ materialId: undefined, from: undefined, to: undefined, status: undefined })}
      additionalFilters={<>
        <ListFilter label="Adjustment status" choices={[...Object.entries(adjustmentLabels), ["all", "All statuses"]]}
          value={status} onChange={setStatus} />
        <ReconciliationFilters list={list} />
      </>}
      emptyDescription={status === "pending" ? "There are no requests awaiting an independent decision." : "Adjustment requests and decisions appear here."} />
  </>
}
