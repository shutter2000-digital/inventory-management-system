import { describe, expect, it } from "vitest"
import { canDecideWasteReplacement, canRequestWasteReplacement, canDecideJobReduction, canReadJobReduction, canRequestJobReduction, canDecidePostIssueWaste, canDecideReceiptCorrection, canRequestReceiptCorrection, canDecideWriteOff, canRequestPostIssueWaste, canRequestWriteOff, hasAllPermissions, hasAnyPermission, hasOperationalLookupScope, hasPermission, permissions as p } from "@/lib/auth/permissions"
import { canVisit, isDeniedDestination, navigation, safeDestination, visibleNavigation } from "@/lib/navigation/registry"
import { newReceiptCorrectionPath, receiptCorrectionPath, receiptCorrectionsPath, newWasteRequestPath, newWriteOffPath, postIssueWastePath, wasteRequestPath, writeOffPath, writeOffsPath } from "@/lib/navigation/reconciliation-paths"
import { jobReductionPath, newJobReductionPath, newWasteReplacementPath, wasteReplacementPath } from "@/lib/navigation/job-paths"
import { administrator, operationalViewer } from "./fixtures/staff"

function entry(id: string) {
  const item = navigation.find((candidate) => candidate.id === id)
  if (!item) throw new Error("Unknown navigation example.")
  return item
}

