import { useQuery } from "@tanstack/react-query"
import { Link } from "react-router"
import { z } from "zod"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { AddRecord, RecordLink } from "@/components/inventory/record-links"
import { LifecycleBadge, OpeningBadge } from "@/components/inventory/status-badge"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { Button } from "@/components/ui/button"
import { Field, FieldLabel } from "@/components/ui/field"
import { catalogueDetail } from "@/features/catalogue/api"
import { OptionPicker } from "@/features/catalogue/option-picker"
import type { StockBalanceDto } from "@/lib/api/generated/types.gen"
import { canPostIssue, canPostReceipt, canReadStockDetail, meetsRequirement, openingAccess } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancePath, issuePath, openingPath, receivePath } from "@/lib/navigation/inventory-paths"
import { balancesQuery } from "./api"
import { BalanceQuantity, LowStockBadge, balanceQuantities, lowStockLabels } from "./balance-values"
import { RestrictedAvailability } from "./restricted-availability"

const sorts = ["name", "code", "available"] as const
const statuses = Object.entries(lowStockLabels)
const columns: InventoryColumn<StockBalanceDto>[] = [
  { accessorKey: "code", header: "Code", cell: ({ row }) => <span className="whitespace-normal">{row.original.code}</span> },
  { accessorKey: "name", header: "Material", cell: ({ row }) => <RecordLink to={balancePath(row.original.materialId)}>{row.original.name}</RecordLink> },
  { accessorKey: "categoryName", header: "Category", cell: ({ row }) => <span className="block min-w-20 whitespace-normal">{row.original.categoryName}</span> },
  { id: "unit", header: "Unit", cell: ({ row }) => row.original.unit.symbol },
  ...balanceQuantities.map(([field, title]): InventoryColumn<StockBalanceDto> => ({
    accessorKey: field, header: title, cell: ({ row }) => <BalanceQuantity balance={row.original} field={field} />,
  })),
  { id: "lowStock", header: "Stock status", cell: ({ row }) => <LowStockBadge status={row.original.lowStockStatus} /> },
  { id: "opening", header: "Opening", cell: ({ row }) => <OpeningBadge established={row.original.openingEstablished} /> },
  { id: "active", header: "Lifecycle", cell: ({ row }) => <LifecycleBadge active={row.original.active} /> },
]
const extraFilters = { category: undefined, active: undefined, opening: undefined, lowStock: undefined }

export function BalancesPage() {
  const { account } = useVerifiedStaff()
  return canReadStockDetail(account) ? <StandardBalances /> : <RestrictedAvailability />
}

function StandardBalances() {
  const { account, scope } = useVerifiedStaff()
  const filters = usePagedList(sorts)
  const categoryId = z.uuid().safeParse(filters.params.get("category")).data
  const selectedCategory = useQuery({ ...catalogueDetail(scope, "categories", categoryId ?? "unselected"), enabled: !!categoryId })
  const lifecycle = filters.params.get("active")
  const active = lifecycle === "true" ? true : lifecycle === "false" ? false : undefined
  const opening = filters.params.get("opening")
  const openingStatus = opening === "pending" || opening === "established" ? opening : undefined
  const lowStock = z.enum(["low", "normal", "unconfigured", "uninitialized"]).safeParse(filters.params.get("lowStock")).data
  const result = useQuery({
    ...balancesQuery(scope, { ...filters.query, categoryId, active, openingStatus, lowStock }), enabled: !filters.waiting,
  })
  const observation = result.data?.items[0]?.asOf

  return <>
    <PageHeader title="Stock balances" description="Check available, on-hand and reserved stock by material."
      actions={<>
        {canPostReceipt(account) && <AddRecord to={receivePath}>Receive stock</AddRecord>}
        {canPostIssue(account) && <AddRecord to={issuePath}>Issue stock</AddRecord>}
      </>} />
    <div className="flex flex-wrap items-center justify-between gap-2 text-sm text-muted-foreground">
      <p>Pending materials require an approved opening before they can receive stock.
        {meetsRequirement(account, openingAccess) && <Button asChild variant="link" className="h-auto px-1"><Link to={openingPath}>Opening stock</Link></Button>}
      </p>
      {observation && <p>Observed <Timestamp value={observation} /></p>}
    </div>
    <InventoryTable caption="Stock balances" columns={columns} rowKey={(row) => row.materialId} minimumWidth="min-w-236"
      result={result.data} loading={result.isPending} refreshing={result.isFetching} error={result.error}
      filters={filters} sortable={sorts} alignEnd={balanceQuantities.map(([field]) => field)} refresh={() => void result.refetch()}
      filtered={filters.filtered || !!categoryId || active !== undefined || !!openingStatus || !!lowStock}
      clearFilters={() => filters.clear(extraFilters)}
      additionalFilters={<>
        <Field className="min-w-36 sm:w-44">
          <FieldLabel htmlFor="stock-category-filter">Category</FieldLabel>
          <OptionPicker kind="categories" id="stock-category-filter" label="Category" allowClear includeArchived
            value={categoryId ?? ""} selectedLabel={selectedCategory.data?.name ?? (selectedCategory.isError ? "Selected category" : undefined)}
            onSelect={(row) => filters.setFilter("category", row?.id ?? "all")} />
        </Field>
        <ListFilter label="Lifecycle" value={active === undefined ? "all" : String(active)}
          choices={[["all", "All materials"], ["true", "Active"], ["false", "Archived"]]} onChange={(value) => filters.setFilter("active", value)} />
        <ListFilter label="Opening status" value={openingStatus ?? "all"}
          choices={[["all", "All opening states"], ["pending", "Pending"], ["established", "Established"]]}
          onChange={(value) => filters.setFilter("opening", value)} />
        <ListFilter label="Stock status" value={lowStock ?? "all"}
          choices={[["all", "All stock states"], ...statuses]} onChange={(value) => filters.setFilter("lowStock", value)} />
      </>}
      emptyDescription="Create a material to start tracking its opening stock." />
  </>
}
