import type { SessionDto } from "@/lib/api/generated/types.gen"
import { zSessionDto } from "@/lib/api/generated/zod.gen"

export type Permission = SessionDto["permissions"][number]
type Role = SessionDto["roles"][number]

export const permissions = {
  reportsRead: "reports.read",
  reportsExport: "reports.export",
  materialsRead: "materials.read",
  materialsCreate: "materials.create",
  materialsUpdate: "materials.update",
  materialsArchive: "materials.archive",
  catalogueConfigure: "catalogue.configure",
  suppliersRead: "suppliers.read",
  suppliersCreate: "suppliers.create",
  suppliersUpdate: "suppliers.update",
  suppliersArchive: "suppliers.archive",
  stockBalanceRead: "stock.balance.read",
  stockMovementsRead: "stock.movements.read",
  stockReceiptPost: "stock.receipt.post",
  stockIssuePost: "stock.issue.post",
  stockReturnPost: "stock.return.post",
  stockWastePost: "stock.waste.post",
  stockWriteOffRequest: "stock.writeoff.request",
  stockPostIssueWasteRequest: "stock.postissuewaste.request",
  directorDecide: "controls.director.decide",
  stockCorrectionRequest: "stock.correction.request",
  stockCorrectionApprove: "stock.correction.approve",
  jobsRead: "jobs.read",
  jobsCreate: "jobs.create",
  jobsUpdate: "jobs.update",
  jobsActivate: "jobs.activate",
  jobsReserve: "jobs.reserve",
  jobsRelease: "jobs.release",
  jobsClose: "jobs.close",
  jobsExceptionRequest: "jobs.exception.request",
  jobsExceptionApprove: "jobs.exception.approve",
  countsRead: "counts.read",
  countsRecord: "counts.record",
  adjustmentsRead: "adjustments.read",
  adjustmentsRequest: "adjustments.request",
  adjustmentsApprove: "adjustments.approve",
  openingPrepare: "opening.prepare",
  openingApprove: "opening.approve",
  businessAuditRead: "audit.business.read",
  usersRead: "users.read",
  usersCreate: "users.create",
  usersStatusManage: "users.status.manage",
  usersRolesAssign: "users.roles.assign",
  securityAuditRead: "audit.security.read",
} as const satisfies Record<string, Permission>

const knownPermissions = new Set<string>(zSessionDto.shape.permissions.element.options)

export const roleLabels: Record<Role, string> = {
  MANAGEMENT_APPROVER: "Management Approver",
  FACTORY_MANAGER: "Factory Manager",
  STAFF_VIEWER: "Staff Viewer",
  OPERATIONAL_VIEWER: "Operational Viewer",
  SYSTEM_ADMIN: "System Administrator",
}

export type PermissionRequirement =
  | { all: readonly [Permission, ...Permission[]]; any?: never }
  | { any: readonly [Permission, ...Permission[]]; all?: never }

export function hasPermission(account: SessionDto, permission: string) {
  return !account.mustChangePassword && knownPermissions.has(permission)
    && account.permissions.some((grant) => grant === permission)
}

export function hasAllPermissions(account: SessionDto, required: readonly string[]) {
  return required.length > 0 && required.every((permission) => hasPermission(account, permission))
}

export function hasAnyPermission(account: SessionDto, required: readonly string[]) {
  return required.some((permission) => hasPermission(account, permission))
}

export function meetsRequirement(account: SessionDto, requirement: PermissionRequirement) {
  return requirement.all ? hasAllPermissions(account, requirement.all) : hasAnyPermission(account, requirement.any)
}

export function hasOperationalLookupScope(account: SessionDto) {
  return hasPermission(account, permissions.materialsRead)
    && account.roles.includes("OPERATIONAL_VIEWER")
    && !hasStandardMaterialScope(account)
}

export function hasStandardMaterialScope(account: SessionDto) {
  return hasPermission(account, permissions.materialsRead) && hasStandardInventoryRole(account)
}

function hasStandardInventoryRole(account: SessionDto) {
  return account.roles.some((role) => role === "MANAGEMENT_APPROVER" || role === "FACTORY_MANAGER" || role === "STAFF_VIEWER")
}

