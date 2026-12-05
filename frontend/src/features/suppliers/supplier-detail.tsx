import { LifecycleBadge } from "@/components/inventory/status-badge"
import { RecordDetail } from "@/features/catalogue/record-detail"
import { Fact, RecordDates, RecordFacts, RecordPage } from "@/features/catalogue/record-page"
import { hasAllPermissions, hasPermission, permissions as p, supplierDetails } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"

export function SupplierDetailPage() {
  const { account } = useVerifiedStaff()
  const full = hasAllPermissions(account, supplierDetails)
  return <RecordPage kind="suppliers">{(record, refresh) => (
    <RecordDetail record={record} kind="suppliers" label="supplier" edit={full}
      archive={full && hasPermission(account, p.suppliersArchive)} refresh={refresh}>
      <RecordFacts>
        <Fact label="Status"><LifecycleBadge active={record.active} /></Fact>
        <RecordDates createdAt={record.createdAt} updatedAt={record.updatedAt} />
        {full && <>
          <Fact label="Contact name">{record.contactName}</Fact>
          <Fact label="Phone">{record.phone}</Fact>
          <Fact label="Email">{record.email}</Fact>
          <Fact label="Notes">{record.notes && <span className="whitespace-pre-wrap">{record.notes}</span>}</Fact>
        </>}
      </RecordFacts>
    </RecordDetail>
  )}</RecordPage>
}
