import { useQuery } from "@tanstack/react-query"
import { ArrowLeft, CheckCircle2 } from "lucide-react"
import type { ReactNode, RefObject } from "react"
import { Link } from "react-router"
import { CopyOperationReference } from "@/components/inventory/copy-operation-reference"
import { Timestamp } from "@/components/inventory/read-feedback"
import { StaffReference } from "@/components/inventory/staff-reference"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { catalogueDetail } from "@/features/catalogue/api"
import { isZeroQuantity } from "@/features/materials/quantity"
import { stockWriteError } from "@/components/inventory/stock-form-validation"
import { ApiError } from "@/lib/api/client"
import type { StockCountDto } from "@/lib/api/generated/types.gen"
import { hasStandardMaterialScope } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"

export const adjustmentLabels = {
  pending: "Awaiting approval", posted: "Approved and posted", rejected: "Rejected",
} as const

export function AdjustmentStatus({ status }: { status: string }) {
  const label = Object.hasOwn(adjustmentLabels, status)
    ? adjustmentLabels[status as keyof typeof adjustmentLabels] : "Status unavailable"
  return <Badge variant={status === "pending" ? "secondary" : "outline"}>{label}</Badge>
}

export function useMaterialIdentity(id: string | undefined) {
  const { scope, account } = useVerifiedStaff()
  const query = useQuery({
    ...catalogueDetail(scope, "materials", id ?? "unselected"),
    enabled: !!id && hasStandardMaterialScope(account),
  })
  return query.isSuccess && query.data.id === id ? query.data : undefined
}

export function MaterialLabel({ materialId, baseUnitId }: { materialId: string; baseUnitId: string }) {
  const material = useMaterialIdentity(materialId)
  const unit = material?.baseUnitId === baseUnitId ? material.unit.symbol : undefined
  return <span className="block whitespace-normal wrap-break-word">
    <span className="block font-medium">{material?.name ?? "Recorded material"}</span>
    <span className="text-xs text-muted-foreground">{[material?.code, unit].filter(Boolean).join(" · ") || "Unit detail unavailable"}</span>
  </span>
}

export function recordedQuantity(value: string, precision: number, signed = false) {
  const [whole, fraction = ""] = value.split(".")
  const decimals = precision >= 0 && precision <= 6 ? fraction.padEnd(precision, "0") : fraction
  const prefix = signed && !value.startsWith("-") && !isZeroQuantity(value) ? "+" : ""
  return prefix + whole + (decimals ? `.${decimals}` : "")
}

export function ObservedQuantities({ expectedOnHand, observedQuantity, difference, precision, unit }: {
  expectedOnHand: string; observedQuantity: string; difference: string; precision: number; unit?: string
}) {
  const values = [
    ["Expected stock", recordedQuantity(expectedOnHand, precision)],
    ["Counted stock", recordedQuantity(observedQuantity, precision)],
    ["Difference", recordedQuantity(difference, precision, true)],
  ] as const
  return <dl className="grid gap-2 sm:grid-cols-3">
    {values.map(([label, value]) => <div key={label} className="min-w-0 space-y-1 border bg-background px-3 py-2.5">
      <dt className="text-sm text-muted-foreground">{label}</dt>
      <dd className="text-base font-semibold tabular-nums wrap-break-word">{value} {unit && <span className="text-sm font-normal">{unit}</span>}</dd>
    </div>)}
  </dl>
}

export function EvidenceItem({ name, children }: { name: string; children: ReactNode }) {
  return <div className="min-w-0 space-y-1">
    <dt className="text-sm text-muted-foreground">{name}</dt>
    <dd className="whitespace-pre-wrap wrap-break-word">{children}</dd>
  </div>
}

