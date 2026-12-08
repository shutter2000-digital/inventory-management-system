import { useState, type FormEvent } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { z } from "zod"
import { ErrorState } from "@/components/shared/states"
import { PageHeader } from "@/components/shared/page-header"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog"
import { Field, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Textarea } from "@/components/ui/textarea"
import { demoIdentityEnabled } from "@/features/auth/demo-identity"
import { apiRequest, ApiError, pathSegment } from "@/lib/api/client"
import type { UserDto } from "@/lib/api/generated/types.gen"
import { zUserDto } from "@/lib/api/generated/zod.gen"
import { hasPermission, permissions, roleLabels } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useAuthSession, useVerifiedStaff } from "@/lib/auth/use-session"

const base = "/api/v1/auth/demo-roles"
const roles = ["FACTORY_MANAGER", "STAFF_VIEWER", "OPERATIONAL_VIEWER"] as const
const approvedView = z.object({
  reference: z.uuid(), targetId: z.uuid(), roleCodes: z.array(z.enum(roles)),
  approverUsername: z.string(), reason: z.string(), approvedAt: z.iso.datetime({ offset: true }),
})
const tokenView = z.object({ proof: z.string().min(1).max(4096) })
const synthetic = (username: string) => username.toLowerCase().startsWith("demo-")
const errorText = (error: unknown) => error instanceof ApiError ? error.problem?.title ?? error.message : "Request failed."

function RoleCodeList({ codes }: { codes: readonly string[] }) {
  return <span>{codes.length ? codes.map((code) => roleLabels[code as keyof typeof roleLabels] ?? code).join(", ") : "No roles"}</span>
}

export function DemoRoleApprovalPage() {
  const { scope } = useVerifiedStaff()
  const { auth } = useAuthSession()
  const [accountId, setAccountId] = useState("")
  const [target, setTarget] = useState<UserDto>()
  const [selected, setSelected] = useState<string[]>([])
  const [reason, setReason] = useState("")
  const [proof, setProof] = useState("")
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState("")

  async function load(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const id = z.uuid().safeParse(accountId.trim()).data
    setTarget(undefined)
    setProof("")
    if (!id) {
      setProblem("Enter the synthetic account ID.")
      return
    }
    setBusy(true)
    setProblem("")
    try {
      const account = await apiRequest(`${base}/${pathSegment(id)}`, zUserDto, { signal: scope.signal, cache: "no-store" })
      setTarget(account)
      setSelected(account.roleCodes)
      setReason("")
    } catch (error) {
      if (!scope.signal.aborted) setProblem(errorText(error))
    } finally {
      setBusy(false)
    }
  }

  async function approve(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!target || !reason.trim() || busy) return
    setBusy(true)
    setProblem("")
    try {
      const { requestToken } = await auth.getCsrf(scope.signal)
      const reply = await apiRequest(`${base}/${pathSegment(target.id)}/approve`, tokenView, {
        method: "POST", json: { expectedVersion: target.version, roleCodes: selected, reason: reason.trim() },
        csrfToken: requestToken, signal: scope.signal, cache: "no-store",
      })
      setProof(reply.proof)
    } catch (error) {
      if (!scope.signal.aborted) setProblem(errorText(error))
    } finally {
      setBusy(false)
    }
  }

  return <>
    <PageHeader title="Approve demo role change" description="Review the full role set for a synthetic staff account." />
    <Card><CardContent className="space-y-5">
      <form onSubmit={(event) => void load(event)} className="space-y-3">
        <Field>
          <FieldLabel htmlFor="demo-role-account">Demo account ID</FieldLabel>
          <Input id="demo-role-account" required value={accountId} onChange={(event) => setAccountId(event.target.value)} disabled={busy} />
        </Field>
        <Button type="submit" variant="outline" disabled={busy}>Review account</Button>
      </form>
      {target && <div className="space-y-4">
        <h2 className="text-base font-semibold">{target.displayName} ({target.username})</h2>
        <p className="text-sm">Current roles <RoleCodeList codes={target.roleCodes} /></p>
        {proof ? <Field>
          <FieldLabel htmlFor="demo-role-proof-out">Role approval code</FieldLabel>
          <Textarea id="demo-role-proof-out" value={proof} readOnly onFocus={(event) => event.currentTarget.select()} />
        </Field> : <form onSubmit={(event) => void approve(event)} className="space-y-4">
          <fieldset disabled={busy} className="space-y-2">
            <legend className="text-sm font-medium">Approved role set</legend>
            {roles.map((code) => <label key={code} className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={selected.includes(code)}
                onChange={(event) => setSelected((previous) => event.target.checked
                  ? [...previous, code] : previous.filter((role) => role !== code))} />
              {roleLabels[code]}
            </label>)}
          </fieldset>
          <Field>
            <FieldLabel htmlFor="demo-role-reason">Reason</FieldLabel>
            <Input id="demo-role-reason" required maxLength={500} value={reason}
              onChange={(event) => setReason(event.target.value)} disabled={busy} />
          </Field>
          <Button type="submit" disabled={busy}>Approve role set</Button>
        </form>}
      </div>}
      {problem && <ErrorState title="Approval unavailable" description={problem} />}
    </CardContent></Card>
  </>
}

