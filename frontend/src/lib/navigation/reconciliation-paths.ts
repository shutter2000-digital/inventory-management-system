import { pathSegment } from "@/lib/api/client"

export const countsPath = "/app/reconciliation/counts"
export const newCountPath = `${countsPath}/new`
export const writeOffsPath = "/app/reconciliation/write-offs"
export const newWriteOffPath = `${writeOffsPath}/new`
export const writeOffPath = (id: string) => `${writeOffsPath}/${pathSegment(id)}`

export const postIssueWastePath = "/app/reconciliation/post-issue-waste"
export const wasteRequestPath = (id: string) => `${postIssueWastePath}/${pathSegment(id)}`
export const newWasteRequestPath = (sourceId: string) => `${postIssueWastePath}/new/${pathSegment(sourceId)}`

export const receiptCorrectionsPath = "/app/reconciliation/corrections"
export const receiptCorrectionPath = (id: string) => `${receiptCorrectionsPath}/${pathSegment(id)}`
export const newReceiptCorrectionPath = (movementId: string) => `${receiptCorrectionsPath}/new/${pathSegment(movementId)}`

export const adjustmentsPath = "/app/reconciliation/adjustments"

export const countPath = (id: string) => `${countsPath}/${pathSegment(id)}`
export const requestAdjustmentPath = (id: string) => `${countPath(id)}/request-adjustment`
export const adjustmentPath = (id: string) => `${adjustmentsPath}/${pathSegment(id)}`
export const recountPath = (materialId: string) => `${newCountPath}?${new URLSearchParams({ materialId })}`
export const materialAdjustmentsPath = (materialId: string) =>
  `${adjustmentsPath}?${new URLSearchParams({ materialId, status: "all" })}`
