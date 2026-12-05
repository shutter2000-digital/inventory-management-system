import { Badge } from "@/components/ui/badge"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import type { StockBalanceDto } from "@/lib/api/generated/types.gen"
import { cn } from "@/lib/utils"

export const lowStockLabels: Record<StockBalanceDto["lowStockStatus"], string> = {
  low: "Low stock", normal: "Normal", unconfigured: "No threshold", uninitialized: "Uninitialized",
}

export function LowStockBadge({ status }: { status: StockBalanceDto["lowStockStatus"] }) {
  return <Badge variant="outline" className={cn(status === "low" && "border-warning/35 bg-warning/10 text-warning",
    status === "unconfigured" && "text-muted-foreground")}>{lowStockLabels[status]}</Badge>
}

export const balanceQuantities = [
  ["onHand", "On hand"], ["reserved", "Reserved"], ["available", "Available"],
] as const

export function BalanceQuantity({ balance, field }: { balance: StockBalanceDto; field: typeof balanceQuantities[number][0] }) {
  return <span className={cn("tabular-nums", field === "available" && "font-semibold")}>
    {balance.openingEstablished ? balance[field] : <span className="text-muted-foreground" aria-label="Pending opening">—</span>}
  </span>
}

export function BalanceSnapshot({ balances }: { balances: StockBalanceDto[] }) {
  return <Card className="min-w-0 gap-2">
    <CardHeader>
      <h2 className="font-semibold">Committed balance snapshot</h2>
      <p className="text-sm text-muted-foreground">Quantities immediately after this operation. Open Stock balances to see current quantities.</p>
    </CardHeader>
    <CardContent className="min-w-0 px-0">
      <Table aria-label="Committed balance snapshot" className="min-w-116" containerProps={{ tabIndex: 0, role: "region", "aria-label": "Committed balances scroll area" }}>
        <TableHeader><TableRow>
          <TableHead scope="col" className="pl-4">Material</TableHead><TableHead scope="col">Unit</TableHead>
          {balanceQuantities.map(([field, label]) => <TableHead key={field} scope="col" className="text-right">{label}</TableHead>)}
          <TableHead scope="col" className="pr-4">Stock status</TableHead>
        </TableRow></TableHeader>
        <TableBody>{balances.map((balance) => <TableRow key={balance.materialId}>
          <TableCell className="min-w-32 pl-4 whitespace-normal wrap-break-word">
            <span className="block font-medium">{balance.name}</span><span className="text-xs text-muted-foreground">{balance.code}</span>
          </TableCell>
          <TableCell className="whitespace-normal">{balance.unit.symbol}</TableCell>
          {balanceQuantities.map(([field]) => <TableCell key={field} className="text-right"><BalanceQuantity balance={balance} field={field} /></TableCell>)}
          <TableCell className="pr-4"><LowStockBadge status={balance.lowStockStatus} /></TableCell>
        </TableRow>)}</TableBody>
      </Table>
    </CardContent>
  </Card>
}
