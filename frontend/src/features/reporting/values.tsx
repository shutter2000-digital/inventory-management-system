import { Badge } from "@/components/ui/badge"

const colombo = new Intl.DateTimeFormat("en-GB", {
  dateStyle: "medium", timeStyle: "short", timeZone: "Asia/Colombo",
})

export function ColomboTime({ value }: { value: string }) {
  return <time dateTime={value} className="tabular-nums">{colombo.format(new Date(value))} (Colombo)</time>
}

export function Quantity({ value, unit }: { value: string | null; unit: string }) {
  return value === null ? <span className="text-muted-foreground">Unavailable</span> :
    <span className="tabular-nums">{value} <span className="text-muted-foreground">{unit}</span></span>
}

const stockStatus: Record<string, string> = {
  uninitialized: "Pending opening", unconfigured: "No threshold", low: "Low stock", normal: "Above threshold",
}

export function BalanceStatus({ status, active }: { status: string; active: boolean }) {
  return <div className="flex flex-wrap gap-1">
    {!active && <Badge variant="outline">Archived</Badge>}
    {(active || status !== "normal") && <Badge variant={status === "low" ? "destructive" : "outline"}>
      {stockStatus[status] ?? "Status unavailable"}
    </Badge>}
  </div>
}
