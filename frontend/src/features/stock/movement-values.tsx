import { Badge } from "@/components/ui/badge"
import type { StockMovementDto } from "@/lib/api/generated/types.gen"

export const movementLabels: Record<StockMovementDto["kind"], string> = {
  opening: "Opening", receipt: "Receipt", issue: "Issue", in_stock_waste: "In-stock write-off", reusable_return: "Reusable return",
  receipt_correction: "Receipt correction",
  adjustment: "Adjustment",
}

export function MovementKind({ kind }: { kind: StockMovementDto["kind"] }) {
  return <Badge variant={kind === "receipt" ? "secondary" : "outline"}>{movementLabels[kind]}</Badge>
}

export function SignedQuantity({ value, unit }: { value: string; unit: string }) {
  const signed = value.startsWith("-") ? `−${value.slice(1)}` : `+${value}`
  return <span className="font-medium tabular-nums">{signed} <span className="font-normal text-muted-foreground">{unit}</span></span>
}
