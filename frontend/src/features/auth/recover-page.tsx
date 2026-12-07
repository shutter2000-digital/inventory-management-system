import { useEffect, useRef, useState } from "react"
import { useForm } from "react-hook-form"
import { useLocation, useNavigate } from "react-router"
import { CircleAlert, CircleCheck } from "lucide-react"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Field, FieldDescription, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field"
import { ApiError } from "@/lib/api/client"
import { useAuthSession } from "@/lib/auth/use-session"
import { AuthHeading, AuthLayout } from "./auth-layout"
import { PasswordInput } from "./password-input"
import { passwordRequirements, validNewPassword } from "./password-rules"

type Fields = { newPassword: string; confirmation: string }
type Problem = { title: string; message?: string }

const tokenPattern = /^[A-Za-z0-9_-]{43}$/

/** Reads the one-time secret from the link's fragment, which browsers never send to a server or in a Referer header. */
function readToken(hash: string | undefined) {
  const value = new URLSearchParams((hash ?? "").slice(1)).get("token")
  return value && tokenPattern.test(value) ? value : undefined
}

function feedback(error: unknown): Problem {
  const code = error instanceof ApiError ? error.code : undefined
  switch (code) {
    case "recovery.invalidToken":
      return { title: "This link has expired or was already used.", message: "Ask an administrator to send you a new link." }
    case "resource.notFound":
      return { title: "Password links are not available.", message: "Ask your system administrator for help." }
    case "request.invalid":
      return { title: "Choose a different password.", message: passwordRequirements + " Avoid common passwords." }
    case "auth.rateLimited":
      return { title: "Too many attempts.", message: "Wait a few minutes, then try again." }
    case "client.networkError":
    case "client.invalidResponse":
    case "server.unavailable":
      return { title: "The service is unavailable.", message: "Your link still works if it has not expired. Try again shortly." }
    default:
      return { title: "The password could not be saved.", message: "Try again, or ask an administrator for a new link." }
  }
}

/** Public page an emailed setup or reset link opens. Saving signs this browser out; the person then signs in. */
export function RecoverPage() {
  const { auth } = useAuthSession()
  const location = useLocation()
  const navigate = useNavigate()
  // The session check that follows success can remount this page, so the token and outcome live in the history entry.
  const remembered = location.state as { token?: string; recovered?: boolean } | null
  const [token] = useState(() => readToken(location.hash) ?? (tokenPattern.test(remembered?.token ?? "") ? remembered?.token : undefined))
  const [problem, setProblem] = useState<Problem>()
  const done = remembered?.recovered === true
  const alert = useRef<HTMLDivElement>(null)
  const { register, handleSubmit, reset, formState: { errors, isSubmitting } } = useForm<Fields>({
    defaultValues: { newPassword: "", confirmation: "" },
  })

  // Drop the secret from the address bar and history as soon as it has been read.
  useEffect(() => {
    if (location.hash) void navigate(location.pathname, { replace: true, state: token ? { token } : null })
  }, [location.hash, location.pathname, navigate, token])
  useEffect(() => { if (problem) alert.current?.focus() }, [problem])

  const save = handleSubmit(async ({ newPassword }) => {
    setProblem(undefined)
    const submit = () => auth.completeRecovery({ token: token!, newPassword })
    try {
      try {
        await submit()
      } catch (error) {
        // The antiforgery check runs before the link is examined, so a rejected token changed nothing.
        if (!(error instanceof ApiError) || error.code !== "csrf.invalid") throw error
        auth.invalidateCsrf()
        await submit()
      }
      void navigate(location.pathname, { replace: true, state: { recovered: true } })
    } catch (error) {
      setProblem(feedback(error))
    } finally {
      reset()
    }
  })

  return (
    <AuthLayout>
      <div className="p-6 md:p-8">
        <FieldGroup className="gap-5">
          {done ? <>
            <AuthHeading title="Password saved" description="Sign in with your username and new password." />
            <Alert role="status" className="border-success/40 text-success">
              <CircleCheck aria-hidden="true" />
              <AlertDescription className="text-current">The link has been used and no longer works.</AlertDescription>
            </Alert>
            <Button asChild size="lg" className="h-10"><a href="/login">Go to sign in</a></Button>
          </> : !token ? <>
            <AuthHeading title="Link not recognised" description="Open the link from your email again, or ask an administrator for a new one." />
            <Button asChild variant="outline" className="h-10"><a href="/login">Go to sign in</a></Button>
          </> : (
            <form method="post" onSubmit={(event) => void save(event)} noValidate aria-busy={isSubmitting}>
              <FieldGroup className="gap-5">
                <AuthHeading title="Choose your password" description="This link works once. You will sign in after saving." />
                {problem && <Alert ref={alert} tabIndex={-1} variant="destructive">
                  <CircleAlert aria-hidden="true" />
                  <AlertTitle>{problem.title}</AlertTitle>
                  {problem.message && <AlertDescription>{problem.message}</AlertDescription>}
                </Alert>}
                <Field data-invalid={!!errors.newPassword}>
                  <FieldLabel htmlFor="new-password">New password</FieldLabel>
                  <PasswordInput id="new-password" label="New password" autoComplete="new-password" maxLength={1024}
                    required readOnly={isSubmitting} aria-invalid={!!errors.newPassword}
                    aria-describedby={errors.newPassword ? "password-guidance new-password-error" : "password-guidance"}
                    {...register("newPassword", { validate: (value) => validNewPassword(value) || "Check the password requirements." })} />
                  {errors.newPassword && <FieldError id="new-password-error">{errors.newPassword.message}</FieldError>}
                </Field>
                <Field data-invalid={!!errors.confirmation}>
                  <FieldLabel htmlFor="password-confirmation">Confirm new password</FieldLabel>
                  <PasswordInput id="password-confirmation" label="Confirm new password" autoComplete="new-password" maxLength={1024}
                    required readOnly={isSubmitting} aria-invalid={!!errors.confirmation}
                    aria-describedby={errors.confirmation ? "confirmation-error" : undefined}
                    {...register("confirmation", { validate: (value, fields) => !!value && value === fields.newPassword || "Enter the same new password." })} />
                  {errors.confirmation && <FieldError id="confirmation-error">{errors.confirmation.message}</FieldError>}
                </Field>
                <FieldDescription id="password-guidance">{passwordRequirements}</FieldDescription>
                <Button type="submit" size="lg" className="h-10" disabled={isSubmitting}>
                  {isSubmitting ? "Saving password…" : "Save password"}
                </Button>
              </FieldGroup>
            </form>
          )}
        </FieldGroup>
      </div>
    </AuthLayout>
  )
}
