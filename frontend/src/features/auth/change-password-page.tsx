import { useForm } from "react-hook-form"
import { Link } from "react-router"
import { Button } from "@/components/ui/button"
import { Field, FieldDescription, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field"
import type { ChangePasswordRequest } from "@/lib/api/generated/types.gen"
import { zChangePasswordRequest } from "@/lib/api/generated/zod.gen"
import { useAuthSession } from "@/lib/auth/use-session"
import { AuthHeading, AuthLayout } from "./auth-layout"
import { CredentialFeedback, SessionNotice } from "./credential-feedback"
import { PasswordInput } from "./password-input"
import { useCredentialAction } from "./use-credential-action"

type PasswordFields = ChangePasswordRequest & { confirmation: string }

const requirements = "Use at least 12 characters with an uppercase letter, a lowercase letter, a number and a symbol."

function validNewPassword(value: string) {
  return zChangePasswordRequest.shape.newPassword.safeParse(value).success && value.length >= 12
    && /[A-Z]/.test(value) && /[a-z]/.test(value) && /[0-9]/.test(value) && /[^A-Za-z0-9]/.test(value)
}

export function ChangePasswordPage() {
  const { auth, session } = useAuthSession()
  const action = useCredentialAction("change-password")
  const logout = useCredentialAction("sign-out")
  const { register, handleSubmit, reset, formState: { errors, isSubmitting } } = useForm<PasswordFields>({
    defaultValues: { currentPassword: "", newPassword: "", confirmation: "" },
  })
  const required = session.status === "password-required"
  const busy = session.pending !== null || isSubmitting
  const change = handleSubmit(({ currentPassword, newPassword }) => action.submit(async () => {
    try {
      await auth.changePassword({ currentPassword, newPassword })
    } finally {
      reset()
    }
  }))

  return (
    <AuthLayout>
      <form method="post" onSubmit={(event) => void change(event)} noValidate aria-busy={busy} className="p-6 md:p-8">
        <FieldGroup className="gap-5">
          <AuthHeading title={required ? "Set a new password" : "Change password"} description={required
            ? "Change your temporary password before opening the workspace."
            : "Update your staff password. You’ll sign in again after saving."} />
          <SessionNotice />
          <CredentialFeedback action={action} />
          <CredentialFeedback action={logout} />
          <Field data-invalid={!!errors.currentPassword}>
            <FieldLabel htmlFor="current-password">Current password</FieldLabel>
            <PasswordInput id="current-password" label="Current password" autoComplete="current-password" maxLength={1024}
              required readOnly={busy} aria-invalid={!!errors.currentPassword}
              aria-describedby={errors.currentPassword ? "current-password-error" : undefined}
              {...register("currentPassword", {
                validate: (value) => zChangePasswordRequest.shape.currentPassword.safeParse(value).success || "Enter your current password.",
              })} />
            {errors.currentPassword && <FieldError id="current-password-error">{errors.currentPassword.message}</FieldError>}
          </Field>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field data-invalid={!!errors.newPassword}>
              <FieldLabel htmlFor="new-password">New password</FieldLabel>
              <PasswordInput id="new-password" label="New password" autoComplete="new-password" maxLength={1024}
                required readOnly={busy} aria-invalid={!!errors.newPassword}
                aria-describedby={errors.newPassword ? "password-guidance new-password-error" : "password-guidance"}
                {...register("newPassword", { validate: (value) => validNewPassword(value) || "Check the password requirements." })} />
              {errors.newPassword && <FieldError id="new-password-error">{errors.newPassword.message}</FieldError>}
            </Field>
            <Field data-invalid={!!errors.confirmation}>
              <FieldLabel htmlFor="password-confirmation">Confirm new password</FieldLabel>
              <PasswordInput id="password-confirmation" label="Confirm new password" autoComplete="new-password" maxLength={1024}
                required readOnly={busy} aria-invalid={!!errors.confirmation}
                aria-describedby={errors.confirmation ? "confirmation-error" : undefined}
                {...register("confirmation", { validate: (value, fields) => !!value && value === fields.newPassword || "Enter the same new password." })} />
              {errors.confirmation && <FieldError id="confirmation-error">{errors.confirmation.message}</FieldError>}
            </Field>
          </div>
          <FieldDescription id="password-guidance">{requirements}</FieldDescription>
          <Button type="submit" size="lg" className="h-10" disabled={busy || action.refreshing || !!action.problem?.csrf}>
            {session.pending === "password-change" || isSubmitting ? "Saving password…" : "Save password"}
          </Button>
          {required ? (
            <Button type="button" variant="outline" className="h-10"
              disabled={busy || logout.refreshing || !!logout.problem?.csrf} onClick={() => void logout.submit(auth.signOut)}>
              {session.pending === "sign-out" ? "Signing out…" : "Sign out"}
            </Button>
          ) : (
            <div className="text-center">
              <Link className="text-sm underline underline-offset-4" to="/app/account">Back to account</Link>
            </div>
          )}
        </FieldGroup>
      </form>
    </AuthLayout>
  )
}
