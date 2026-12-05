import { useEffect, type ReactNode } from "react"
import { Link, Navigate, Outlet, useLocation, useSearchParams } from "react-router"
import { Brand } from "@/components/shared/brand"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import type { SessionDto } from "@/lib/api/generated/types.gen"
import { hasStandardMaterialScope, meetsRequirement, type PermissionRequirement } from "@/lib/auth/permissions"
import { useAuthSession } from "@/lib/auth/use-session"
import { isDeniedDestination, safeDestination } from "@/lib/navigation/registry"
import { AccessDenied, PageUnavailable } from "./route-states"

export function SessionRoot() {
  const { auth, session } = useAuthSession()
  useEffect(() => auth.watch(), [auth])
  if (session.status === "checking" || session.status === "unavailable") {
    return (
      <main className="grid min-h-dvh place-items-center bg-muted px-4 py-8">
        <div className="w-full max-w-sm space-y-5">
          <Brand />
          <Card>
            <CardContent className="space-y-4">
              {session.status === "checking" ? <LoadingState label="Verifying your session…" /> : (
                <>
                  <h1 className="text-xl font-semibold">Session unavailable</h1>
                  <ErrorState title={session.notice?.message ?? "We couldn’t verify your session."}
                    description="Check your connection and try again." />
                  <Button onClick={() => void auth.refresh()} disabled={!!session.pending}>Check session</Button>
                </>
              )}
            </CardContent>
          </Card>
        </div>
      </main>
    )
  }
  return <Outlet />
}

export function EntryRoute() {
  const { session } = useAuthSession()
  const target = session.status === "authenticated" ? "/app"
    : session.status === "password-required" ? "/app/change-password" : "/login"
  return <Navigate to={target} replace />
}

export function PublicAuthRoute() {
  const { session } = useAuthSession()
  const location = useLocation()
  const [search] = useSearchParams()
  if (session.status === "authenticated" || session.status === "password-required") {
    return <Navigate to={safeDestination(location.state?.returnTo ?? search.get("returnTo"), session.account)} replace />
  }
  return <Outlet />
}

export function ProtectedRoute({ passwordChange = false }: { passwordChange?: boolean }) {
  const { session } = useAuthSession()
  const location = useLocation()
  if (session.status === "anonymous" || session.status === "invalidated") {
    return <Navigate to="/login" state={{ returnTo: location.pathname }} replace />
  }
  if (session.status === "password-required" && !passwordChange) return <Navigate to="/app/change-password" replace />
  if (session.status !== "authenticated" && session.status !== "password-required") return null
  return <Outlet key={session.scope.generation} />
}

export function PermissionGate({ requirement, scope, fallback = null, children }: {
  requirement: PermissionRequirement; scope?: (account: SessionDto) => boolean; fallback?: ReactNode; children: ReactNode
}) {
  const { session } = useAuthSession()
  return session.status === "authenticated" && !session.pending && !session.denied
    && meetsRequirement(session.account, requirement) && (!scope || scope(session.account))
    ? children : fallback
}

export function PermissionRoute({ requirement, scope }: {
  requirement: PermissionRequirement; scope?: (account: SessionDto) => boolean
}) {
  return <PermissionGate requirement={requirement} scope={scope} fallback={<AccessDenied />}><Outlet /></PermissionGate>
}

export function StandardMaterialRoute() {
  const { session } = useAuthSession()
  return session.status === "authenticated" && hasStandardMaterialScope(session.account) ? <Outlet /> : <AccessDenied />
}

export function AppRouteFallback() {
  const { pathname } = useLocation()
  const { session } = useAuthSession()
  return session.status === "authenticated" && isDeniedDestination(session.account, pathname)
    ? <AccessDenied />
    : <PageUnavailable />
}

export function PublicNotFound() {
  const { session } = useAuthSession()
  if (session.status === "password-required") return <Navigate to="/app/change-password" replace />
  return (
    <main className="grid min-h-dvh place-items-center bg-muted px-4">
      <div className="w-full max-w-md space-y-5">
        <Brand />
        <PageUnavailable returnTo={session.status === "authenticated" ? "/app" : "/login"} />
      </div>
    </main>
  )
}

export function NavigationError() {
  return (
    <main className="grid min-h-dvh place-items-center bg-muted px-4">
      <div className="w-full max-w-md space-y-5">
        <Brand />
        <ErrorState title="This page could not load." description="Return to the workspace and try again." />
        <Button asChild variant="outline"><Link to="/">Go to workspace</Link></Button>
      </div>
    </main>
  )
}
