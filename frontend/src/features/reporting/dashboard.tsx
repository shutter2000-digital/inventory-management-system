import { useQuery } from "@tanstack/react-query"
import type { ReactNode } from "react"
import { Link } from "react-router"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card"
import { MovementKind, SignedQuantity } from "@/features/stock/movement-values"
import { zGetReportingDashboardResponse } from "@/lib/api/generated/zod.gen"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath } from "@/lib/navigation/inventory-paths"
import { jobPath } from "@/lib/navigation/job-paths"
import { reportQuery } from "./api"
import { Quantity } from "./values"

function Preview({ title, to, linkLabel, empty, children }: {
  title: string; to: string; linkLabel: string; empty: string; children: ReactNode[]
}) {
  return <Card className="min-w-0">
    <CardHeader><CardTitle><h2>{title}</h2></CardTitle></CardHeader>
    <CardContent className="space-y-4">
      {children.length ? <ul className="divide-y">{children}</ul> : <p className="text-sm text-muted-foreground">{empty}</p>}
      <Link className="text-sm underline underline-offset-4" to={to}>{linkLabel}</Link>
    </CardContent>
  </Card>
}

export function DashboardPage() {
  const { scope } = useVerifiedStaff()
  const query = useQuery(reportQuery(scope, "/api/v1/dashboard", zGetReportingDashboardResponse))
  const data = query.data
  return <>
    <PageHeader title="Inventory dashboard" description="Current inventory and recent activity. Each preview shows up to ten records."
      actions={<Button variant="outline" disabled={query.isFetching} onClick={() => void query.refetch()}>Refresh dashboard</Button>} />
    {query.isPending ? <LoadingState label="Loading dashboard…" /> : query.isError ?
      <ReadFailure error={query.error} retry={() => void query.refetch()} /> : data && <>
        <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
          {([
            ["Active materials", data.activeCount], ["Active with verified opening", data.initializedActiveCount],
            ["Low-stock materials", data.lowStockCount], ["Job material shortages", data.shortageCount],
          ] as const).map(([label, value]) => <Card key={label}>
            <CardHeader><CardTitle><h2>{label}</h2></CardTitle></CardHeader>
            <CardContent className="text-3xl font-semibold tabular-nums">{value}</CardContent>
          </Card>)}
        </div>
        <div className="grid gap-4 xl:grid-cols-3">
          <Preview title="Low stock" to="/app/reports?lowStock=low" linkLabel="View low-stock report" empty="No active materials are at or below their threshold.">
            {data.lowStock.map((row) => <li key={row.materialId} className="flex flex-wrap justify-between gap-2 py-2 text-sm">
              <span className="wrap-anywhere font-medium">{row.code} · {row.name}</span>
              <span>Available <Quantity value={row.available} unit={row.unit.symbol} /></span>
            </li>)}
          </Preview>
          <Preview title="Recent movements" to="/app/reports?view=movements" linkLabel="View movement report" empty="No committed movements.">
            {data.recentMovements.map((row) => <li key={row.id} className="space-y-1 py-2 text-sm">
              <Link className="block wrap-anywhere underline" to={movementPath(row.id)}>{row.materialCode} · {row.materialName}</Link>
              <div className="flex flex-wrap gap-2"><MovementKind kind={row.kind} /><SignedQuantity value={row.quantityDelta} unit={row.unit} /></div>
              <p className="text-muted-foreground">{row.effectiveDate} (Colombo)</p>
            </li>)}
          </Preview>
          <Preview title="Active job shortages" to="/app/reports?view=jobs&shortagesOnly=true" linkLabel="View shortages report" empty="No active job material shortages.">
            {data.shortages.map((row) => <li key={row.jobId + row.materialId} className="flex flex-wrap justify-between gap-2 py-2 text-sm">
              <Link className="underline" to={jobPath(row.jobId)}>{row.materialCode} · Job {row.jobId.slice(0, 8)}</Link>
              <Quantity value={row.shortage} unit={row.unit} />
            </li>)}
          </Preview>
        </div>
      </>}
  </>
}