export const stockBalanceAccess = { all: [permissions.stockBalanceRead, permissions.materialsRead] } as const
export const stockHistoryAccess = { all: [permissions.stockMovementsRead] } as const
export const receiptAccess = { all: [permissions.stockReceiptPost, ...stockBalanceAccess.all, permissions.stockMovementsRead] } as const
export const issueAccess = { all: [permissions.stockIssuePost, ...stockBalanceAccess.all, permissions.stockMovementsRead] } as const
export const jobIssueAccess = { all: [...issueAccess.all, permissions.jobsRead] } as const
export const returnAccess = { all: [permissions.stockReturnPost, ...stockBalanceAccess.all, permissions.stockMovementsRead] } as const
export const openingAccess = { any: [permissions.openingPrepare, permissions.openingApprove] } as const
export const jobAccess = {
  read: { all: [permissions.jobsRead] },
  create: { all: [permissions.jobsRead, permissions.jobsCreate] },
  update: { all: [permissions.jobsRead, permissions.jobsUpdate] },
  preview: { all: [permissions.jobsRead, ...stockBalanceAccess.all] },
  activate: { all: [permissions.jobsRead, permissions.jobsActivate, permissions.jobsReserve] },
  reserve: { all: [permissions.jobsRead, permissions.jobsReserve] },
  release: { all: [permissions.jobsRead, permissions.jobsRelease] },
  reallocate: { all: [permissions.jobsRead, permissions.jobsRelease, permissions.jobsReserve] },
  close: { all: [permissions.jobsRead, permissions.jobsClose] },
} as const satisfies Record<string, PermissionRequirement>

export const jobReductionAccess = {
  read: { any: [permissions.jobsExceptionRequest, permissions.jobsExceptionApprove] },
  request: { all: [permissions.jobsRead, permissions.jobsActivate, permissions.jobsExceptionRequest] },
  decide: { all: [permissions.jobsRead, permissions.jobsExceptionApprove, permissions.directorDecide] },
} as const satisfies Record<string, PermissionRequirement>

export function canRequestJobReduction(account: SessionDto) {
  return account.roles.includes("FACTORY_MANAGER") && meetsRequirement(account, jobReductionAccess.request)
}

export function canDecideJobReduction(account: SessionDto) {
  return meetsRequirement(account, jobReductionAccess.decide)
}

export function canReadJobReduction(account: SessionDto) {
  return canRequestJobReduction(account) || canDecideJobReduction(account)
}

export const wasteReplacementAccess = {
  read: { any: [permissions.jobsExceptionRequest, permissions.jobsExceptionApprove] },
  request: { all: [permissions.jobsRead, permissions.jobsExceptionRequest, ...stockBalanceAccess.all, permissions.stockMovementsRead] },
  decide: { all: [permissions.jobsRead, permissions.jobsExceptionApprove, permissions.directorDecide,
    ...stockBalanceAccess.all, permissions.stockMovementsRead] },
} as const satisfies Record<string, PermissionRequirement>

export function canRequestWasteReplacement(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, wasteReplacementAccess.request)
}

export function canDecideWasteReplacement(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, wasteReplacementAccess.decide)
}

export function canReadWasteReplacement(account: SessionDto) {
  return canRequestWasteReplacement(account) || canDecideWasteReplacement(account)
}

export const exceptionalClosureAccess = {
  read: jobReductionAccess.read,
  request: { all: [permissions.jobsRead, permissions.jobsClose, permissions.jobsExceptionRequest] },
  decide: jobReductionAccess.decide,
} as const satisfies Record<string, PermissionRequirement>

export function canRequestExceptionalClosure(account: SessionDto) {
  return account.roles.includes("FACTORY_MANAGER") && meetsRequirement(account, exceptionalClosureAccess.request)
}

export function canReadExceptionalClosure(account: SessionDto) {
  return canRequestExceptionalClosure(account) || meetsRequirement(account, exceptionalClosureAccess.decide)
}

export function canPreviewJobAllocation(account: SessionDto) {
  return meetsRequirement(account, jobAccess.preview) && canReadStockDetail(account)
}

