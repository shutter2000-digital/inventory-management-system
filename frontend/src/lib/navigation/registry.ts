import {
  Activity, ArchiveRestore, ArrowLeftRight, Box, ClipboardCheck, ClipboardList,
  Gauge, House, LayoutList, LockKeyhole, PackageCheck, ScrollText, ShieldCheck,
  SlidersHorizontal, Truck, UserRound, Users, Wrench, type LucideIcon,
} from "lucide-react"
import { matchPath } from "react-router"
import type { SessionDto } from "@/lib/api/generated/types.gen"
import {
  canReadJobReduction, canRequestJobReduction, canReadWasteReplacement, canRequestWasteReplacement,
  canReadReceiptCorrections, canRequestReceiptCorrection, canReadPostIssueWaste, canRequestPostIssueWaste, canReadWriteOffs, canRequestWriteOff, canPostIssue, canPostReceipt, canPostReturn, canPreviewJobAllocation, canReadStock, canReadStockDetail, canReadStockHistory, canRecordCount,
  hasPermission, hasStandardMaterialScope, issueAccess, jobAccess, meetsRequirement, openingAccess, permissions as p,
  receiptAccess, receiptCorrectionAccess, reconciliationAccess, postIssueWasteAccess, returnAccess, stockBalanceAccess, stockHistoryAccess, userAccess, writeOffAccess, type PermissionRequirement,
} from "@/lib/auth/permissions"
import { issuePath, returnsPath } from "./inventory-paths"
import { isJobRevision, jobsPath, newJobPath } from "./job-paths"
import { usersPath } from "./user-paths"
import { adjustmentsPath, countsPath, newCountPath, newWriteOffPath, writeOffsPath, postIssueWastePath, receiptCorrectionsPath } from "./reconciliation-paths"
import { canOpenReports, hasReportingRole, reportingAccess } from "@/lib/auth/reporting-access"

const groups = ["Overview", "Operations", "Control", "Reporting", "Administration", "Development"] as const
type Group = typeof groups[number]

export interface NavigationEntry {
  id: string
  label: string
  icon: LucideIcon
  route: `/app${string}`
  group: Group
  access: PermissionRequirement | "staff"
  availability: "implemented" | "development" | "planned"
  scope?: (account: SessionDto) => boolean
  contextual?: boolean
}

export const navigation: readonly NavigationEntry[] = [
  { id: "workspace", label: "Workspace", icon: House, route: "/app", group: "Overview", access: "staff", availability: "implemented" },
  { id: "account", label: "My account", icon: UserRound, route: "/app/account", group: "Overview", access: "staff", availability: "implemented" },
  { id: "dashboard", label: "Dashboard", icon: Gauge, route: "/app/dashboard", group: "Overview", access: reportingAccess.dashboard, scope: hasReportingRole, availability: "implemented" },
  { id: "materials", label: "Materials", icon: Box, route: "/app/materials", group: "Operations", access: { all: [p.materialsRead] }, availability: "implemented" },
  { id: "catalogue", label: "Categories and units", icon: LayoutList, route: "/app/catalogue", group: "Operations", access: { all: [p.catalogueConfigure] }, availability: "implemented" },
  { id: "suppliers", label: "Suppliers", icon: Truck, route: "/app/suppliers", group: "Operations", access: { all: [p.suppliersRead] }, availability: "implemented" },
  { id: "balances", label: "Stock balances", icon: PackageCheck, route: "/app/inventory/balances", group: "Operations", access: stockBalanceAccess, scope: canReadStock, availability: "implemented" },
  { id: "receive", label: "Receive stock", icon: PackageCheck, route: "/app/inventory/receive", group: "Operations", access: receiptAccess, scope: canPostReceipt, availability: "implemented", contextual: true },
  { id: "issue", label: "Issue stock", icon: ArrowLeftRight, route: issuePath, group: "Operations", access: issueAccess, scope: canPostIssue, availability: "implemented", contextual: true },
  { id: "returns", label: "Return stock", icon: ArchiveRestore, route: returnsPath, group: "Operations", access: returnAccess, scope: canPostReturn, availability: "implemented", contextual: true },
  { id: "movements", label: "Stock movements", icon: ArrowLeftRight, route: "/app/inventory/movements", group: "Operations", access: stockHistoryAccess, scope: canReadStockHistory, availability: "implemented" },
  { id: "jobs", label: "Jobs", icon: Wrench, route: jobsPath, group: "Operations", access: jobAccess.read, availability: "implemented" },
  { id: "counts", label: "Counts", icon: ClipboardList, route: countsPath, group: "Control", access: reconciliationAccess.counts, availability: "implemented" },
  { id: "adjustments", label: "Adjustments", icon: ClipboardCheck, route: adjustmentsPath, group: "Control", access: reconciliationAccess.adjustments, availability: "implemented" },
  { id: "write-offs", label: "Stock write-offs", icon: ClipboardCheck, route: writeOffsPath, group: "Control",
    access: writeOffAccess.read, scope: canReadWriteOffs, availability: "implemented" },
  { id: "post-issue-waste", label: "Post-issue waste", icon: ClipboardList, route: postIssueWastePath, group: "Control",
    access: postIssueWasteAccess.read, scope: canReadPostIssueWaste, availability: "implemented" },
  { id: "corrections", label: "Receipt corrections", icon: SlidersHorizontal, route: receiptCorrectionsPath, group: "Control",
    access: receiptCorrectionAccess.read, scope: canReadReceiptCorrections, availability: "implemented" },
  { id: "opening", label: "Opening stock", icon: ArchiveRestore, route: "/app/opening-stock", group: "Control", access: openingAccess, availability: "implemented" },
  { id: "reports", label: "Reports", icon: ScrollText, route: "/app/reports", group: "Reporting", access: { all: [p.reportsRead] }, scope: canOpenReports, availability: "implemented" },
  { id: "business-audit", label: "Business audit", icon: ShieldCheck, route: "/app/audit/business", group: "Reporting", access: { all: [p.businessAuditRead] }, availability: "implemented" },
  { id: "users", label: "Users and roles", icon: Users, route: usersPath, group: "Administration", access: userAccess.read, availability: "implemented" },
  { id: "security-audit", label: "Security audit", icon: LockKeyhole, route: "/app/audit/security", group: "Administration", access: { all: [p.securityAuditRead] }, availability: "implemented" },
  ...(import.meta.env.DEV ? [
    { id: "status", label: "System status", icon: Activity, route: "/app/system-status", group: "Development", access: "staff", availability: "development" },
    { id: "design-system", label: "Design system", icon: LayoutList, route: "/app/design-system", group: "Development", access: "staff", availability: "development" },
  ] as const : []),
]

