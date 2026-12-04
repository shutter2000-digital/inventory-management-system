import { useQuery } from "@tanstack/react-query"
import { useSearchParams } from "react-router"
import { PageHeader } from "@/components/shared/page-header"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { InventoryTable, LifecycleFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { AddRecord, RecordActions, RecordLink } from "@/components/inventory/record-links"
import { LifecycleBadge } from "@/components/inventory/status-badge"
import { useListFilters } from "@/components/inventory/use-list-filters"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { catalogueList, recordPath, type CatalogueRecordFor } from "./api"

type Kind = "categories" | "units"

export function OptionListPage() {
  const [params, setParams] = useSearchParams()
  const kind = params.get("view") === "units" ? "units" : "categories"
  return (
    <>
      <PageHeader title="Categories and units" description="Maintain material categories and approved units of measure."
        actions={<AddRecord to={`${recordPath(kind)}/new`}>{kind === "units" ? "Add unit" : "Add category"}</AddRecord>} />
      <Tabs value={kind} onValueChange={(value) => setParams(value === "units" ? { view: "units" } : {})}>
        <TabsList aria-label="Catalogue type">
          <TabsTrigger value="categories">Categories</TabsTrigger>
          <TabsTrigger value="units">Units of measure</TabsTrigger>
        </TabsList>
        <TabsContent value={kind}><OptionTable key={kind} kind={kind} /></TabsContent>
      </Tabs>
    </>
  )
}

function OptionTable({ kind }: { kind: Kind }) {
  const { scope } = useVerifiedStaff()
  const filters = useListFilters()
  const result = useQuery({ ...catalogueList(scope, kind, filters.query), enabled: !filters.waiting })
  return <InventoryTable caption={kind === "units" ? "Units" : "Categories"} columns={optionColumns[kind]} rowKey={(row) => row.id}
    result={result.data} loading={result.isPending} refreshing={result.isFetching} error={result.error}
    filters={filters} refresh={() => void result.refetch()} additionalFilters={<LifecycleFilter filters={filters} />}
    emptyDescription={kind === "units" ? "Add a unit to make it available for material records." : "Add a category to organize material records."} />
}

function columnsFor(kind: Kind) {
  const columns: InventoryColumn<CatalogueRecordFor<Kind>>[] = [
    { accessorKey: "code", header: "Code" },
    { accessorKey: "name", header: "Name", cell: ({ row }) => <RecordLink to={recordPath(kind, row.original.id)}>{row.original.name}</RecordLink> },
  ]
  if (kind === "units") columns.push(
    { id: "symbol", header: "Symbol", cell: ({ row }) => "symbol" in row.original ? row.original.symbol : null },
    { id: "precision", header: () => <span className="block text-right">Max. decimals</span>, cell: ({ row }) =>
      <span className="block text-right tabular-nums">{"precision" in row.original ? row.original.precision : null}</span> },
  )
  columns.push(
    { id: "status", header: "Status", cell: ({ row }) => <LifecycleBadge active={row.original.active} /> },
    { id: "actions", header: () => <span className="sr-only">Actions</span>,
      cell: ({ row }) => <RecordActions to={recordPath(kind, row.original.id)} label={row.original.code}
        edit={row.original.active} archive={row.original.active} /> },
  )
  return columns
}

const optionColumns = { categories: columnsFor("categories"), units: columnsFor("units") }
