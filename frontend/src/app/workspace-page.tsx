import { ArrowUpRight, Boxes, UserRound } from "lucide-react"
import { Link } from "react-router"
import { applicationName } from "@/components/shared/brand"
import { PageHeader } from "@/components/shared/page-header"
import { SectionHeader } from "@/components/shared/page-layout"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { hasOperationalLookupScope, roleLabels } from "@/lib/auth/permissions"
import { useAuthSession } from "@/lib/auth/use-session"

export function WorkspacePage() {
  const { session } = useAuthSession()
  if (session.status !== "authenticated") return null
  const { account } = session
  const limitedLookup = hasOperationalLookupScope(account)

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
            <Button asChild variant="outline">
              <Link to="/app/account">Open account summary <ArrowUpRight aria-hidden="true" data-icon="inline-end" /></Link>
            </Button>
          </CardContent>
        </Card>
        <Card>
          <CardHeader>
            <Boxes aria-hidden="true" className="mb-2 size-5 text-muted-foreground" />
            <SectionHeader title={limitedLookup ? "Stock lookup" : "Inventory modules"} />
          </CardHeader>
          <CardContent>
            <p className="text-sm leading-relaxed text-muted-foreground">
              {limitedLookup
                ? "This account is scoped to active material names, codes, units and availability. Stock lookup pages are still in development."
                : "Business modules are still in development. Use your account page to review your current role or change your password."}
            </p>
          </CardContent>
        </Card>
      </section>
    </>
  )
}
