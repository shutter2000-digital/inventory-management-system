import { ArrowUpRight, Boxes, UserRound } from "lucide-react"
import { Link } from "react-router"
import { applicationName } from "@/components/shared/brand"
import { PageHeader } from "@/components/shared/page-header"
import { SectionHeader } from "@/components/shared/page-layout"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { demoIdentityEnabled } from "@/features/auth/demo-identity"
import { canReadStock, hasAnyPermission, hasOperationalLookupScope, meetsRequirement, openingAccess, permissions, roleLabels } from "@/lib/auth/permissions"
import { useAuthSession } from "@/lib/auth/use-session"
import { balancesPath, openingPath } from "@/lib/navigation/inventory-paths"

export function WorkspacePage() {
  const { session } = useAuthSession()
  if (session.status !== "authenticated") return null
  const { account } = session
  const limitedLookup = hasOperationalLookupScope(account)
  const hasCatalogue = hasAnyPermission(account, [permissions.materialsRead, permissions.catalogueConfigure, permissions.suppliersRead])

  return (
    <>
      <PageHeader title={"Welcome, " + account.displayName} description={applicationName} />
      <section aria-label="Staff workspace" className="grid gap-4 lg:grid-cols-2">
        <Card>
          <CardHeader>
            <UserRound aria-hidden="true" className="mb-2 size-5 text-muted-foreground" />
            <SectionHeader title="My account" description="Review your account details and current staff roles." />
          </CardHeader>
          <CardContent className="space-y-4">
            <div className="flex flex-wrap gap-2">
              {account.roles.map((role) => <Badge key={role} variant="secondary">{roleLabels[role]}</Badge>)}
            </div>
            {demoIdentityEnabled && account.roles.includes("MANAGEMENT_APPROVER") && account.username.toLowerCase().startsWith("demo-") &&
              <Button asChild variant="outline"><Link to="/app/demo/role-approval">Approve demo roles</Link></Button>}
            <Button asChild variant="outline">
              <Link to="/app/account">Open account summary <ArrowUpRight aria-hidden="true" data-icon="inline-end" /></Link>
            </Button>
          </CardContent>
        </Card>
        <Card>
          <CardHeader>
            <Boxes aria-hidden="true" className="mb-2 size-5 text-muted-foreground" />
            <SectionHeader title={limitedLookup ? "Material lookup" : "Inventory modules"} />
          </CardHeader>
          <CardContent className="space-y-4">
            <p className="text-sm leading-relaxed text-muted-foreground">
              {limitedLookup
                ? "Browse active material names, codes and base units."
                : hasCatalogue ? "Open the catalogue pages available to your account from the sidebar."
                  : "Your account currently has no catalogue access."}
            </p>
            <div className="flex flex-wrap gap-2">
              {limitedLookup && <Button asChild variant="outline"><Link to="/app/materials">Open materials</Link></Button>}
              {canReadStock(account) && <Button asChild variant="outline"><Link to={balancesPath}>
                {limitedLookup ? "Check stock availability" : "View stock balances"}
              </Link></Button>}
              {meetsRequirement(account, openingAccess) && <Button asChild variant="outline"><Link to={openingPath}>Open opening stock</Link></Button>}
            </div>
          </CardContent>
        </Card>
      </section>
    </>
  )
}
