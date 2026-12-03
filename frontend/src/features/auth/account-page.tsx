import { KeyRound } from "lucide-react"
import { Link } from "react-router"
import { PageHeader } from "@/components/shared/page-header"
import { SectionHeader } from "@/components/shared/page-layout"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { roleLabels } from "@/lib/auth/permissions"
import { useAuthSession } from "@/lib/auth/use-session"

export function AccountPage() {
  const { auth, session } = useAuthSession()
  if (session.status !== "authenticated") return null
  const { account } = session

  return (
    <>
      <PageHeader title="My account" description="Your staff profile and current access."
        actions={<Button onClick={() => void auth.refresh()} variant="outline">Check session</Button>} />
      <Card className="max-w-2xl">
        <CardHeader><SectionHeader title="Staff profile" /></CardHeader>
        <CardContent>
          <dl className="grid grid-cols-1 gap-4 sm:grid-cols-2">
            <div className="min-w-0 space-y-1">
              <dt className="text-xs text-muted-foreground">Display name</dt>
              <dd className="break-words font-medium">{account.displayName}</dd>
            </div>
            <div className="min-w-0 space-y-1">
              <dt className="text-xs text-muted-foreground">Username</dt>
              <dd className="break-all font-medium">{account.username}</dd>
            </div>
            <div className="space-y-1 sm:col-span-2">
              <dt className="text-xs text-muted-foreground">Staff roles</dt>
              <dd className="flex flex-wrap gap-2">
                {account.roles.length ? account.roles.map((role) => <Badge key={role} variant="secondary">{roleLabels[role]}</Badge>)
                  : <span className="text-sm text-muted-foreground">No staff roles assigned</span>}
              </dd>
            </div>
          </dl>
          <Button asChild variant="outline" className="mt-5">
            <Link to="/app/change-password"><KeyRound aria-hidden="true" data-icon="inline-start" />Change password</Link>
          </Button>
        </CardContent>
      </Card>
    </>
  )
}
