import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useParams } from "react-router"
import { z } from "zod"
import { RefreshCw } from "lucide-react"
import { AccessDenied, PageUnavailable } from "@/app/route-states"
import { Fact, RecordDates, RecordFacts } from "@/features/catalogue/record-page"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { ApiError } from "@/lib/api/client"
import { meetsRequirement, userAccess } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { PasswordLinkControl, RecoveryEmailControl, RolesControl, StatusControl } from "./account-actions"
import { AccountStatus, BackToUsers, EnrollmentPending, PasswordChangeRequired, RoleNames } from "./account-values"
import { accountWriteError } from "./account-writes"
import { userDetail } from "./api"

export function UserDetailPage() {
  const { id } = useParams()
  const { scope, account } = useVerifiedStaff()
  const validId = z.uuid().safeParse(id).data
  const result = useQuery({ ...userDetail(scope, validId ?? ""), enabled: !!validId })
  const [problem, setProblem] = useState<unknown>()
  const status = result.error instanceof ApiError ? result.error.status : undefined
  if (!validId || status === 404) return <><BackToUsers /><PageUnavailable /></>
  if (status === 401 || status === 403) return <AccessDenied />
  if (!result.data && result.isPending) return <LoadingState label="Loading account…" />
  if (!result.data) return <>
    <BackToUsers />
    <ErrorState title="Could not load the account" description="Check your connection and try again." />
    <Button variant="outline" className="self-start" onClick={() => void result.refetch()}>Try again</Button>
  </>

  const user = result.data
  const own = user.id === account.userId
  const failed = (error: unknown) => setProblem(error)
  return <>
    <BackToUsers />
    {!!result.error && <ErrorState title="Could not refresh the account"
      description="The displayed values are from the previous successful request." />}
    <PageHeader title={user.displayName} description={user.username} actions={<>
      {!own && meetsRequirement(account, userAccess.status) && <StatusControl user={user} onFailure={failed} />}
      {!own && meetsRequirement(account, userAccess.assignRoles) && <RolesControl user={user} onFailure={failed} />}
      {!own && meetsRequirement(account, userAccess.recovery) && <RecoveryEmailControl user={user} onFailure={failed} />}
      {!own && meetsRequirement(account, userAccess.recovery) && user.isActive && user.recoveryEmailHint &&
        <PasswordLinkControl user={user} onFailure={failed} />}
      <Button variant="outline" onClick={() => { setProblem(undefined); void result.refetch() }} disabled={result.isFetching}>
        <RefreshCw className={result.isFetching ? "motion-safe:animate-spin" : undefined} aria-hidden="true" />Refresh
      </Button>
    </>} />
    {!!problem && <ErrorState title="The account was not changed" description={accountWriteError(problem)} />}
    {own && <p className="text-sm text-muted-foreground">
      You cannot change your own roles, status or recovery email. Ask another System Administrator.
    </p>}
    <RecordFacts>
      <Fact label="Username">
        <span className="flex flex-wrap items-center gap-2">{user.username}
          {user.id === account.userId && <Badge variant="secondary">Your account</Badge>}</span>
      </Fact>
      <Fact label="Status"><AccountStatus active={user.isActive} /></Fact>
      <Fact label="Password">{user.enrollmentPending ? <EnrollmentPending />
        : user.mustChangePassword ? <PasswordChangeRequired /> : "No change required"}</Fact>
      <Fact label="Recovery email">{user.recoveryEmailHint ?? "None"}</Fact>
      <Fact label="Roles"><RoleNames codes={user.roleCodes} /></Fact>
      <RecordDates createdAt={user.createdAt} updatedAt={user.updatedAt} />
    </RecordFacts>
    {!own && <p className="text-sm text-muted-foreground">
      {!user.recoveryEmailHint ? "Add a recovery email to send a password setup or reset link."
        : !user.isActive ? "Activate the account to send a password link."
        : "Password links go only to the recovery email, work once and expire."}
    </p>}
  </>
}