export function canVisit(account: SessionDto, entry: NavigationEntry) {
  return !account.mustChangePassword && (entry.access === "staff" || meetsRequirement(account, entry.access))
    && (!entry.scope || entry.scope(account))
}

export function visibleNavigation(account: SessionDto) {
  const available = navigation.filter((entry) => entry.availability !== "planned" && !entry.contextual && canVisit(account, entry))
  return groups.flatMap((group) => {
    const entries = available.filter((entry) => entry.group === group)
    return entries.length ? [{ group, entries }] : []
  })
}

export function isDeniedDestination(account: SessionDto, path: string) {
  const allowed = detailAccess(account, path)
  if (allowed !== undefined) return !allowed
  const entry = navigation.find((item) => matchPath({ path: item.route, end: item.route === "/app" }, path))
  return !!entry && !canVisit(account, entry)
}

export function safeDestination(value: unknown, account: SessionDto) {
  if (account.mustChangePassword) return "/app/change-password"
  const entry = navigation.find((item) => item.route === value && item.availability !== "planned")
  if (entry && canVisit(account, entry)) return entry.route
  if (typeof value !== "string") return "/app"
  const allowed = detailAccess(account, value)
  if (allowed !== undefined) return allowed ? value : "/app"
  const newOrRecord = "(?:new|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}(?:/edit)?)"
  const catalogue = new RegExp(`^/app/(materials|suppliers|catalogue)/(?:categories/|units/)?${newOrRecord}$`, "i").exec(value)
  if (!catalogue) return "/app"
  const group = catalogue[1].toLowerCase()
  const parent = navigation.find((item) => item.id === group)
  if (!parent || !canVisit(account, parent) || (group === "materials" && !hasStandardMaterialScope(account))) return "/app"
  const nested = value.slice(parent.route.length + 1)
  const option = nested.startsWith("categories/") || nested.startsWith("units/")
  return option === (group === "catalogue") ? value : "/app"
}

