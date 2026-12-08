import { useEffect, useState, type FormEvent } from "react"
import { Link } from "react-router"
import { z } from "zod"
import { ErrorState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Field, FieldDescription, FieldLabel } from "@/components/ui/field"
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog"
import { apiRequest, ApiError, pathSegment } from "@/lib/api/client"
import type { UserDto } from "@/lib/api/generated/types.gen"
import { useAuthSession, useVerifiedStaff } from "@/lib/auth/use-session"
import { AuthHeading, AuthLayout } from "./auth-layout"
import { PasswordInput } from "./password-input"

import { demoIdentityEnabled } from "./demo-identity"
const credentialsPath = "/api/v1/auth/demo-credentials"
const linkReply = z.object({ accountId: z.uuid(), token: z.string().min(1).max(2048) })
const failure = (error: unknown, fallback: string) => error instanceof ApiError ? error.problem?.title ?? fallback : fallback

export function DemoCredentialAction({ user }: { user: UserDto }) {
  const { account, scope } = useVerifiedStaff()
  const { auth } = useAuthSession()
  const [open, setOpen] = useState(false)
  const [verified, setVerified] = useState(false)
  const [link, setLink] = useState("")
  const [problem, setProblem] = useState("")
  const [busy, setBusy] = useState(false)
  if (!demoIdentityEnabled || !account.username.toLowerCase().startsWith("demo-")
    || !account.permissions.includes("users.password.reset") || account.userId === user.id
    || !user.username.toLowerCase().startsWith("demo-")
    || user.roleCodes.some((role) => role === "SYSTEM_ADMIN" || role === "MANAGEMENT_APPROVER")) return null

  async function issue(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!verified || busy || link) return
    setBusy(true)
    setProblem("")
    try {
      const { requestToken: csrfToken } = await auth.getCsrf(scope.signal)
      const data = await apiRequest(`${credentialsPath}/${pathSegment(user.id)}/issue`, linkReply, {
        method: "POST", json: { identityVerified: true }, csrfToken, signal: scope.signal, cache: "no-store",
      })
      const hash = new URLSearchParams({ account: data.accountId, token: data.token })
      setLink(`${window.location.origin}/demo/credential#${hash}`)
    } catch (error) {
      if (!scope.signal.aborted) setProblem(failure(error, "Could not create the demo link."))
    } finally {
      setBusy(false)
    }
  }

  return <Dialog open={open} onOpenChange={(next) => {
    if (busy) return
    setOpen(next)
    setLink("")
    setVerified(false)
    setProblem("")
  }}>
    <DialogTrigger asChild><Button variant="outline">Create demo password link</Button></DialogTrigger>
    <DialogContent>
      <DialogHeader>
        <DialogTitle>Create demo password link</DialogTitle>
        <DialogDescription>Use this link with a synthetic staff account in a separate browser profile. It expires in 15 minutes.</DialogDescription>
      </DialogHeader>
      {link ? <Field>
        <FieldLabel htmlFor="demo-handoff-link">Demo password link</FieldLabel>
        <textarea id="demo-handoff-link" rows={4} readOnly value={link} onFocus={(event) => event.currentTarget.select()}
          className="w-full resize-none rounded-md border bg-background p-2 text-sm" />
      </Field> : <form className="space-y-4" onSubmit={(event) => void issue(event)}>
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={verified} onChange={(event) => setVerified(event.target.checked)} />
          I verified the synthetic staff identity
        </label>
        {problem && <ErrorState title="Link unavailable" description={problem} />}
        <Button type="submit" disabled={!verified || busy}>Create link</Button>
      </form>}
    </DialogContent>
  </Dialog>
}

export function DemoCredentialPage() {
  const { auth } = useAuthSession()
  const [claim, setClaim] = useState(() => {
    const values = new URLSearchParams(window.location.hash.slice(1))
    return linkReply.safeParse({ accountId: values.get("account"), token: values.get("token") }).data
  })
  const [problem, setProblem] = useState("")
  const [busy, setBusy] = useState(false)
  const [complete, setComplete] = useState(false)

  useEffect(() => {
    if (window.location.hash) window.history.replaceState(window.history.state, "", window.location.pathname)
  }, [])

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!claim || busy) return
    const form = event.currentTarget
    const data = new FormData(form)
    const password = data.get("password")
    if (typeof password !== "string" || password !== data.get("confirm")) {
      setProblem("Enter the same password in both fields.")
      return
    }
    setBusy(true)
    setProblem("")
    try {
      const { requestToken: csrfToken } = await auth.getCsrf()
      await apiRequest(`${credentialsPath}/complete`, z.undefined(), {
        method: "POST", json: { ...claim, password }, csrfToken, expectedStatus: 204, cache: "no-store",
      })
      setClaim(undefined)
      setComplete(true)
    } catch (error) {
      setProblem(failure(error, "Could not save the password."))
    } finally {
      form.reset()
      setBusy(false)
    }
  }

  return <AuthLayout>
    <div className="space-y-5 p-6 md:p-8">
      <AuthHeading title="Set demo password" description="For local synthetic staff accounts." />
      {complete ? <>
        <p role="status" className="text-sm">Password saved. A newly enrolled account needs activation before sign-in.</p>
        <Link className="text-sm underline" to="/login" reloadDocument>Go to sign in</Link>
      </> : claim ? <form className="space-y-4" onSubmit={(event) => void save(event)}>
        <Field>
          <FieldLabel htmlFor="demo-password">New password</FieldLabel>
          <PasswordInput id="demo-password" label="New password" name="password" autoComplete="new-password"
            required minLength={12} maxLength={1024} readOnly={busy} />
          <FieldDescription>Use at least 12 characters, including uppercase, lowercase, a number, and a symbol.</FieldDescription>
        </Field>
        <Field>
          <FieldLabel htmlFor="demo-confirm">Confirm new password</FieldLabel>
          <PasswordInput id="demo-confirm" label="Confirm new password" name="confirm" autoComplete="new-password"
            required minLength={12} maxLength={1024} readOnly={busy} />
        </Field>
        {problem && <ErrorState title="Password not saved" description={problem} />}
        <Button type="submit" disabled={busy}>Save password</Button>
      </form> : <ErrorState title="Link unavailable" description="Ask the demo administrator for a new link." />}
    </div>
  </AuthLayout>
}
