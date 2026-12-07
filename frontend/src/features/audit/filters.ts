import { z } from "zod"
import type { AuditFilters } from "./api"

// Mirrors the API's exact-filter rules so an invalid value is reported here instead of being sent.
const actionPattern = /^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)*$/
const targetTypePattern = /^[a-z][a-z0-9_]{0,63}$/
const controlCharacter = /\p{Cc}/u

export const filterKeys = ["action", "actor", "targetType", "targetId", "from", "to"] as const
export type FilterKey = typeof filterKeys[number]
export type FilterValues = Record<FilterKey, string>
export type FilterErrors = Partial<Record<FilterKey, string>>


export function readFilters(params: URLSearchParams): FilterValues {
  return Object.fromEntries(filterKeys.map((key) => [key, params.get(key)?.trim() ?? ""])) as FilterValues
}

export function validateFilters(values: FilterValues): FilterErrors {
  const errors: FilterErrors = {}
  if (values.action && (values.action.length > 128 || !actionPattern.test(values.action)))
    errors.action = "Use an exact action code, such as PostStockReceipt or auth.signIn.succeeded."
  if (values.actor && !z.uuid().safeParse(values.actor).success) errors.actor = "Use a staff account ID."
  if (values.targetType && !targetTypePattern.test(values.targetType))
    errors.targetType = "Use a lower-case target type, such as stock_posting."
  if (values.targetId && (values.targetId.length > 128 || controlCharacter.test(values.targetId)))
    errors.targetId = "Use a target ID of at most 128 characters."
  for (const key of ["from", "to"] as const)
    if (values[key] && !z.iso.date().safeParse(values[key]).success) errors[key] = "Use a calendar date."
  if (!errors.from && !errors.to && values.from && values.to && values.from > values.to)
    errors.to = "Choose an end date on or after the start date."
  return errors
}

/** Dates are whole UTC days: `from` starts its day and `to` includes its whole day (the API range is half-open). */
export function toApiFilters(values: FilterValues): Omit<AuditFilters, "page" | "pageSize" | "sort" | "direction"> | undefined {
  if (Object.keys(validateFilters(values)).length) return undefined
  return {
    action: values.action || undefined,
    actorId: values.actor || undefined,
    targetType: values.targetType || undefined,
    targetId: values.targetId || undefined,
    from: values.from ? `${values.from}T00:00:00Z` : undefined,
    to: values.to ? `${nextDay(values.to)}T00:00:00Z` : undefined,
  }
}

function nextDay(date: string) {
  const day = new Date(`${date}T00:00:00Z`)
  day.setUTCDate(day.getUTCDate() + 1)
  return day.toISOString().slice(0, 10)
}
