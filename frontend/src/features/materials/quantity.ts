import { zDecimalString } from "@/lib/api/generated/zod.gen"

export function thresholdValue(text: string, precision: number) {
  const value = text.trim()
  if (!value) return { value: null, error: undefined }
  if (!zDecimalString.safeParse(value).success || value.startsWith("-")) {
    return { value: null, error: "Enter a nonnegative decimal with at most 12 whole digits and six decimal places." }
  }
  const scale = value.split(".")[1]?.length ?? 0
  if (scale > precision) {
    return { value: null, error: precision === 0 ? "Use a whole number for this material."
      : `Use at most ${precision} decimal place${precision === 1 ? "" : "s"} for this material.` }
  }
  return { value, error: undefined }
}

export function isZeroQuantity(value: string) {
  return /^0(?:\.0+)?$/.test(value)
}

export function quantityMillionths(value: string) {
  const [whole, fraction = ""] = value.split(".")
  return BigInt(whole + fraction.padEnd(6, "0"))
}

export function requiredQuantity(text: string, precision: number, allowZero: boolean) {
  const parsed = thresholdValue(text, precision)
  if (parsed.error) return parsed
  if (parsed.value === null) return { value: null, error: "Enter a quantity." }
  if (!allowZero && isZeroQuantity(parsed.value)) return { value: null, error: "Enter a quantity greater than zero." }
  return parsed
}
