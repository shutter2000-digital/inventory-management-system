import { useCallback } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link } from "react-router"
import { ArrowLeft, CircleCheck, CircleMinus, Hourglass, KeyRound } from "lucide-react"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { roleLabels } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { usersPath } from "@/lib/navigation/user-paths"
import { roleCatalogue } from "./api"

export function AccountStatus({ active }: { active: boolean }) {
  return active ? (
    <Badge variant="outline" className="border-success/30 bg-success/8 text-success">
      <CircleCheck aria-hidden="true" />Active
    </Badge>
  ) : <Badge variant="secondary"><CircleMinus aria-hidden="true" />Inactive</Badge>
}

export function PasswordChangeRequired() {
  return (
    <Badge variant="outline" className="border-warning/30 bg-warning/8 text-warning">
      <KeyRound aria-hidden="true" />Password change required
    </Badge>
  )
}

/** The account has no credential yet, so it cannot sign in until an approved enrollment sets one. */
export function EnrollmentPending() {
  return (
    <Badge variant="outline" className="border-warning/30 bg-warning/8 text-warning">
      <Hourglass aria-hidden="true" />Awaiting enrollment
    </Badge>
  )
}

/** Resolves role codes to display names from the role catalogue, falling back to known labels or the code. */
export function useRoleLabel() {
  const { scope } = useVerifiedStaff()
  const { data } = useQuery(roleCatalogue(scope))
  return useCallback((code: string) => data?.find((role) => role.code === code)?.displayName
    ?? (Object.hasOwn(roleLabels, code) ? roleLabels[code as keyof typeof roleLabels] : code), [data])
}

export function RoleNames({ codes }: { codes: readonly string[] }) {
  const label = useRoleLabel()
  if (!codes.length) return <span className="text-muted-foreground">No roles assigned</span>
  return <ul className="flex flex-wrap gap-1.5" aria-label="Assigned roles">
    {codes.map((code) => <li key={code}><Badge variant="outline">{label(code)}</Badge></li>)}
  </ul>
}

export function BackToUsers() {
  return <Button asChild variant="ghost" className="-ml-2 self-start px-2">
    <Link to={usersPath}><ArrowLeft aria-hidden="true" />Back to users</Link>
  </Button>
}
