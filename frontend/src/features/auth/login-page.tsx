import { useForm } from "react-hook-form"
import { Button } from "@/components/ui/button"
import { Field, FieldDescription, FieldError, FieldGroup, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import type { LoginRequest } from "@/lib/api/generated/types.gen"
import { zLoginRequest } from "@/lib/api/generated/zod.gen"
import { useAuthSession } from "@/lib/auth/use-session"
import { AuthHeading, AuthLayout } from "./auth-layout"
import { CredentialFeedback, SessionNotice } from "./credential-feedback"
import { PasswordInput } from "./password-input"
import { useCredentialAction } from "./use-credential-action"

export function LoginPage() {
  const { auth, session } = useAuthSession()
  const action = useCredentialAction("sign-in")
  const { register, handleSubmit, resetField, formState: { errors, isSubmitting } } = useForm<LoginRequest>({
    defaultValues: { username: "", password: "" },
  })
  const pending = isSubmitting || session.pending !== null
  const signIn = handleSubmit((values) => action.submit(async () => {
    try {
      await auth.signIn({ username: values.username.trim(), password: values.password })
    } finally {
      resetField("password")
    }
  }))

  return (
    <AuthLayout>
      <form method="post" onSubmit={(event) => void signIn(event)} noValidate aria-busy={pending}
        className="flex flex-col justify-center p-6 md:min-h-112 md:p-8">
        <FieldGroup className="gap-5">
          <AuthHeading title="Staff sign in" description="Use your assigned username and password to open the inventory workspace." />
          <SessionNotice />
          <CredentialFeedback action={action} />
          <Field data-invalid={!!errors.username}>
            <FieldLabel htmlFor="username">Username</FieldLabel>
            <Input id="username" autoComplete="username" autoCapitalize="none" spellCheck={false}
              className="h-10 text-base! md:text-sm!" maxLength={256} required readOnly={pending}
              aria-invalid={!!errors.username} aria-describedby={errors.username ? "username-error" : undefined}
              {...register("username", {
                validate: (value) => zLoginRequest.shape.username.safeParse(value.trim()).success || "Enter your username.",
              })} />
            {errors.username && <FieldError id="username-error">{errors.username.message}</FieldError>}
          </Field>
          <Field data-invalid={!!errors.password}>
            <FieldLabel htmlFor="password">Password</FieldLabel>
            <PasswordInput id="password" label="Password" autoComplete="current-password" maxLength={1024} required
              readOnly={pending} aria-invalid={!!errors.password} aria-describedby={errors.password ? "password-error" : undefined}
              {...register("password", {
                validate: (value) => zLoginRequest.shape.password.safeParse(value).success || "Enter your password.",
              })} />
            {errors.password && <FieldError id="password-error">{errors.password.message}</FieldError>}
          </Field>
          <Button type="submit" size="lg" className="h-10" disabled={pending || action.refreshing || !!action.problem?.csrf}>
            {pending ? "Signing in…" : "Sign in"}
          </Button>
          <FieldDescription className="text-center">For account help, contact your system administrator.</FieldDescription>
        </FieldGroup>
      </form>
    </AuthLayout>
  )
}
