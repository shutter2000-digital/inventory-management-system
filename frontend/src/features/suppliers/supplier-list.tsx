import { useQuery } from "@tanstack/react-query"
import { PageHeader } from "@/components/shared/page-header"
import { InventoryTable, LifecycleFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { AddRecord, RecordActions, RecordLink } from "@/components/inventory/record-links"
import { LifecycleBadge } from "@/components/inventory/status-badge"
import { useListFilters } from "@/components/inventory/use-list-filters"
import { catalogueList, recordPath } from "@/features/catalogue/api"
import type { SupplierDto } from "@/lib/api/generated/types.gen"
import { hasAllPermissions, hasPermission, permissions as p, supplierDetails } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"

export function SupplierListPage() {
  const { scope, account } = useVerifiedStaff()
  const filters = useListFilters()
  const result = useQuery({ ...catalogueList(scope, "suppliers", filters.query), enabled: !filters.waiting })
  const full = hasAllPermissions(account, supplierDetails)
  return (
    <>
      <PageHeader title="Suppliers" description="Find supplier references and maintain records for deliveries."
        actions={full && hasPermission(account, p.suppliersCreate) && <AddRecord to="/app/suppliers/new">Add supplier</AddRecord>} />
      <InventoryTable caption="Suppliers" columns={full ? fullColumns : summaryColumns} rowKey={(row) => row.id}
        result={result.data} loading={result.isPending} refreshing={result.isFetching} error={result.error}
        filters={filters} refresh={() => void result.refetch()} additionalFilters={<LifecycleFilter filters={filters} />}
        emptyDescription="Supplier records appear here after they are added to the catalogue." />
    </>
  )
}

function SupplierActions({ record }: { record: SupplierDto }) {
  const { account } = useVerifiedStaff()
  const edit = record.active && hasAllPermissions(account, supplierDetails)
  return <RecordActions to={recordPath("suppliers", record.id)} label={record.code}
    edit={edit} archive={edit && hasPermission(account, p.suppliersArchive)} />
}

const identityColumns: InventoryColumn<SupplierDto>[] = [
  { accessorKey: "code", header: "Code", cell: ({ row }) => <span className="block max-w-52 whitespace-normal wrap-break-word">{row.original.code}</span> },
  { accessorKey: "name", header: "Name", cell: ({ row }) => <RecordLink to={recordPath("suppliers", row.original.id)}>{row.original.name}</RecordLink> },
]
const lifecycleColumns: InventoryColumn<SupplierDto>[] = [
  { id: "status", header: "Status", cell: ({ row }) => <LifecycleBadge active={row.original.active} /> },
  { id: "actions", header: () => <span className="sr-only">Actions</span>, cell: ({ row }) => <SupplierActions record={row.original} /> },
]
const summaryColumns = [...identityColumns, ...lifecycleColumns]
const fullColumns: InventoryColumn<SupplierDto>[] = [
  ...identityColumns,
  { id: "contact", header: "Contact name", cell: ({ row }) =>
    <span className="block max-w-52 whitespace-normal wrap-break-word">{row.original.contactName ?? "—"}</span> },
  ...lifecycleColumns,
]