export function ApplyDemoRolesAction({ user }: { user: UserDto }) {
  const { account, scope } = useVerifiedStaff()
  const { auth } = useAuthSession()
  const cache = useQueryClient()
  const [open, setOpen] = useState(false)
  const [proof, setProof] = useState("")
  const [review, setReview] = useState<z.infer<typeof approvedView>>()
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState("")
  if (!demoIdentityEnabled || !hasPermission(account, permissions.usersRolesAssign) || account.userId === user.id
    || !synthetic(account.username) || !synthetic(user.username) || !user.roleCodes.every((code) => roles.some((role) => role === code)))
    return null

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || !proof.trim()) return
    setProblem("")
    setBusy(true)
    try {
      const { requestToken } = await auth.getCsrf(scope.signal)
      const path = `${base}/${pathSegment(user.id)}` as const
      const options = { method: "POST", json: { proof: proof.trim() }, csrfToken: requestToken, signal: scope.signal, cache: "no-store" as const }
      if (review) {
        await apiRequest(`${path}/apply`, zUserDto, options)
        void cache.invalidateQueries({ queryKey: protectedQueryKey(scope, "users") })
        void cache.invalidateQueries({ queryKey: protectedQueryKey(scope, "audit", "security") })
        setOpen(false)
        setProof("")
        setReview(undefined)
      } else {
        setReview(await apiRequest(`${path}/preview`, approvedView, options))
      }
    } catch (error) {
      if (!scope.signal.aborted) setProblem(errorText(error))
    } finally {
      setBusy(false)
    }
  }

  return <Dialog open={open} onOpenChange={(value) => {
    if (busy) return
    setOpen(value)
    setProof("")
    setReview(undefined)
    setProblem("")
  }}>
    <DialogTrigger asChild><Button variant="outline">Apply demo role approval</Button></DialogTrigger>
    <DialogContent>
      <DialogHeader>
        <DialogTitle>Apply demo role approval</DialogTitle>
        <DialogDescription>Share this demo account ID with the Management Approver, then review the approved change.</DialogDescription>
      </DialogHeader>
      <Field>
        <FieldLabel htmlFor="demo-role-account-id">Demo account ID</FieldLabel>
        <Input id="demo-role-account-id" readOnly value={user.id} onFocus={(event) => event.currentTarget.select()} />
      </Field>
      <form onSubmit={(event) => void submit(event)} className="space-y-4">
        {review ? <dl className="space-y-2 text-sm">
          <div><dt className="font-medium">Approved roles</dt><dd><RoleCodeList codes={review.roleCodes} /></dd></div>
          <div><dt className="font-medium">Approver</dt><dd>{review.approverUsername}</dd></div>
          <div><dt className="font-medium">Reason</dt><dd>{review.reason}</dd></div>
        </dl> : <Field>
          <FieldLabel htmlFor="demo-role-proof-in">Role approval code</FieldLabel>
          <Textarea id="demo-role-proof-in" required maxLength={4096} value={proof} readOnly={busy}
            onChange={(event) => setProof(event.target.value)} />
        </Field>}
        {problem && <ErrorState title="Role change unavailable" description={problem} />}
        <Button type="submit" disabled={busy}>{review ? "Apply approved roles" : "Review approval"}</Button>
      </form>
    </DialogContent>
  </Dialog>
}
