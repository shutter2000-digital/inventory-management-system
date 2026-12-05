import { Link } from "react-router"
import { LockKeyhole } from "lucide-react"
import { PageHeader } from "@/components/shared/page-header"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"

export function AccessDenied({ onReturn }: { onReturn?: () => void }) {
  return (
    <Card className="max-w-lg">
      <CardContent className="space-y-4">
        <LockKeyhole className="size-5 text-muted-foreground" aria-hidden="true" />
        <PageHeader title="Access denied" description="Your staff account does not have access to this destination." />
        <Button asChild variant="outline"><Link to="/app" onClick={onReturn}>Return to workspace</Link></Button>
      </CardContent>
    </Card>
  )
}

export function PageUnavailable({ returnTo = "/app" }: { returnTo?: "/app" | "/login" }) {
  return (
    <Card className="max-w-lg">
      <CardContent className="space-y-4">
        <PageHeader title="Page unavailable" description="Check the address or return to a page you can access." />
        <Button asChild variant="outline">
          <Link to={returnTo}>{returnTo === "/login" ? "Return to sign in" : "Return to workspace"}</Link>
        </Button>
      </CardContent>
    </Card>
  )
}
