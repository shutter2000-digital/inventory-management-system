import { useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { AccessDenied } from "@/app/route-states"
import { PageHeader } from "@/components/shared/page-header"
import { Field, FieldLabel } from "@/components/ui/field"
import { InventoryTable, LifecycleFilter, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { AddRecord, RecordActions, RecordLink } from "@/components/inventory/record-links"
import { LifecycleBadge, OpeningBadge } from "@/components/inventory/status-badge"
import { useListFilters } from "@/components/inventory/use-list-filters"
import { catalogueDetail, catalogueList, materialLookupList, recordPath } from "@/features/catalogue/api"
import { OptionPicker } from "@/features/catalogue/option-picker"
import type { MaterialCategoryDto, MaterialDto, OperationalMaterialLookup } from "@/lib/api/generated/types.gen"
import { hasOperationalLookupScope, hasPermission, hasStandardMaterialScope, permissions as p } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"

export function MaterialListPage() {
  const { account } = useVerifiedStaff()
  if (hasStandardMaterialScope(account)) return <MaterialCatalogue />
  if (hasOperationalLookupScope(account)) return <MaterialLookup />
  return <AccessDenied />
}

const lookupColumns: InventoryColumn<OperationalMaterialLookup>[] = [
  { accessorKey: "code", header: "Code", cell: ({ row }) => <span className="font-medium">{row.original.code}</span> },
  { accessorKey: "name", header: "Name", cell: ({ row }) => <span className="block max-w-80 whitespace-normal wrap-break-word">{row.original.name}</span> },
  { accessorKey: "unit", header: "Base unit" },
]

function MaterialLookup() {
  const { scope } = useVerifiedStaff()
  const filters = useListFilters(true)
  const { search, page, pageSize, sort, direction } = filters.query
  const result = useQuery({ ...materialLookupList(scope, { search, page, pageSize, sort, direction }), enabled: !filters.waiting })
  return (
    <>
      <PageHeader title="Materials" description="Look up active materials by name or code and check their base units." />
      <InventoryTable caption="Materials" columns={lookupColumns} rowKey={(row) => row.code}
        result={result.data} loading={result.isPending} refreshing={result.isFetching} error={result.error}
        filters={filters} refresh={() => void result.refetch()} minimumWidth="min-w-72"
        emptyDescription="Active materials will appear here when they are available." />
    </>
  )
}

function MaterialCatalogue() {
  const { scope, account } = useVerifiedStaff()
  const queries = useQueryClient()
  const filters = useListFilters(false, true)
  const [category, setCategory] = useState<MaterialCategoryDto | null>(null)
  const lookup = useQuery({ ...catalogueList(scope, "materials", { ...filters.query, categoryId: category?.id }), enabled: !filters.waiting })
  return (
    <>
      <PageHeader title="Materials" description="Maintain material records, units and opening status."
        actions={hasPermission(account, p.materialsCreate) && <AddRecord to="/app/materials/new">Add material</AddRecord>} />
      <InventoryTable caption="Materials" columns={materialColumns} rowKey={(row) => row.id} minimumWidth="min-w-216"
        result={lookup.data} loading={lookup.isPending} refreshing={lookup.isFetching} error={lookup.error} filters={filters}
        filtered={filters.filtered || !!category} refresh={() => {
          void lookup.refetch()
          void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "catalogue", "categories", "detail") })
        }} clearFilters={() => { setCategory(null); filters.clear() }}
        additionalFilters={<>
          <Field className="min-w-36 sm:w-40">
            <FieldLabel htmlFor="material-category-filter">Category</FieldLabel>
            <OptionPicker kind="categories" id="material-category-filter" label="Category" allowClear
              value={category?.id ?? ""} selectedLabel={category?.name}
              onSelect={(row) => { setCategory(row); filters.resetPage() }} />
          </Field>
          <LifecycleFilter filters={filters} />
          <ListFilter label="Opening status" value={filters.query.openingStatus ?? "all"}
            choices={[["all", "All opening states"], ["pending", "Pending"], ["established", "Established"]]} onChange={filters.setOpening} />
        </>} emptyDescription="New material records appear here with opening pending." />
    </>
  )
}

function CategoryName({ id }: { id: string }) {
  const { scope } = useVerifiedStaff()
  const result = useQuery(catalogueDetail(scope, "categories", id))
  return <span className="block max-w-36 whitespace-normal wrap-break-word">
    {result.data?.name ?? (result.isError ? "Unavailable" : "…")}
  </span>
}

function MaterialActions({ record }: { record: MaterialDto }) {
  const { account } = useVerifiedStaff()
  return <RecordActions to={recordPath("materials", record.id)} label={record.code}
    edit={record.active && hasPermission(account, p.materialsUpdate)}
    archive={record.active && hasPermission(account, p.materialsArchive)} />
}

const materialColumns: InventoryColumn<MaterialDto>[] = [
  { accessorKey: "code", header: "Code", cell: ({ row }) => <span className="whitespace-normal wrap-break-word">{row.original.code}</span> },
  { accessorKey: "name", header: "Name", cell: ({ row }) => <RecordLink to={recordPath("materials", row.original.id)}>{row.original.name}</RecordLink> },
  { id: "category", header: "Category", cell: ({ row }) => <CategoryName id={row.original.categoryId} /> },
  { id: "unit", header: "Base unit", cell: ({ row }) => <span title={row.original.unit.name}>{row.original.unit.symbol}</span> },
  { id: "precision", header: () => <span className="block text-right">Decimals</span>,
    cell: ({ row }) => <span className="block text-right tabular-nums">{row.original.quantityPrecision}</span> },
  { id: "threshold", header: () => <span className="block text-right">Low-stock threshold</span>,
    cell: ({ row }) => <span className="block text-right tabular-nums">{row.original.lowStockThreshold === null
      ? <span className="text-muted-foreground">Not set</span> : `${row.original.lowStockThreshold} ${row.original.unit.symbol}`}</span> },
  { id: "opening", header: "Opening", cell: ({ row }) => <OpeningBadge established={row.original.openingEstablished} /> },
  { id: "status", header: "Status", cell: ({ row }) => <LifecycleBadge active={row.original.active} /> },
  { id: "actions", header: () => <span className="sr-only">Actions</span>, cell: ({ row }) => <MaterialActions record={row.original} /> },
]
