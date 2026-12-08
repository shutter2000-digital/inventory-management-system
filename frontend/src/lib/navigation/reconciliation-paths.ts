import { pathSegment } from "@/lib/api/client"

export const countsPath = "/app/reconciliation/counts"
export const newCountPath = `${countsPath}/new`
export const adjustmentsPath = "/app/reconciliation/adjustments"

export const countPath = (id: string) => `${countsPath}/${pathSegment(id)}`
export const requestAdjustmentPath = (id: string) => `${countPath(id)}/request-adjustment`
export const adjustmentPath = (id: string) => `${adjustmentsPath}/${pathSegment(id)}`
export const recountPath = (materialId: string) => `${newCountPath}?${new URLSearchParams({ materialId })}`
export const materialAdjustmentsPath = (materialId: string) =>
  `${adjustmentsPath}?${new URLSearchParams({ materialId, status: "all" })}`