const recordId = "[a-fA-F0-9]{8}(?:-[a-fA-F0-9]{4}){3}-[a-fA-F0-9]{12}"
const balanceDetail = new RegExp(`^/app/inventory/balances/${recordId}$`)
const historyDetail = new RegExp(`^/app/inventory/movements/(?:postings/)?${recordId}$`)
const dispositionDetail = new RegExp(`^/app/inventory/movements/${recordId}/dispositions$`)
const returnSource = new RegExp(`^${returnsPath}/${recordId}$`)
const openingDetail = new RegExp(`^/app/opening-stock/${recordId}$`)
const openingEdit = new RegExp(`^/app/opening-stock/(?:new|${recordId}/edit)$`)
const jobRecord = new RegExp(`^${jobsPath}/${recordId}(?:/(.*))?$`)
const replacementDetail = new RegExp(`^waste-replacements/${recordId}$`)
const newReplacement = new RegExp(`^waste-replacements/new/${recordId}$`)
const jobReductionDetail = new RegExp(`^reductions/${recordId}$`)
const newJobReduction = new RegExp(`^reductions/new/${recordId}$`)
const jobRequirement = new RegExp(`^requirements/(?:new|${recordId})$`)
const userDetail = new RegExp(`^${usersPath}/${recordId}$`)
const countDetail = new RegExp(`^${countsPath}/${recordId}$`)
const countRequest = new RegExp(`^${countsPath}/${recordId}/request-adjustment$`)
const writeOffDetail = new RegExp(`^${writeOffsPath}/${recordId}$`)
const wasteRequestDetail = new RegExp(`^${postIssueWastePath}/${recordId}$`)
const newWasteRequest = new RegExp(`^${postIssueWastePath}/new/${recordId}$`)
const correctionDetail = new RegExp(`^${receiptCorrectionsPath}/${recordId}$`)
const newCorrection = new RegExp(`^${receiptCorrectionsPath}/new/${recordId}$`)
const adjustmentDetail = new RegExp(`^${adjustmentsPath}/${recordId}$`)

function detailAccess(account: SessionDto, path: string) {
  return jobDetailAccess(account, path) ?? inventoryDetailAccess(account, path) ?? userDetailAccess(account, path)
    ?? reconciliationDetailAccess(account, path)
}

function reconciliationDetailAccess(account: SessionDto, path: string) {
  if (path === newCountPath) return canRecordCount(account)
  if (countDetail.test(path)) return meetsRequirement(account, reconciliationAccess.counts)
  if (countRequest.test(path)) {
    return meetsRequirement(account, reconciliationAccess.counts) && meetsRequirement(account, reconciliationAccess.request)
  }
  if (path === newWriteOffPath) return canRequestWriteOff(account)
  if (writeOffDetail.test(path)) return canReadWriteOffs(account)
  if (newWasteRequest.test(path)) return canRequestPostIssueWaste(account)
  if (wasteRequestDetail.test(path)) return canReadPostIssueWaste(account)
  if (newCorrection.test(path)) return canRequestReceiptCorrection(account)
  if (correctionDetail.test(path)) return canReadReceiptCorrections(account)
  if (adjustmentDetail.test(path)) return meetsRequirement(account, reconciliationAccess.adjustments)
}

function userDetailAccess(account: SessionDto, path: string) {
  if (userDetail.test(path)) return meetsRequirement(account, userAccess.read)
}

function jobDetailAccess(account: SessionDto, path: string) {
  if (path === newJobPath) return meetsRequirement(account, jobAccess.create)
  const match = jobRecord.exec(path)
  if (!match) return
  const section = match[1]
  if (!section || section === "reservations") return meetsRequirement(account, jobAccess.read)
  if (section === "allocation") return canPreviewJobAllocation(account)
  if (section === "issue") return meetsRequirement(account, jobAccess.read) && canPostIssue(account)
  if (section === "complete" || section === "cancel") return meetsRequirement(account, jobAccess.close)
  if (newReplacement.test(section)) return canRequestWasteReplacement(account)
  if (replacementDetail.test(section)) return canReadWasteReplacement(account)
  if (newJobReduction.test(section)) return canRequestJobReduction(account)
  if (jobReductionDetail.test(section)) return canReadJobReduction(account)
  if (jobRequirement.test(section)) return meetsRequirement(account, jobAccess.update)
  if (section.startsWith("revisions/") && isJobRevision(section.slice("revisions/".length))) {
    return meetsRequirement(account, jobAccess.read)
  }
}

function inventoryDetailAccess(account: SessionDto, path: string) {
  if (balanceDetail.test(path)) return canReadStockDetail(account)
  if (historyDetail.test(path) || dispositionDetail.test(path)) return canReadStockHistory(account)
  if (returnSource.test(path)) return canPostReturn(account)
  if (openingEdit.test(path)) return hasPermission(account, p.openingPrepare)
  if (openingDetail.test(path)) return meetsRequirement(account, openingAccess)
}
