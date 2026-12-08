import { useId, useState, type FormEvent, type ReactNode } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { useNavigate } from "react-router"
import { TextField } from "@/components/inventory/field-control"
import { ErrorState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog"
import { ApiError, pathSegment } from "@/lib/api/client"
import { isBusinessLocked, type BusinessCommand } from "@/lib/api/business-operations"
import type { CreateStaffAccountRequest, SetStaffAccountStatusRequest, UserDto } from "@/lib/api/generated/types.gen"
import { zCreateStaffAccountResponse, zSetStaffAccountStatusResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { hasPermission, permissions as p } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { userPath } from "@/lib/navigation/user-paths"

type Draft = { username: string; displayName: string; reason: string; version: string; active: boolean }
const empty: Draft = { username: "", displayName: "", reason: "", version: "", active: false }
const accountReference = "staff_account"

function AccountDialog({ title, description, initial, fields, command, onSaved, disabled }: {
  title: string; description: string; initial: Draft; disabled?: boolean
  fields?: (draft: Draft, update: (patch: Partial<Draft>) => void) => ReactNode
  command: (draft: Draft) => BusinessCommand<UserDto>
  onSaved?: (row: UserDto) => void
}) {
  const { scope } = useVerifiedStaff()
  const queries = useQueryClient()
  const operation = useBusinessOperation()
  const [open, setOpen] = useState(false)
  const [draft, setDraft] = useState(initial)
  const [error, setError] = useState("")
  const [stale, setStale] = useState(false)
  const reasonId = useId()
  const locked = isBusinessLocked(operation.state)
  const change = (patch: Partial<Draft>) => setDraft((value) => ({ ...value, ...patch }))
  async function submit(event: FormEvent) {
    event.preventDefault()
    if (locked || stale || disabled) return
    if (!draft.reason.trim()) {
      setError("Enter a reason for this account change.")
      return
    }
    setError("")
    const outcome = await operation.submit(command(draft))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "users") })
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "audit", "security") })
      setOpen(false)
      onSaved?.(outcome.data)
    } else if (outcome.status === "unresolved") {
      setOpen(false)
    } else if (outcome.status === "rejected") {
      const failure = outcome.error
      if (failure instanceof ApiError && failure.code === "resource.staleVersion") {
        setStale(true)
        setError("This account changed. Close the dialog and review the refreshed account before trying again.")
        void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "users") })
      } else {
        setError(failure instanceof ApiError ? failure.problem?.title ?? "The account change was rejected."
          : "The account change could not be submitted.")
      }
    }
  }

  return <Dialog open={open} onOpenChange={(value) => {
    if (operation.state.phase === "submitting") return
    if (value) { setDraft(initial); setError(""); setStale(false) }
    setOpen(value)
  }}>
    <DialogTrigger asChild><Button variant="outline" disabled={locked || disabled}>{title}</Button></DialogTrigger>
    <DialogContent>
      <DialogHeader><DialogTitle>{title}</DialogTitle><DialogDescription>{description}</DialogDescription></DialogHeader>
      <form onSubmit={(event) => void submit(event)} className="space-y-4">
        <fieldset disabled={locked || stale || disabled} className="space-y-4">
          {fields?.(draft, change)}
          <TextField id={reasonId} label="Reason" required maxLength={500} value={draft.reason}
            onChange={(event) => change({ reason: event.target.value })} />
        </fieldset>
        {error && <ErrorState title="Account change not saved" description={error} />}
        <DialogFooter>
          <Button type="button" variant="ghost" onClick={() => setOpen(false)} disabled={operation.state.phase === "submitting"}>Cancel</Button>
          <Button type="submit" disabled={locked || stale || disabled}>Confirm {title.toLowerCase()}</Button>
        </DialogFooter>
      </form>
    </DialogContent>
  </Dialog>
}

export function CreateAccountAction() {
  const { account } = useVerifiedStaff()
  const navigate = useNavigate()
  const id = useId()
  if (!hasPermission(account, p.usersCreate)) return null
  return <AccountDialog title="Create account" initial={empty}
    description="Creates an inactive account with no roles or credentials. It cannot sign in until approved credential enrollment is available."
    fields={(draft, change) => <>
      <TextField id={id + "-username"} label="Username" required minLength={3} maxLength={64}
        pattern={"[A-Za-z0-9][A-Za-z0-9._\\-]{2,63}"} value={draft.username} onChange={(e) => change({ username: e.target.value })} />
      <TextField id={id + "-name"} label="Display name" required maxLength={200} value={draft.displayName}
        onChange={(e) => change({ displayName: e.target.value })} />
    </>}
    command={(draft) => {
      const body: CreateStaffAccountRequest = { username: draft.username.trim(), displayName: draft.displayName.trim(), reason: draft.reason.trim() }
      return { path: "/api/v1/users", method: "POST", action: "CreateStaffAccount", referenceType: accountReference,
        status: 201, body, response: zCreateStaffAccountResponse }
    }} onSaved={(row) => void navigate(userPath(row.id))} />
}

export function ChangeAccountStatusAction({ user, disabled }: { user: UserDto; disabled?: boolean }) {
  const { account } = useVerifiedStaff()
  if (user.id === account.userId || !hasPermission(account, p.usersStatusManage)) return null
  const path = `/api/v1/users/${pathSegment(user.id)}` as const
  const initial = { ...empty, version: user.version, active: user.isActive }
  return <AccountDialog disabled={disabled}
      title={user.isActive ? "Deactivate account" : "Activate account"}
      description={user.isActive ? "Revokes this staff member’s current sessions and prevents sign-in."
        : "Allows sign-in only if the staff member already has a credential."}
      initial={initial}
      command={(draft) => {
        const body: SetStaffAccountStatusRequest = { isActive: !draft.active, expectedVersion: draft.version, reason: draft.reason.trim() }
        return { path: `${path}/set-status`, method: "POST", action: "SetStaffAccountStatus", referenceType: accountReference,
          status: 200, body, response: zSetStaffAccountStatusResponse }
      }} />
}