export function CountEvidence({ count }: { count: StockCountDto }) {
  const material = useMaterialIdentity(count.materialId)
  const unit = material?.baseUnitId === count.baseUnitId ? material.unit.symbol : undefined
  return <Card className="min-w-0">
    <CardHeader className="space-y-1">
      <h2 className="font-semibold">Recorded observation</h2>
      <MaterialLabel materialId={count.materialId} baseUnitId={count.baseUnitId} />
    </CardHeader>
    <CardContent className="space-y-4">
      <ObservedQuantities {...count} precision={count.quantityPrecision} unit={unit} />
      <dl className="grid gap-4 text-sm sm:grid-cols-2">
        <EvidenceItem name="Counted by"><StaffReference id={count.countedBy} /></EvidenceItem>
        <EvidenceItem name="Recorded precision">{precisionLabel(count.quantityPrecision)}</EvidenceItem>
        <EvidenceItem name="Observation time"><Timestamp value={count.countedAt} /></EvidenceItem>
        <EvidenceItem name="Recording time"><Timestamp value={count.recordedAt} /></EvidenceItem>
        <EvidenceItem name="Notes">{count.notes || "No notes recorded"}</EvidenceItem>
      </dl>
    </CardContent>
  </Card>
}

export function precisionLabel(precision: number) {
  return precision === 0 ? "Whole units" : `${precision} decimal place${precision === 1 ? "" : "s"}`
}

export function BackLink({ to, children }: { to: string; children: ReactNode }) {
  return <Button variant="outline" asChild><Link to={to}><ArrowLeft aria-hidden="true" />{children}</Link></Button>
}

export function Confirmation({ open, title, description, action, trigger, blocked, onClose, onConfirm, children }: {
  open: boolean; title: string; description: string; action: string; trigger: RefObject<HTMLButtonElement | null>
  blocked?: boolean; onClose: () => void; onConfirm: () => void; children?: ReactNode
}) {
  return <AlertDialog open={open} onOpenChange={(next) => { if (!next) onClose() }}>
    {open && <AlertDialogContent className="max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] grid-cols-1 overflow-y-auto sm:max-w-lg"
      onCloseAutoFocus={(event) => {
        event.preventDefault()
        const button = trigger.current
        if (button?.isConnected && !button.disabled) button.focus()
      }}>
      <AlertDialogHeader>
        <AlertDialogTitle>{title}</AlertDialogTitle>
        <AlertDialogDescription className="wrap-anywhere">{description}</AlertDialogDescription>
      </AlertDialogHeader>
      {children}
      <AlertDialogFooter>
        <AlertDialogCancel>Cancel</AlertDialogCancel>
        <AlertDialogAction disabled={blocked} onClick={onConfirm}>{action}</AlertDialogAction>
      </AlertDialogFooter>
    </AlertDialogContent>}
  </AlertDialog>
}

export function CommittedEvidence({ title, operationId, children }: {
  title: string; operationId: string; children: ReactNode
}) {
  return <Alert role="status">
    <CheckCircle2 aria-hidden="true" />
    <AlertTitle>{title}</AlertTitle>
    <AlertDescription className="space-y-2">
      {children}
      <CopyOperationReference operationId={operationId} />
    </AlertDescription>
  </Alert>
}

export function reconciliationProblem(error: unknown) {
  if (!(error instanceof ApiError)) return stockWriteError(error)
  switch (error.code) {
    case "count.stale": return "Physical stock changed. Perform a fresh physical count, even if on-hand stock looks the same."
    case "adjustment.noDiscrepancy": return "Expected and counted stock match. This observation has no adjustment to request."
    case "adjustment.requestExists": return "A pending or posted adjustment already uses this count. Review the adjustment history."
    case "adjustment.reservedConflict": return "Approval would reduce on-hand stock below current reservations. Ask an authorized staff member to resolve the allocation, then review the current stock."
    case "adjustment.invalidState": return "This request has been decided. Load its current decision evidence."
    case "approval.selfApproval": return "A different authorized staff member must decide this request."
    case "resource.staleVersion": return "The reviewed record changed. Refresh it and review the current evidence before deciding."
    case "stock.openingRequired": return "This material needs approved opening before it can be counted or adjusted."
    case "stock.materialInactive": return "This material is archived. Use an active material for a new count."
    default: return stockWriteError(error)
  }
}

export function validReason(value: string) {
  return value.length <= 1000 && /[\p{L}\p{Nd}]/u.test(value)
}
