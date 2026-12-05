import type { FieldValues, Path, UseFormReturn } from "react-hook-form"
import { ApiError } from "@/lib/api/client"
import { writeError } from "@/features/catalogue/record-errors"

export function supportedPayload(body: unknown) {
  return new TextEncoder().encode(JSON.stringify(body)).length <= 131_072
}

export function stockWriteError(error: unknown): string {
  if (!(error instanceof ApiError)) return writeError(error)
  switch (error.code) {
    case "stock.openingRequired": return "A selected material still needs approved opening. Review the material lines."
    case "stock.materialInactive": return "A selected material has been archived. Review the material lines."
    case "catalogue.inactive": return "A selected record has been archived. Review your selections."
    case "resource.notFound": return "A selected record is no longer available. Review the material and supplier selections."
    case "opening.alreadyEstablished": return "Opening is already established for a material in this batch. Review the current records."
    case "opening.invalidState": return "The batch has moved to a different stage. Review the current batch before continuing."
    case "approval.selfApproval": return "An independent approver must review a batch they did not prepare."
    case "quantity.invalid": return "Review the exact quantities and the permitted stock range."
    case "operation.keyConflict": return "This operation ID is already bound to another request. Check operation status and the current records."
    case "request.tooLarge": return "The request exceeds 128 KiB. Reduce the size of the entered evidence or batch."
    default: return writeError(error)
  }
}

export function mapStockFormErrors<T extends FieldValues>(form: UseFormReturn<T>, error: unknown, fields: readonly Path<T>[]) {
  if (!(error instanceof ApiError)) return
  let focused = false
  for (const issue of error.problem?.errors ?? []) {
    const line = /^lines\[(0|[1-9][0-9]?)\]\.(quantity|materialId|baseUnitId|sourceRowReference)$/.exec(issue.path)
    const path = line ? `lines.${line[1]}.${line[2] === "materialId" || line[2] === "baseUnitId" ? "material" : line[2]}`
      : issue.path === "supplierId" ? "supplier" : issue.path
    const field = fields.find((name) => name === path)
    if (!field) continue
    form.setError(field, { type: "server", message: issue.message }, { shouldFocus: !focused })
    focused = true
  }
}
