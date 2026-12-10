import { quantityMillionths } from "@/features/materials/quantity"
import { validReason } from "@/features/reconciliation/evidence"
import type { ExceptionalClosureLineDto, ExceptionalClosureMaterialDto } from "@/lib/api/generated/types.gen"
import type { ClosureVariant } from "./exceptional-closure-api"

type Evidence = { amount: string; reference: string; shortfall: string; retention: string }
type Result = { line: ExceptionalClosureLineDto } | { field: keyof Evidence; message: string }

export function validateSettlement(variant: ClosureVariant, material: ExceptionalClosureMaterialDto, input: Evidence): Result {
  const amount = input.amount.trim()
  if (!/^(0|[1-9][0-9]{0,21})([.][0-9]{1,6})?$/.test(amount) || (amount.split(".")[1]?.length ?? 0) > Number(material.precision))
    return { field: "amount", message: "Enter an exact nonnegative quantity using the material's precision." }
  const accounted = quantityMillionths(amount)
  if (accounted + quantityMillionths(material.waste) !== quantityMillionths(material.issued))
    return { field: "amount", message: "This quantity and recorded waste must account for all net issued stock." }

  const cancelling = variant === "cancelWithIssuedMaterial"
  const target = quantityMillionths(material.installationTarget)
  const reference = input.reference.trim()
  const hasControlCharacter = Array.from(reference).some((character) => {
    const code = character.charCodeAt(0)
    return code < 32 || code === 127
  })
  if (!/[\p{L}\p{N}]/u.test(reference) || reference.length > 128 || hasControlCharacter)
    return { field: "reference", message: "Enter a valid site or installation evidence reference." }
  if (!cancelling && (accounted > target || (variant === "completeWithSettlement" && accounted !== target)))
    return { field: "amount", message: "Check this quantity against the installation target for the selected closure type." }

  const shortfall = variant === "completeUnderConsumption" && accounted < target
  const retained = cancelling && accounted > 0n
  if (shortfall && !validReason(input.shortfall))
    return { field: "shortfall", message: "Explain the verified difference from the installation target." }
  if (retained && !validReason(input.retention))
    return { field: "retention", message: "Explain why the issued material cannot be reclaimed now." }
  return { line: { requirementId: material.requirementId, accountedQuantity: amount, evidenceReference: reference,
    shortfallReason: shortfall ? input.shortfall.trim() : undefined, retentionReason: retained ? input.retention.trim() : undefined } }
}
