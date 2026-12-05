import { useParams } from "react-router"
import { PageUnavailable } from "@/app/route-states"
import { LifecycleBadge } from "@/components/inventory/status-badge"
import { RecordDetail } from "./record-detail"
import { Fact, RecordDates, RecordFacts, RecordPage } from "./record-page"

export function OptionDetailPage() {
  const { kind } = useParams()
  if (kind !== "categories" && kind !== "units") return <PageUnavailable />
  return <RecordPage kind={kind}>{(record, refresh) => (
    <RecordDetail record={record} kind={kind} label={kind === "units" ? "unit" : "category"} edit archive refresh={refresh}>
      <RecordFacts>
        <Fact label="Status"><LifecycleBadge active={record.active} /></Fact>
        {"symbol" in record && <>
          <Fact label="Symbol">{record.symbol}</Fact>
          <Fact label="Maximum precision">{record.precision === 0 ? "0 · Whole quantities"
            : `${record.precision} decimal place${record.precision === 1 ? "" : "s"}`}</Fact>
        </>}
        <RecordDates createdAt={record.createdAt} updatedAt={record.updatedAt} />
      </RecordFacts>
    </RecordDetail>
  )}</RecordPage>
}
