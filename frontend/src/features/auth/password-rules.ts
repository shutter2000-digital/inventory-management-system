import { zChangePasswordRequest } from "@/lib/api/generated/zod.gen"

export const passwordRequirements =
  "Use at least 12 characters with an uppercase letter, a lowercase letter, a number and a symbol."

/** Mirrors the server's password policy so most mistakes are caught before a request; the server stays the authority. */
export function validNewPassword(value: string) {
  return zChangePasswordRequest.shape.newPassword.safeParse(value).success && value.length >= 12
    && /[A-Z]/.test(value) && /[a-z]/.test(value) && /[0-9]/.test(value) && /[^A-Za-z0-9]/.test(value)
}
