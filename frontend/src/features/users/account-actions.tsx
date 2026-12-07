import { useId, useState, type FormEvent } from "react"
import { useQuery } from "@tanstack/react-query"
import { useNavigate } from "react-router"
import { toast } from "sonner"
import { AtSign, KeyRound, ShieldCheck, UserPlus, UserRoundCheck, UserRoundX } from "lucide-react"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { ErrorState } from "@/components/shared/states"
import {
  AlertDialog, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import {
  Dialog, DialogClose, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger,
} from "@/components/ui/dialog"
import { Field, FieldDescription, FieldLabel, FieldLegend, FieldSet } from "@/components/ui/field"
import type { UserDto } from "@/lib/api/generated/types.gen"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { userPath } from "@/lib/navigation/user-paths"
import { roleCatalogue } from "./api"
import { accountWriteError, fieldError, useAccountWrite, usePasswordLink } from "./account-writes"

const usernamePattern = /^[A-Za-z0-9][A-Za-z0-9._-]{2,63}$/
const referencePattern = /^[A-Za-z0-9._-]{1,128}$/
// The server is the authority (it rejects display names, lists and hosts without a dot); this catches typing slips.
const emailPattern = /^[^\s@,;<>"]+@[^\s@,;<>"]+\.[^\s@,;<>"]+$/

type Errors = Partial<Record<"username" | "displayName" | "email" | "reason" | "roleCodes" | "authorizationReference", string>>

function text(value: string, maximum: number) {
  const trimmed = value.trim()
  // eslint-disable-next-line no-control-regex
  return trimmed.length > 0 && trimmed.length <= maximum && !/[\u0000-\u001f\u007f-\u009f]/.test(trimmed) ? trimmed : undefined
}

function reasonError(reason: string) {
  return text(reason, 500) ? undefined : "Enter a reason of up to 500 characters."
}

function emailError(email: string) {
  const trimmed = email.trim()
  return trimmed.length <= 254 && emailPattern.test(trimmed) ? undefined : "Enter one email address, such as name@example.com."
}

/** Creates an inactive account with no roles. It cannot sign in until a password setup link is used. */
export function CreateAccountDialog() {
  const navigate = useNavigate()
  const write = useAccountWrite()
  const ids = { username: useId(), displayName: useId(), email: useId(), reason: useId() }
  const [open, setOpen] = useState(false)
  const [values, setValues] = useState({ username: "", displayName: "", email: "", reason: "" })
  const [errors, setErrors] = useState<Errors>({})

  async function submit(event: FormEvent) {
    event.preventDefault()
    const displayName = text(values.displayName, 200)
    const reason = text(values.reason, 500)
    const next: Errors = {
      username: usernamePattern.test(values.username) ? undefined
        : "Use 3–64 letters, digits, dots, hyphens or underscores, starting with a letter or digit.",
      displayName: displayName ? undefined : "Enter a display name of up to 200 characters.",
      email: values.email.trim() ? emailError(values.email) : undefined,
      reason: reasonError(values.reason),
    }
    setErrors(next)
    if (Object.values(next).some(Boolean)) return
    try {
      const user = await write.mutateAsync({ kind: "create", body: {
        username: values.username, displayName: displayName!, reason: reason!, email: values.email.trim() || null,
      } })
      setOpen(false)
      toast.success("Account created", { description: "Activate it, then send a password setup link." })
      void navigate(userPath(user.id))
    } catch (error) {
      setErrors({
        username: fieldError(error, "username") ?? (accountWriteError(error).startsWith("That username") ? accountWriteError(error) : undefined),
        displayName: fieldError(error, "displayName"),
        email: fieldError(error, "email"),
        reason: fieldError(error, "reason"),
      })
    }
  }

  return (
    <Dialog open={open} onOpenChange={(next) => {
      if (write.isPending) return
      if (next) { setValues({ username: "", displayName: "", email: "", reason: "" }); setErrors({}); write.reset() }
      setOpen(next)
    }}>
      <DialogTrigger asChild><Button><UserPlus aria-hidden="true" />Create account</Button></DialogTrigger>
      <DialogContent className="w-[calc(100%-2rem)] sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Create account</DialogTitle>
          <DialogDescription>
            The account starts inactive with no roles and no password. After you activate it, send a password setup
            link to its recovery email.
          </DialogDescription>
        </DialogHeader>
        <form onSubmit={(event) => void submit(event)} noValidate className="space-y-4">
          <TextField id={ids.username} label="Username" required autoComplete="off" spellCheck={false} maxLength={64}
            description="Letters, digits, dots, hyphens or underscores. Do not use an email address."
            value={values.username} error={errors.username} disabled={write.isPending}
            onChange={(event) => setValues({ ...values, username: event.target.value })} />
          <TextField id={ids.displayName} label="Display name" required maxLength={200}
            value={values.displayName} error={errors.displayName} disabled={write.isPending}
            onChange={(event) => setValues({ ...values, displayName: event.target.value })} />
          <TextField id={ids.email} label="Recovery email" type="email" autoComplete="off" spellCheck={false} maxLength={254}
            description="Optional. Where password setup and reset links are sent. Only a masked hint is shown afterwards."
            value={values.email} error={errors.email} disabled={write.isPending}
            onChange={(event) => setValues({ ...values, email: event.target.value })} />
          <NotesField id={ids.reason} label="Reason" required maxLength={500}
            description="Recorded in the security audit, for example the request this account fulfils."
            value={values.reason} error={errors.reason} disabled={write.isPending}
            onChange={(event) => setValues({ ...values, reason: event.target.value })} />
          {write.isError && !Object.values(errors).some(Boolean) &&
            <ErrorState title="Could not create the account" description={accountWriteError(write.error)} />}
          <DialogFooter>
            <DialogClose asChild><Button variant="outline" disabled={write.isPending}>Cancel</Button></DialogClose>
            <Button type="submit" disabled={write.isPending}>{write.isPending ? "Creating…" : "Create account"}</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

/** Activates or deactivates an account at the version shown when the dialog opened. */
export function StatusControl({ user, onFailure }: { user: UserDto; onFailure: (error: unknown) => void }) {
  const write = useAccountWrite()
  const reasonId = useId()
  const [open, setOpen] = useState(false)
  const [revision, setRevision] = useState(user.version)
  const [reason, setReason] = useState("")
  const [error, setError] = useState<string>()
  const activate = !user.isActive
  const label = activate ? "Activate account" : "Deactivate account"

  async function submit(event: FormEvent) {
    event.preventDefault()
    const problem = reasonError(reason)
    setError(problem)
    if (problem) return
    try {
      await write.mutateAsync({ kind: "status", id: user.id, body: { isActive: activate, reason: reason.trim(), expectedVersion: revision } })
      setOpen(false)
      toast.success(activate ? "Account activated" : "Account deactivated",
        { description: activate ? undefined : "Its open sessions were signed out." })
    } catch (failure) {
      const field = fieldError(failure, "reason")
      if (field) { setError(field); return }
      setOpen(false)
      onFailure(failure)
    }
  }

  return (
    <AlertDialog open={open} onOpenChange={(next) => {
      if (write.isPending) return
      if (next) { setRevision(user.version); setReason(""); setError(undefined) }
      setOpen(next)
    }}>
      <AlertDialogTrigger asChild><Button variant="outline">
        {activate ? <UserRoundCheck aria-hidden="true" /> : <UserRoundX aria-hidden="true" />}{label}
      </Button></AlertDialogTrigger>
      <AlertDialogContent className="w-[calc(100%-2rem)] sm:max-w-md">
        <AlertDialogHeader>
          <AlertDialogTitle>{label}?</AlertDialogTitle>
          <AlertDialogDescription className="wrap-break-word">
            {activate
              ? user.enrollmentPending
                ? `${user.displayName} (${user.username}) will be active, but cannot sign in until a setup link sets a password.`
                : `${user.displayName} (${user.username}) will be able to sign in with their current password.`
              : `${user.displayName} (${user.username}) will be signed out everywhere and unable to sign in.`}
          </AlertDialogDescription>
        </AlertDialogHeader>
        <form onSubmit={(event) => void submit(event)} noValidate className="space-y-4">
          <NotesField id={reasonId} label="Reason" required maxLength={500} value={reason} error={error}
            disabled={write.isPending} onChange={(event) => setReason(event.target.value)} />
          <AlertDialogFooter>
            <AlertDialogCancel disabled={write.isPending}>Cancel</AlertDialogCancel>
            <Button type="submit" variant={activate ? "default" : "destructive"} disabled={write.isPending}>
              {write.isPending ? "Saving…" : label}
            </Button>
          </AlertDialogFooter>
        </form>
      </AlertDialogContent>
    </AlertDialog>
  )
}

/** Replaces an account's roles. The server enforces every grant rule; the dialog explains its decision. */
export function RolesControl({ user, onFailure }: { user: UserDto; onFailure: (error: unknown) => void }) {
  const { scope } = useVerifiedStaff()
  const roles = useQuery(roleCatalogue(scope))
  const write = useAccountWrite()
  const ids = { reason: useId(), reference: useId(), legend: useId() }
  const [open, setOpen] = useState(false)
  const [revision, setRevision] = useState(user.version)
  const [selected, setSelected] = useState<string[]>(user.roleCodes)
  const [reason, setReason] = useState("")
  const [reference, setReference] = useState("")
  const [errors, setErrors] = useState<Errors>({})

  async function submit(event: FormEvent) {
    event.preventDefault()
    const trimmedReference = reference.trim()
    const next: Errors = {
      reason: reasonError(reason),
      authorizationReference: !trimmedReference || referencePattern.test(trimmedReference) ? undefined
        : "Use up to 128 letters, digits, dots, hyphens or underscores.",
    }
    setErrors(next)
    if (Object.values(next).some(Boolean)) return
    try {
      await write.mutateAsync({ kind: "roles", id: user.id, body: {
        roleCodes: [...selected].sort(), reason: reason.trim(), expectedVersion: revision,
        authorizationReference: trimmedReference || null,
      } })
      setOpen(false)
      toast.success("Roles updated", { description: "The account's open sessions were signed out." })
    } catch (failure) {
      const fields: Errors = { reason: fieldError(failure, "reason"), authorizationReference: fieldError(failure, "authorizationReference"),
        roleCodes: fieldError(failure, "roleCodes") }
      if (Object.values(fields).some(Boolean)) { setErrors(fields); return }
      setOpen(false)
      onFailure(failure)
    }
  }

  const unchanged = [...selected].sort().join() === [...user.roleCodes].sort().join()
  return (
    <Dialog open={open} onOpenChange={(next) => {
      if (write.isPending) return
      if (next) { setRevision(user.version); setSelected(user.roleCodes); setReason(""); setReference(""); setErrors({}) }
      setOpen(next)
    }}>
      <DialogTrigger asChild><Button variant="outline"><ShieldCheck aria-hidden="true" />Change roles</Button></DialogTrigger>
      <DialogContent className="max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] overflow-y-auto sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Change roles</DialogTitle>
          <DialogDescription className="wrap-break-word">
            {user.displayName} ({user.username}) will be signed out so the new roles apply. Granting a business role needs
            verified approval evidence; until that is available, such grants are refused.
          </DialogDescription>
        </DialogHeader>
        <form onSubmit={(event) => void submit(event)} noValidate className="space-y-4">
          <FieldSet aria-describedby={errors.roleCodes ? `${ids.legend}-error` : undefined}>
            <FieldLegend id={ids.legend} variant="label">Roles</FieldLegend>
            {roles.isPending ? <p className="text-sm text-muted-foreground">Loading roles…</p>
              : !roles.data ? <p className="text-sm text-destructive">The role list could not be loaded.</p>
              : roles.data.map((role) => {
                const id = `${ids.legend}-${role.code}`
                return <Field key={role.code} orientation="horizontal" className="items-start">
                  <Checkbox id={id} className="mt-0.5" checked={selected.includes(role.code)} disabled={write.isPending}
                    onCheckedChange={(checked) => setSelected((current) => checked === true
                      ? [...new Set([...current, role.code])] : current.filter((code) => code !== role.code))} />
                  <div className="grid gap-0.5">
                    <FieldLabel htmlFor={id}>{role.displayName}</FieldLabel>
                    <FieldDescription>{role.permissions.length === 1 ? "1 permission" : `${role.permissions.length} permissions`}</FieldDescription>
                  </div>
                </Field>
              })}
            {errors.roleCodes && <p id={`${ids.legend}-error`} className="text-sm text-destructive">{errors.roleCodes}</p>}
          </FieldSet>
          <TextField id={ids.reference} label="Approval reference" maxLength={128} autoComplete="off" spellCheck={false}
            description="Optional. The approved request that authorizes a business role."
            value={reference} error={errors.authorizationReference} disabled={write.isPending}
            onChange={(event) => setReference(event.target.value)} />
          <NotesField id={ids.reason} label="Reason" required maxLength={500} value={reason} error={errors.reason}
            disabled={write.isPending} onChange={(event) => setReason(event.target.value)} />
          <DialogFooter>
            <DialogClose asChild><Button variant="outline" disabled={write.isPending}>Cancel</Button></DialogClose>
            <Button type="submit" disabled={write.isPending || unchanged || !roles.data}>
              {write.isPending ? "Saving…" : "Save roles"}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

/** Sets, replaces or removes the address password links go to. The address is never shown again, only a masked hint. */
export function RecoveryEmailControl({ user, onFailure }: { user: UserDto; onFailure: (error: unknown) => void }) {
  const write = useAccountWrite()
  const ids = { email: useId(), reason: useId() }
  const [open, setOpen] = useState(false)
  const [revision, setRevision] = useState(user.version)
  const [email, setEmail] = useState("")
  const [reason, setReason] = useState("")
  const [errors, setErrors] = useState<Errors>({})

  async function save(remove: boolean) {
    const next: Errors = { email: remove ? undefined : emailError(email), reason: reasonError(reason) }
    setErrors(next)
    if (Object.values(next).some(Boolean)) return
    try {
      await write.mutateAsync({ kind: "email", id: user.id, body: {
        email: remove ? null : email.trim(), reason: reason.trim(), expectedVersion: revision,
      } })
      setOpen(false)
      toast.success(remove ? "Recovery email removed" : "Recovery email saved",
        { description: "The account was signed out and any open password link was withdrawn." })
    } catch (failure) {
      const fields: Errors = { email: fieldError(failure, "email"), reason: fieldError(failure, "reason") }
      if (Object.values(fields).some(Boolean)) { setErrors(fields); return }
      setOpen(false)
      onFailure(failure)
    }
  }

  return (
    <Dialog open={open} onOpenChange={(next) => {
      if (write.isPending) return
      if (next) { setRevision(user.version); setEmail(""); setReason(""); setErrors({}) }
      setOpen(next)
    }}>
      <DialogTrigger asChild><Button variant="outline"><AtSign aria-hidden="true" />Recovery email</Button></DialogTrigger>
      <DialogContent className="w-[calc(100%-2rem)] sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Recovery email</DialogTitle>
          <DialogDescription className="wrap-break-word">
            {user.recoveryEmailHint
              ? `Password links for ${user.displayName} currently go to ${user.recoveryEmailHint}. `
              : `${user.displayName} has no recovery email. `}
            Saving signs the account out and withdraws any open password link.
          </DialogDescription>
        </DialogHeader>
        <form onSubmit={(event) => { event.preventDefault(); void save(false) }} noValidate className="space-y-4">
          <TextField id={ids.email} label="New recovery email" type="email" autoComplete="off" spellCheck={false} maxLength={254}
            required value={email} error={errors.email} disabled={write.isPending} onChange={(event) => setEmail(event.target.value)} />
          <NotesField id={ids.reason} label="Reason" required maxLength={500} value={reason} error={errors.reason}
            disabled={write.isPending} onChange={(event) => setReason(event.target.value)} />
          <DialogFooter>
            <DialogClose asChild><Button variant="outline" disabled={write.isPending}>Cancel</Button></DialogClose>
            {user.recoveryEmailHint && <Button type="button" variant="outline" disabled={write.isPending}
              onClick={() => void save(true)}>Remove email</Button>}
            <Button type="submit" disabled={write.isPending}>{write.isPending ? "Saving…" : "Save email"}</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

/** Emails a one-time setup link (no password yet) or reset link. The current password keeps working until it is used. */
export function PasswordLinkControl({ user, onFailure }: { user: UserDto; onFailure: (error: unknown) => void }) {
  const send = usePasswordLink()
  const reasonId = useId()
  const [open, setOpen] = useState(false)
  const [reason, setReason] = useState("")
  const [error, setError] = useState<string>()
  const label = user.enrollmentPending ? "Send setup link" : "Send reset link"

  async function submit(event: FormEvent) {
    event.preventDefault()
    const problem = reasonError(reason)
    setError(problem)
    if (problem) return
    try {
      const result = await send.mutateAsync({ id: user.id, body: { reason: reason.trim() } })
      setOpen(false)
      toast.success(result.purpose === "enrollment" ? "Setup link sent" : "Reset link sent", {
        description: `Sent to ${user.recoveryEmailHint ?? "the recovery email"}. It works once and expires ${
          new Date(result.expiresAt).toLocaleString()}.`,
      })
    } catch (failure) {
      const field = fieldError(failure, "reason")
      if (field) { setError(field); return }
      setOpen(false)
      onFailure(failure)
    }
  }

  return (
    <AlertDialog open={open} onOpenChange={(next) => {
      if (send.isPending) return
      if (next) { setReason(""); setError(undefined) }
      setOpen(next)
    }}>
      <AlertDialogTrigger asChild><Button variant="outline"><KeyRound aria-hidden="true" />{label}</Button></AlertDialogTrigger>
      <AlertDialogContent className="w-[calc(100%-2rem)] sm:max-w-md">
        <AlertDialogHeader>
          <AlertDialogTitle>{label}?</AlertDialogTitle>
          <AlertDialogDescription className="wrap-break-word">
            {`A one-time link will be emailed to ${user.recoveryEmailHint}. `}
            {user.enrollmentPending ? "It lets the person choose their first password."
              : "Their current password keeps working until they use the link."}
            {" Any earlier link stops working. Never ask anyone to share the link."}
          </AlertDialogDescription>
        </AlertDialogHeader>
        <form onSubmit={(event) => void submit(event)} noValidate className="space-y-4">
          <NotesField id={reasonId} label="Reason" required maxLength={500} value={reason} error={error}
            disabled={send.isPending} onChange={(event) => setReason(event.target.value)} />
          <AlertDialogFooter>
            <AlertDialogCancel disabled={send.isPending}>Cancel</AlertDialogCancel>
            <Button type="submit" disabled={send.isPending}>{send.isPending ? "Sending…" : label}</Button>
          </AlertDialogFooter>
        </form>
      </AlertDialogContent>
    </AlertDialog>
  )
}
