import type { FieldValues, Path, UseFormReturn } from "react-hook-form"
import { ApiError } from "@/lib/api/client"

export function writeError(error: unknown) {
  if (!(error instanceof ApiError)) return "The request could not be submitted. Check the connection and try again."
  switch (error.code) {
    case "catalogue.duplicateCode": return "A record already uses this code, name or symbol. Check the highlighted fields."
    case "resource.staleVersion": return "This record changed elsewhere. Review its current values before submitting again."
    case "catalogue.archiveBlocked": return "This record still has stock, active references or unresolved dependencies."
    case "catalogue.historyProtected": return "Recorded use protects this unit or quantity precision."
    case "catalogue.inactive": return "This record has already been archived."
    case "validation.failed":
    case "quantity.precision": return "Check the highlighted fields."
    case "auth.required":
    case "auth.forbidden":
    case "auth.passwordChangeRequired": return "Your current session cannot complete this change."
    case "csrf.invalid": return "The request token expired. Submit again to use a fresh token."
    case "client.authTransition": return "Verify your session before submitting another change."
    default: return "The change was rejected. Review the record and try again."
  }
}

export function isStale(error: unknown) {
  return error instanceof ApiError && error.code === "resource.staleVersion"
}

export function mapFormErrors<T extends FieldValues>(form: UseFormReturn<T>, fields: readonly Path<T>[],
  issues: readonly { path: unknown; message: string }[]) {
  let focused = false
  for (const issue of issues) {
    const field = fields.find((name) => name === issue.path)
    if (!field) continue
    form.setError(field, { type: "manual", message: issue.message }, { shouldFocus: !focused })
    focused = true
  }
}