export function canReadStock(account: SessionDto) {
  return meetsRequirement(account, stockBalanceAccess)
    && (hasStandardInventoryRole(account) || account.roles.includes("OPERATIONAL_VIEWER"))
}

export function canReadStockDetail(account: SessionDto) {
  return meetsRequirement(account, stockBalanceAccess) && hasStandardInventoryRole(account)
}

export const reconciliationAccess = {
  counts: { all: [permissions.countsRead] },
  record: { all: [permissions.countsRead, permissions.countsRecord] },
  adjustments: { all: [permissions.adjustmentsRead] },
  request: { all: [permissions.adjustmentsRead, permissions.adjustmentsRequest] },
  decide: { all: [permissions.adjustmentsRead, permissions.adjustmentsApprove] },
} as const satisfies Record<string, PermissionRequirement>

export const writeOffAccess = {
  read: { any: [permissions.stockWriteOffRequest, permissions.directorDecide] },
  request: { all: [permissions.stockWriteOffRequest, ...stockBalanceAccess.all, permissions.stockMovementsRead] },
  decide: { all: [permissions.directorDecide, permissions.stockWastePost, ...stockBalanceAccess.all, permissions.stockMovementsRead] },
} as const satisfies Record<string, PermissionRequirement>

export function canReadWriteOffs(account: SessionDto) {
  return canRequestWriteOff(account) || canDecideWriteOff(account)
}

export function canRequestWriteOff(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, writeOffAccess.request)
}

export function canDecideWriteOff(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, writeOffAccess.decide)
}

export const postIssueWasteAccess = {
  read: { any: [permissions.stockPostIssueWasteRequest, permissions.directorDecide] },
  request: { all: [permissions.stockPostIssueWasteRequest, permissions.jobsRead, ...stockBalanceAccess.all, permissions.stockMovementsRead] },
  decide: { all: [...writeOffAccess.decide.all, permissions.jobsRead] },
} as const satisfies Record<string, PermissionRequirement>

export function canReadPostIssueWaste(account: SessionDto) {
  return canRequestPostIssueWaste(account) || canDecidePostIssueWaste(account)
}

export function canRequestPostIssueWaste(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, postIssueWasteAccess.request)
}

export function canDecidePostIssueWaste(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, postIssueWasteAccess.decide)
}

export const receiptCorrectionAccess = {
  read: { any: [permissions.stockCorrectionRequest, permissions.stockCorrectionApprove] },
  request: { all: [permissions.stockCorrectionRequest, ...stockBalanceAccess.all, permissions.stockMovementsRead] },
  decide: { all: [permissions.stockCorrectionApprove, permissions.directorDecide, ...stockBalanceAccess.all, permissions.stockMovementsRead] },
} as const satisfies Record<string, PermissionRequirement>

export function canReadReceiptCorrections(account: SessionDto) {
  return canRequestReceiptCorrection(account) || canDecideReceiptCorrection(account)
}

export function canRequestReceiptCorrection(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, receiptCorrectionAccess.request)
}

export function canDecideReceiptCorrection(account: SessionDto) {
  return hasStandardInventoryRole(account) && meetsRequirement(account, receiptCorrectionAccess.decide)
}

export function canRecordCount(account: SessionDto) {
  return meetsRequirement(account, reconciliationAccess.record) && canReadStockDetail(account)
}

export function canReadStockHistory(account: SessionDto) {
  return meetsRequirement(account, stockHistoryAccess) && hasStandardInventoryRole(account)
}

export function canPostReceipt(account: SessionDto) {
  return meetsRequirement(account, receiptAccess) && hasStandardInventoryRole(account)
}

export function canPostIssue(account: SessionDto) {
  return meetsRequirement(account, issueAccess) && hasStandardInventoryRole(account)
}

export function canPostReturn(account: SessionDto) {
  return meetsRequirement(account, returnAccess) && hasStandardInventoryRole(account)
}

export const supplierDetails = [permissions.suppliersRead, permissions.suppliersUpdate] as const

export const userAccess = {
  read: { all: [permissions.usersRead] },
  roles: { any: [permissions.usersRead, permissions.usersRolesAssign] },
} as const satisfies Record<string, PermissionRequirement>
