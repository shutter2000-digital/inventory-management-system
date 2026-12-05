import { useQuery } from "@tanstack/react-query"
import { ArrowLeft } from "lucide-react"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { AddRecord } from "@/components/inventory/record-links"
import { LifecycleBadge, OpeningBadge } from "@/components/inventory/status-badge"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { canPostReceipt, canReadStockHistory, meetsRequirement, openingAccess } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancesPath, movementsPath, openingPath, receivePath } from "@/lib/navigation/inventory-paths"
import { balanceQuery } from "./api"
import { BalanceQuantity, LowStockBadge, balanceQuantities } from "./balance-values"

export function BalanceDetailPage() {
  const { scope, account } = useVerifiedStaff()
  const id = z.uuid().safeParse(useParams().materialId).data
  const query = useQuery({ ...balanceQuery(scope, id ?? "unselected"), enabled: !!id })
  const row = query.isSuccess ? query.data : undefined

  return <>
    <PageHeader title={row?.name ?? "Balance details"} description={row?.code}
      actions={<>
        <Button asChild variant="outline"><Link to={balancesPath}><ArrowLeft aria-hidden="true" />Stock balances</Link></Button>
        {row?.active && row.openingEstablished && canPostReceipt(account) && <AddRecord to={receivePath}>Receive stock</AddRecord>}
      </>} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading stock balance…" /> : null}
    {row && <>
      <div className="flex flex-wrap items-center gap-2">
        <LifecycleBadge active={row.active} /><OpeningBadge established={row.openingEstablished} /><LowStockBadge status={row.lowStockStatus} />
      </div>
      {!row.openingEstablished && <div className="space-y-2 text-sm text-muted-foreground">
        <p>Ordinary stock transactions become available once opening is approved for this material.</p>
        {meetsRequirement(account, openingAccess) && <Button asChild variant="outline"><Link to={openingPath}>Open opening stock</Link></Button>}
      </div>}
      <div className="grid gap-3 sm:grid-cols-3">
        {balanceQuantities.map(([field, label]) => <Card key={field} className={field === "available" ? "border-primary/45" : undefined}>
          <CardContent className="space-y-2">
            <p className="text-sm text-muted-foreground">{label} · {row.unit.symbol}</p>
            <p className="text-2xl tabular-nums wrap-break-word"><BalanceQuantity balance={row} field={field} /></p>
          </CardContent>
        </Card>)}
      </div>
      <Card>
        <CardContent>
          <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-3 [&_dd]:wrap-break-word [&_dt]:text-muted-foreground">
            <div><dt>Category</dt><dd>{row.categoryName}</dd></div>
            <div><dt>Base unit and precision</dt><dd>{row.unit.symbol} · {row.unit.precision} decimal places</dd></div>
            <div><dt>Low-stock threshold</dt><dd className="tabular-nums">{row.lowStockThreshold ?? "Unconfigured"}</dd></div>
            <div><dt>Physical revision</dt><dd className="font-mono">{row.physicalVersion}</dd></div>
            <div><dt>Balance revision</dt><dd className="font-mono">{row.version}</dd></div>
            <div><dt>Observed</dt><dd><Timestamp value={row.asOf} /></dd></div>
          </dl>
        </CardContent>
      </Card>
      <div className="flex flex-wrap gap-2">
        {canReadStockHistory(account) && <Button asChild variant="outline">
          <Link to={`${movementsPath}?material=${row.materialId}`}>View material history</Link></Button>}
        <Button variant="outline" disabled={query.isFetching} onClick={() => void query.refetch()}>Refresh balance</Button>
      </div>
    </>}
  </>
}
