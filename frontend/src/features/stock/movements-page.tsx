import { useQuery } from "@tanstack/react-query"
import { z } from "zod"
import { TextField } from "@/components/inventory/field-control"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { AddRecord, RecordLink } from "@/components/inventory/record-links"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { Button } from "@/components/ui/button"
import { Field, FieldLabel } from "@/components/ui/field"
import { catalogueDetail, supplierSummaryQuery } from "@/features/catalogue/api"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { jobDetail } from "@/features/jobs/api"
import { JobPicker } from "@/features/jobs/job-picker"
import type { StockMovementDto } from "@/lib/api/generated/types.gen"
import { zStockMovementDto } from "@/lib/api/generated/zod.gen"
import { canPostIssue, canPostReceipt, canPostReturn, hasPermission, hasStandardMaterialScope, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { dispositionsPath, issuePath, movementPath, postingPath, receivePath, returnsPath } from "@/lib/navigation/inventory-paths"
import { movementsQuery } from "./api"
import { canViewIssueDispositions, issueSourceLabel } from "./issue-values"
import { MovementKind, SignedQuantity, movementLabels } from "./movement-values"

const sortKeys = ["effectiveDate"] as const
const extraFilters = { material: undefined, supplier: undefined, job: undefined, type: undefined, from: undefined, to: undefined }
const kindChoices = [["all", "All movement kinds"] as const, ...Object.entries(movementLabels)]
const columns: InventoryColumn<StockMovementDto>[] = [
  { accessorKey: "effectiveDate", header: "Effective date", cell: ({ row }) => <time dateTime={row.original.effectiveDate}>{row.original.effectiveDate}</time> },
  { accessorKey: "recordedAt", header: "Recorded", cell: ({ row }) => <Timestamp value={row.original.recordedAt} /> },
  { accessorKey: "kind", header: "Kind", cell: ({ row }) => <MovementKind kind={row.original.kind} /> },
  { id: "material", header: "Material", cell: ({ row }) => <div className="min-w-28 whitespace-normal wrap-break-word">
    <p>{row.original.materialName}</p><p className="text-xs text-muted-foreground">{row.original.materialCode}</p>
  </div> },
  { accessorKey: "quantityDelta", header: "Quantity", cell: ({ row }) => <SignedQuantity value={row.original.quantityDelta} unit={row.original.unit} /> },
  { id: "actor", header: "Recorded by", cell: ({ row }) => <span className="block min-w-24 whitespace-normal">{row.original.actor.displayName}</span> },
]
const sourceColumn: InventoryColumn<StockMovementDto> = {
  id: "reference", header: "Delivery", cell: ({ row }) => <div className="max-w-48 min-w-24 whitespace-normal wrap-break-word">
    <p>{row.original.reference ?? "—"}</p>
    {row.original.supplierId && <p className="text-xs text-muted-foreground">Supplier linked</p>}
  </div>,
}
export function MovementsPage() {
  const { scope, account } = useVerifiedStaff()
  const suppliers = hasPermission(account, p.suppliersRead)
  const jobs = hasPermission(account, p.jobsRead)
  const materials = hasStandardMaterialScope(account)
  const filters = usePagedList(sortKeys, "desc")
  const materialId = z.uuid().safeParse(filters.params.get("material")).data
  const supplierId = suppliers ? z.uuid().safeParse(filters.params.get("supplier")).data : undefined
  const jobId = jobs ? z.uuid().safeParse(filters.params.get("job")).data : undefined
  const type = zStockMovementDto.shape.kind.safeParse(filters.params.get("type")).data
  const from = z.iso.date().safeParse(filters.params.get("from")).data
  const to = z.iso.date().safeParse(filters.params.get("to")).data
  const rangeError = from && to && from > to ? "Choose an end date on or after the start date." : undefined
  const material = useQuery({ ...catalogueDetail(scope, "materials", materialId ?? "unselected"), enabled: materials && !!materialId })
  const supplier = useQuery({ ...supplierSummaryQuery(scope, supplierId ?? "unselected"), enabled: suppliers && !!supplierId })
  const job = useQuery({ ...jobDetail(scope, jobId ?? "unselected"), enabled: jobs && !!jobId })
  const result = useQuery({
    ...movementsQuery(scope, { ...filters.query, materialId, supplierId, jobId, type, from, to, search: suppliers ? filters.query.search : undefined }),
    enabled: !rangeError && !filters.waiting,
  })
  const links: InventoryColumn<StockMovementDto> = {
    id: "details", header: "Details", cell: ({ row }) => <div className="flex flex-wrap gap-x-3">
      <RecordLink to={movementPath(row.original.id)}>Movement</RecordLink><RecordLink to={postingPath(row.original.postingId)}>Posting</RecordLink>
      {canViewIssueDispositions(account, row.original) && <RecordLink to={dispositionsPath(row.original.id)}>Dispositions</RecordLink>}
    </div>,
  }
  const issueColumn: InventoryColumn<StockMovementDto> = {
    id: "issueSource", header: "Issue source", cell: ({ row }) => <div className="min-w-24 whitespace-normal wrap-break-word">
      {issueSourceLabel(row.original, jobs)}{jobs && row.original.jobCardReference && <p className="text-xs text-muted-foreground">{row.original.jobCardReference}</p>}
    </div>,
  }

  return <>
    <PageHeader title="Stock movements" description="Review recorded stock changes, source evidence and their postings."
      actions={<>
        {canPostReceipt(account) && <AddRecord to={receivePath}>Receive stock</AddRecord>}
        {canPostIssue(account) && <AddRecord to={issuePath}>Issue stock</AddRecord>}
        {canPostReturn(account) && <AddRecord to={returnsPath}>Return usable stock</AddRecord>}
      </>} />
    <InventoryTable caption="Stock movements" columns={[
      ...columns, ...(type === "issue" ? [issueColumn] : []), ...(suppliers ? [sourceColumn] : []), links,
    ]}
      rowKey={(row) => row.id} minimumWidth="min-w-232"
      result={rangeError ? undefined : result.data} loading={!rangeError && result.isPending}
      refreshing={result.isFetching} error={rangeError ? undefined : result.error}
      filters={filters} sortable={sortKeys} alignEnd={["quantityDelta"]}
      search={suppliers ? { label: "Search delivery reference", placeholder: "Delivery reference" } : false}
      refresh={rangeError ? undefined : () => void result.refetch()} clearFilters={() => filters.clear(extraFilters)}
      filtered={!rangeError && ((suppliers && filters.filtered) || !!(materialId || supplierId || jobId || type || from || to))}
      additionalFilters={<>
        {materials && <Field className="min-w-36 sm:w-44">
          <FieldLabel htmlFor="movement-material">Material</FieldLabel>
          <OptionPicker id="movement-material" label="Material" kind="materials" includeArchived allowClear="All materials"
            value={materialId ?? ""} selectedLabel={material.data?.name ?? (material.isError ? "Selected material" : undefined)}
            onSelect={(item) => filters.setFilter("material", item?.id ?? "all")} />
        </Field>}
        {!materials && materialId && <Button variant="outline" onClick={() => filters.setFilter("material", "all")}>Clear material filter</Button>}
        {suppliers && <Field className="min-w-36 sm:w-44">
          <FieldLabel htmlFor="movement-supplier">Supplier</FieldLabel>
          <OptionPicker id="movement-supplier" label="Supplier" kind="suppliers" includeArchived allowClear="All suppliers"
            value={supplierId ?? ""} selectedLabel={supplier.data?.name ?? (supplier.isError ? "Selected supplier" : undefined)}
            onSelect={(item) => filters.setFilter("supplier", item?.id ?? "all")} />
        </Field>}
        {jobs && <JobPicker label="Filter by job" value={jobId} allowClear
          selectedLabel={job.data?.job.jobCardReference} onSelect={(item) => filters.setFilter("job", item?.id ?? "all")} />}
        <ListFilter label="Movement kind" choices={kindChoices} value={type ?? "all"} onChange={(value) => filters.setFilter("type", value)} />
        <div className="min-w-36"><TextField type="date" label="From date" id="movements-from" value={from ?? ""}
          onChange={(event) => filters.setFilter("from", event.target.value)} /></div>
        <div className="min-w-36"><TextField type="date" label="To date" id="movements-to" value={to ?? ""} error={rangeError}
          onChange={(event) => filters.setFilter("to", event.target.value)} /></div>
      </>}
      emptyDescription={rangeError ?? "Physical movements appear when stock is posted."} />
  </>
}
