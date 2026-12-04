import { useQuery } from "@tanstack/react-query"
import { Info } from "lucide-react"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { LifecycleBadge, OpeningBadge } from "@/components/inventory/status-badge"
import { catalogueDetail } from "@/features/catalogue/api"
import { RecordDetail } from "@/features/catalogue/record-detail"
import { Fact, RecordDates, RecordFacts, RecordPage } from "@/features/catalogue/record-page"
import type { MaterialDto } from "@/lib/api/generated/types.gen"
import { hasPermission, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"

export function MaterialDetailPage() {
  return <RecordPage kind="materials">{(record, refresh) => <Details record={record} refresh={refresh} />}</RecordPage>
}

function Details({ record, refresh }: { record: MaterialDto; refresh: () => void }) {
  const { scope, account } = useVerifiedStaff()
  const category = useQuery(catalogueDetail(scope, "categories", record.categoryId))
  return (
    <RecordDetail record={record} kind="materials" label="material" refresh={refresh}
      edit={hasPermission(account, p.materialsUpdate)} archive={hasPermission(account, p.materialsArchive)}>
      {!record.openingEstablished && <Alert>
        <Info aria-hidden="true" />
        <AlertTitle>Opening stock pending</AlertTitle>
        <AlertDescription>An approved opening baseline is required before routine stock posting.</AlertDescription>
      </Alert>}
      <RecordFacts>
        <Fact label="Status"><LifecycleBadge active={record.active} /></Fact>
        <Fact label="Opening status"><OpeningBadge established={record.openingEstablished} /></Fact>
        <Fact label="Category">{category.data ? `${category.data.name}${category.data.active ? "" : " · Archived"}`
          : category.isError ? "Unavailable" : "Loading…"}</Fact>
        <Fact label="Base unit">{record.unit.name} ({record.unit.symbol})</Fact>
        <Fact label="Quantity precision">{record.quantityPrecision === 0 ? "Whole quantities"
          : `${record.quantityPrecision} decimal place${record.quantityPrecision === 1 ? "" : "s"}`}</Fact>
        <Fact label="Low-stock threshold">{record.lowStockThreshold === null ? "Not configured"
          : `${record.lowStockThreshold} ${record.unit.symbol}`}</Fact>
        <RecordDates createdAt={record.createdAt} updatedAt={record.updatedAt} />
        <Fact label="Notes">{record.notes && <span className="whitespace-pre-wrap">{record.notes}</span>}</Fact>
      </RecordFacts>
    </RecordDetail>
  )
}