describe("permission-aware presentation", () => {
  it("checks effective grants independently of role names and rejects unknown grants", () => {
    expect(hasPermission(administrator, p.reportsRead)).toBe(false)
    expect(hasPermission({ ...administrator, permissions: [p.reportsRead] }, p.reportsRead)).toBe(true)
    expect(hasPermission(administrator, "inventory.owner")).toBe(false)
    expect(hasAllPermissions(operationalViewer, [])).toBe(false)
    expect(hasAnyPermission(operationalViewer, [])).toBe(false)
  })

  it("uses AND and OR rules from the navigation registry", () => {
    expect(canVisit(operationalViewer, entry("balances"))).toBe(true)
    expect(canVisit({ ...operationalViewer, permissions: [p.stockBalanceRead] }, entry("balances"))).toBe(false)
    expect(canVisit({ ...operationalViewer, permissions: [p.openingPrepare] }, entry("opening"))).toBe(true)
    expect(canVisit({ ...operationalViewer, permissions: [p.openingApprove] }, entry("opening"))).toBe(true)
    expect(canVisit(operationalViewer, entry("opening"))).toBe(false)
  })

  it("keeps Operational Viewers limited and uses the union of actual grants for combined roles", () => {
    expect(hasOperationalLookupScope(operationalViewer)).toBe(true)
    for (const id of ["suppliers", "movements", "jobs", "reports", "business-audit"]) {
      expect(canVisit(operationalViewer, entry(id))).toBe(false)
    }
    const combined = {
      ...operationalViewer,
      roles: [...operationalViewer.roles, "STAFF_VIEWER" as const],
      permissions: [...operationalViewer.permissions, p.suppliersRead, p.reportsRead],
    }
    expect(hasOperationalLookupScope(combined)).toBe(false)
    expect(canVisit(combined, entry("balances"))).toBe(true)
    expect(canVisit(combined, entry("suppliers"))).toBe(true)
    expect(canVisit(combined, entry("reports"))).toBe(false)
    expect(visibleNavigation(combined).flatMap((group) => group.entries).map((item) => item.id))
      .not.toContain("reports")
    expect(visibleNavigation({ ...combined, mustChangePassword: true })).toEqual([])
  })

  it("requires the write-off appointment and full standard stock scope", () => {
    const stockGrants = [p.materialsRead, p.stockBalanceRead, p.stockMovementsRead]
    const standard = { ...operationalViewer, roles: ["MANAGEMENT_APPROVER" as const], permissions: [...stockGrants, p.stockWastePost] }
    const requester = { ...standard, permissions: [...stockGrants, p.stockWriteOffRequest] }
    const reviewer = { ...standard, permissions: [...standard.permissions, p.directorDecide] }
    const id = "33000000-0000-4000-8000-000000000002"
    expect(canVisit(standard, entry("write-offs"))).toBe(false)
    expect(canVisit({ ...reviewer, roles: operationalViewer.roles }, entry("write-offs"))).toBe(false)
    expect(canVisit({ ...reviewer, permissions: [p.directorDecide, p.stockWastePost] }, entry("write-offs"))).toBe(false)
    expect(canVisit(requester, entry("write-offs"))).toBe(true)
    expect(canRequestWriteOff(requester)).toBe(true)
    expect(canDecideWriteOff(requester)).toBe(false)
    expect(canDecideWriteOff(reviewer)).toBe(true)
    expect(safeDestination(writeOffPath(id), reviewer)).toBe(writeOffPath(id))
    expect(safeDestination(newWriteOffPath, reviewer)).toBe("/app")
    expect(safeDestination(writeOffsPath, standard)).toBe("/app")
  })

  it("requires job visibility as well as the post-issue waste appointment", () => {
    const stockGrants = [p.materialsRead, p.stockBalanceRead, p.stockMovementsRead]
    const standard = { ...operationalViewer, roles: ["MANAGEMENT_APPROVER" as const] }
    const requester = { ...standard, permissions: [...stockGrants, p.jobsRead, p.stockPostIssueWasteRequest] }
    const reviewer = { ...standard, permissions: [...stockGrants, p.jobsRead, p.stockWastePost, p.directorDecide] }
    const noJobs = { ...requester, permissions: [...stockGrants, p.stockPostIssueWasteRequest] }
    const id = "33000000-0000-4000-8000-000000000002"
    expect(canRequestPostIssueWaste(requester)).toBe(true)
    expect(canDecidePostIssueWaste(requester)).toBe(false)
    expect(canDecidePostIssueWaste(reviewer)).toBe(true)
    expect(canVisit(noJobs, entry("post-issue-waste"))).toBe(false)
    expect(canVisit(requester, entry("post-issue-waste"))).toBe(true)
    expect(safeDestination(newWasteRequestPath(id), requester)).toBe(newWasteRequestPath(id))
    expect(safeDestination(newWasteRequestPath(id), reviewer)).toBe("/app")
    expect(safeDestination(wasteRequestPath(id), reviewer)).toBe(wasteRequestPath(id))
    expect(safeDestination(postIssueWastePath, noJobs)).toBe("/app")
  })

  it("requires receipt correction grants, stock scope, and an independent Director appointment", () => {
    const stockGrants = [p.materialsRead, p.stockBalanceRead, p.stockMovementsRead]
    const standard = { ...operationalViewer, roles: ["MANAGEMENT_APPROVER" as const] }
    const requester = { ...standard, permissions: [...stockGrants, p.stockCorrectionRequest] }
    const unappointed = { ...standard, permissions: [...stockGrants, p.stockCorrectionApprove] }
    const director = { ...standard, permissions: [...unappointed.permissions, p.directorDecide] }
    const id = "33000000-0000-4000-8000-000000000002"
    expect(canRequestReceiptCorrection(requester)).toBe(true)
    expect(canDecideReceiptCorrection(requester)).toBe(false)
    expect(canDecideReceiptCorrection(unappointed)).toBe(false)
    expect(canDecideReceiptCorrection(director)).toBe(true)
    expect(canVisit({ ...director, roles: operationalViewer.roles }, entry("corrections"))).toBe(false)
    expect(canVisit({ ...director, permissions: director.permissions.filter((grant) => grant !== p.stockMovementsRead) },
      entry("corrections"))).toBe(false)
    expect(safeDestination(receiptCorrectionsPath, requester)).toBe(receiptCorrectionsPath)
    expect(safeDestination(newReceiptCorrectionPath(id), requester)).toBe(newReceiptCorrectionPath(id))
    expect(safeDestination(newReceiptCorrectionPath(id), director)).toBe("/app")
    expect(safeDestination(receiptCorrectionPath(id), director)).toBe(receiptCorrectionPath(id))
    expect(isDeniedDestination(operationalViewer, receiptCorrectionPath(id))).toBe(true)
  })

  it("scopes reduction routes to the Factory Manager and appointed Director", () => {
    const id = "33000000-0000-4000-8000-000000000002"
    const requestGrants = [p.jobsRead, p.jobsActivate, p.jobsExceptionRequest]
    const manager = { ...operationalViewer, roles: ["FACTORY_MANAGER" as const], permissions: requestGrants }
    const management = { ...manager, roles: ["MANAGEMENT_APPROVER" as const], permissions: [p.jobsRead, p.jobsExceptionApprove] }
    const director = { ...management, permissions: [...management.permissions, p.directorDecide] }
    const newPath = newJobReductionPath(id, id)
    const detail = jobReductionPath(id, id)
    expect(canRequestJobReduction(manager)).toBe(true)
    expect(canRequestJobReduction({ ...management, permissions: requestGrants })).toBe(false)
    expect(canReadJobReduction(management)).toBe(false)
    expect(canDecideJobReduction(director)).toBe(true)
    expect(safeDestination(newPath, manager)).toBe(newPath)
    expect(safeDestination(newPath, director)).toBe("/app")
    expect(safeDestination(detail, director)).toBe(detail)
    expect(isDeniedDestination(management, detail)).toBe(true)
  })

  it("requires job and standard stock scope when opening replacement requests", () => {
    const id = "33000000-0000-4000-8000-000000000002"
    const stock = [p.jobsRead, p.materialsRead, p.stockBalanceRead, p.stockMovementsRead]
    const manager = { ...operationalViewer, roles: ["FACTORY_MANAGER" as const], permissions: [...stock, p.jobsExceptionRequest] }
    const director = { ...manager, roles: ["MANAGEMENT_APPROVER" as const], permissions: [...stock, p.jobsExceptionApprove, p.directorDecide] }
    const withoutStock = { ...director, permissions: [p.jobsRead, p.jobsExceptionApprove, p.directorDecide] }
    const newPath = newWasteReplacementPath(id, id)
    const detail = wasteReplacementPath(id, id)
    expect(canRequestWasteReplacement(manager)).toBe(true)
    expect(canRequestWasteReplacement({ ...manager, roles: operationalViewer.roles })).toBe(false)
    expect(canDecideWasteReplacement(director)).toBe(true)
    expect(canDecideWasteReplacement(withoutStock)).toBe(false)
    expect(safeDestination(newPath, manager)).toBe(newPath)
    expect(safeDestination(newPath, director)).toBe("/app")
    expect(safeDestination(detail, director)).toBe(detail)
    expect(isDeniedDestination(withoutStock, detail)).toBe(true)
  })

  it("allows only available internal destinations and prioritizes mandatory password change", () => {
    expect(safeDestination("/app/account", administrator)).toBe("/app/account")
    for (const value of ["https://example.invalid/app", "//example.invalid", "/app/../login", "/app/account?next=//example.invalid",
      "/app/admin/users/not-a-uuid", "/app/change-password", "/signup", undefined]) {
      expect(safeDestination(value, administrator)).toBe("/app")
    }
    const account = "/app/admin/users/33000000-0000-4000-8000-000000000002"
    expect(safeDestination("/app/admin/users", administrator)).toBe("/app/admin/users")
    expect(safeDestination(account, administrator)).toBe(account)
    expect(safeDestination("/app/admin/users", operationalViewer)).toBe("/app")
    expect(safeDestination(account, operationalViewer)).toBe("/app")
    expect(isDeniedDestination(operationalViewer, account)).toBe(true)
    expect(isDeniedDestination(administrator, account)).toBe(false)
    expect(safeDestination("/app/account", { ...administrator, mustChangePassword: true })).toBe("/app/change-password")
  })
})
