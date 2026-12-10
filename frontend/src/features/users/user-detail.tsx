import { useQuery } from "@tanstack/react-query"
import { useParams } from "react-router"
import { z } from "zod"
import { RefreshCw } from "lucide-react"
import { DemoCredentialAction } from "@/features/auth/demo-credentials"
import { AccessDenied, PageUnavailable } from "@/app/route-states"
import { Fact, RecordDates, RecordFacts } from "@/features/catalogue/record-page"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { ApiError } from "@/lib/api/client"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { AccountStatus, BackToUsers, PasswordChangeRequired, RoleNames } from "./account-values"
import { userDetail } from "./api"
import { ApplyDemoRolesAction } from "./demo-roles"
import { ChangeAccountStatusAction } from "./account-writes"

export function UserDetailPage() {
  const { id } = useParams()
  const { scope, account } = useVerifiedStaff()
  const validId = z.uuid().safeParse(id).data
  const result = useQuery({ ...userDetail(scope, validId ?? ""), enabled: !!validId })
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
  return <>
    <BackToUsers />
    {!!result.error && <ErrorState title="Could not refresh the account"
      description="The displayed values are from the previous successful request." />}
    <PageHeader title={user.displayName} description={user.username} actions={<>
      {!result.isFetching && !result.error && <DemoCredentialAction key={`demo-credential-${user.id}`} user={user} />}
      {!result.isFetching && !result.error && <ApplyDemoRolesAction key={`demo-roles-${user.id}`} user={user} />}
      <ChangeAccountStatusAction key={user.id} user={user} disabled={result.isFetching || !!result.error} />
      <Button variant="outline" onClick={() => void result.refetch()} disabled={result.isFetching}>
        <RefreshCw className={result.isFetching ? "motion-safe:animate-spin" : undefined} aria-hidden="true" />Refresh
      </Button></>} />
    <RecordFacts>
      <Fact label="Username">
        <span className="flex flex-wrap items-center gap-2">{user.username}
          {user.id === account.userId && <Badge variant="secondary">Your account</Badge>}</span>
      </Fact>
      <Fact label="Status"><AccountStatus active={user.isActive} /></Fact>
      <Fact label="Password">{user.mustChangePassword ? <PasswordChangeRequired /> : "No change required"}</Fact>
      <Fact label="Roles"><RoleNames codes={user.roleCodes} /></Fact>
      <RecordDates createdAt={user.createdAt} updatedAt={user.updatedAt} />
    </RecordFacts>
  </>
}
