import type { SessionDto } from "@/lib/api/generated/types.gen"
import { meetsRequirement, permissions as p } from "./permissions"

export const reportingAccess = {
  dashboard: { all: [p.reportsRead, p.stockBalanceRead, p.materialsRead, p.stockMovementsRead, p.jobsRead] },
  balances: { all: [p.reportsRead, p.stockBalanceRead, p.materialsRead] },
  movements: { all: [p.reportsRead, p.stockMovementsRead] },
  jobs: { all: [p.reportsRead, p.jobsRead] },
  returnsWaste: { all: [p.reportsRead, p.stockMovementsRead, p.jobsRead] },
  counts: { all: [p.reportsRead, p.countsRead] },
  adjustments: { all: [p.reportsRead, p.countsRead, p.adjustmentsRead] },
} as const

export type ReportView = Exclude<keyof typeof reportingAccess, "dashboard">

export function hasReportingRole(account: SessionDto) {
  return account.roles.some((role) => role === "MANAGEMENT_APPROVER" || role === "FACTORY_MANAGER")
}

export function canOpenReports(account: SessionDto) {
  return hasReportingRole(account) && Object.entries(reportingAccess)
    .some(([key, requirement]) => key !== "dashboard" && meetsRequirement(account, requirement))
}
