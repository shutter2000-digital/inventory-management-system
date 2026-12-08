import { describe, expect, it } from "vitest"
import { hasAllPermissions, hasAnyPermission, hasOperationalLookupScope, hasPermission, permissions as p } from "@/lib/auth/permissions"
import { canVisit, isDeniedDestination, navigation, safeDestination, visibleNavigation } from "@/lib/navigation/registry"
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
