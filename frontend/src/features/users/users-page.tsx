import { useMemo } from "react"
import { useQuery } from "@tanstack/react-query"
import { useSearchParams } from "react-router"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { LocalTime } from "@/features/catalogue/record-page"
import { PageHeader } from "@/components/shared/page-header"
import { EmptyState, LoadingState } from "@/components/shared/states"
import { Badge } from "@/components/ui/badge"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import type { UserDto } from "@/lib/api/generated/types.gen"
import { meetsRequirement, userAccess } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { userPath } from "@/lib/navigation/user-paths"
import { CreateAccountDialog } from "./account-actions"
import { AccountStatus, EnrollmentPending, PasswordChangeRequired, useRoleLabel } from "./account-values"
import { roleCatalogue, usersList } from "./api"

const sorts = ["username", "displayName"] as const
const statusChoices = [["all", "All accounts"], ["true", "Active"], ["false", "Inactive"]] as const

export function UsersPage() {
  const [params, setParams] = useSearchParams()
  const { account } = useVerifiedStaff()
  const view = params.get("view") === "roles" ? "roles" : "accounts"
  return <>
    <PageHeader title="Users and roles"
      description="Review staff accounts and the permissions each role grants. Open an account to change its status or roles."
      actions={meetsRequirement(account, userAccess.create) ? <CreateAccountDialog /> : undefined} />
    <Tabs value={view} onValueChange={(value) => setParams(value === "roles" ? { view: "roles" } : {})}>
      <TabsList aria-label="Administration view">
        <TabsTrigger value="accounts">Accounts</TabsTrigger>
        <TabsTrigger value="roles">Roles</TabsTrigger>
      </TabsList>
      <TabsContent value={view}>{view === "roles" ? <RoleList /> : <AccountTable />}</TabsContent>
    </Tabs>
  </>
}

function AccountTable() {
  const { scope } = useVerifiedStaff()
  const filters = usePagedList(sorts)
  const status = filters.params.get("active")
  const active = status === "true" ? true : status === "false" ? false : undefined
  const list = useQuery({ ...usersList(scope, { ...filters.query, active }), enabled: !filters.waiting })
  const label = useRoleLabel()
  const columns = useMemo(() => accountColumns(label), [label])
  return <InventoryTable caption="Staff accounts" columns={columns} rowKey={(row) => row.id}
    result={list.data} loading={list.isPending} refreshing={list.isFetching} error={list.error}
    filters={filters} sortable={sorts} minimumWidth="min-w-156" refresh={() => void list.refetch()}
    search={{ label: "Search accounts", placeholder: "Username or display name" }}
    filtered={filters.filtered || active !== undefined} clearFilters={() => filters.clear({ active: undefined })}
    additionalFilters={<ListFilter label="Account status" value={active === undefined ? "all" : String(active)}
      choices={statusChoices} onChange={(value) => filters.setFilter("active", value)} />}
    emptyDescription="Staff accounts appear here after they are provisioned." />
}

function accountColumns(label: (code: string) => string): InventoryColumn<UserDto>[] {
  return [
    { id: "username", header: "Username", cell: ({ row }) =>
      <RecordLink to={userPath(row.original.id)}>{row.original.username}</RecordLink> },
    { id: "displayName", header: "Display name", cell: ({ row }) =>
      <span className="block max-w-64 whitespace-normal wrap-break-word">{row.original.displayName}</span> },
    { id: "roles", header: "Roles", cell: ({ row }) => <span className="block max-w-72 whitespace-normal">
      {row.original.roleCodes.length ? row.original.roleCodes.map(label).join(", ")
        : <span className="text-muted-foreground">No roles</span>}
    </span> },
    { id: "status", header: "Status", cell: ({ row }) => <span className="flex flex-wrap gap-1.5">
      <AccountStatus active={row.original.isActive} />
      {row.original.enrollmentPending ? <EnrollmentPending /> : row.original.mustChangePassword && <PasswordChangeRequired />}
    </span> },
    { id: "updatedAt", header: "Last updated", cell: ({ row }) => <LocalTime value={row.original.updatedAt} /> },
  ]
}

function RoleList() {
  const { scope } = useVerifiedStaff()
  const roles = useQuery(roleCatalogue(scope))
  if (roles.isPending) return <LoadingState label="Loading roles…" />
  if (!roles.data) return <ReadFailure error={roles.error} retry={() => void roles.refetch()} />
  if (!roles.data.length) return <EmptyState title="No roles available" description="Predefined role bundles appear here." />
  return <ul className="grid gap-4 lg:grid-cols-2" aria-label="Role bundles">
    {roles.data.map((role) => <li key={role.code}>
      <Card className="h-full">
        <CardHeader>
          <CardTitle><h2 className="text-base font-semibold">{role.displayName}</h2></CardTitle>
          <CardDescription><code>{role.code}</code></CardDescription>
        </CardHeader>
        <CardContent>
          <h3 className="mb-2 text-xs font-medium text-muted-foreground">
            {role.permissions.length === 1 ? "1 permission" : `${role.permissions.length} permissions`}
          </h3>
          <ul className="flex flex-wrap gap-1.5" aria-label={`${role.displayName} permissions`}>
            {role.permissions.map((permission) => <li key={permission}><Badge variant="outline"><code>{permission}</code></Badge></li>)}
          </ul>
        </CardContent>
      </Card>
    </li>)}
  </ul>
}
