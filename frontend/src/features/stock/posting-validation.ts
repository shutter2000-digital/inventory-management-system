import type { FieldValues, Path, UseFormReturn } from "react-hook-form"
import { stockWriteError } from "@/components/inventory/stock-form-validation"
import { ApiError } from "@/lib/api/client"
import { quantityMillionths } from "@/features/materials/quantity"

export function hasMeaningfulText(text: string) {
  return text.length <= 1000 && /[\p{L}\p{N}]/u.test(text)
}

export function addWithinLimit(totals: Map<string, bigint>, key: string, value: string, limit: string) {
  const total = (totals.get(key) ?? 0n) + quantityMillionths(value)
  totals.set(key, total)
  return total <= quantityMillionths(limit)
}

export function postingError(error: unknown) {
  if (error instanceof ApiError) switch (error.code) {
    case "stock.dispositionCapacity": return "The return capacity changed. Review the current capacity before confirming again."
    case "stock.returnSourceIneligible": return "This material cannot be returned to usable stock. Refer the original issue to the Factory Manager."
    case "stock.insufficientAvailable": return "Free stock no longer covers the requested issue. Review the current available quantity."
    case "stock.reservationConflict": return "A selected reservation changed. Review its remaining quantity."
    case "job.requirementConflict": return "The approved requirement or its unallocated demand changed. Review the job."
    case "job.invalidState": return "The job no longer accepts this issue. Review its current status."
  }
  return stockWriteError(error)
}

export function mapPostingErrors<T extends FieldValues>(
  form: UseFormReturn<T>, error: unknown, field: (apiPath: string) => Path<T> | undefined,
) {
  if (!(error instanceof ApiError)) return
  let focused = false
  for (const item of error.problem?.errors ?? []) {
    const path = field(item.path.replace(/\[(\d+)\]/g, ".$1"))
    if (!path) continue
    form.setError(path, { type: "server", message: item.message }, { shouldFocus: !focused })
    focused = true
  }
}
