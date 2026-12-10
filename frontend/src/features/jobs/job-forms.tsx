import { useEffect, useRef, type ReactNode, type RefObject } from "react"
import type { FieldValues, Path, UseFormReturn } from "react-hook-form"
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { FieldControl, fieldDescription } from "@/components/inventory/field-control"
import { supportedPayload } from "@/components/inventory/stock-form-validation"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { mapFormErrors, writeError } from "@/features/catalogue/record-errors"
import { ApiError } from "@/lib/api/client"
import type { MaterialDto } from "@/lib/api/generated/types.gen"

export type MaterialChoice = Pick<MaterialDto, "id" | "code" | "name" | "quantityPrecision" | "openingEstablished" | "active">
  & { unitSymbol: string }

export function JobMaterialPicker({ id, label, material, onSelect, inputRef, disabled, error }: {
  id: string; label: string; material: MaterialChoice | null; onSelect: (material: MaterialChoice) => void
  inputRef?: (element: HTMLButtonElement | null) => void; disabled?: boolean; error?: string
}) {
  return <FieldControl id={id} label={label} required error={error}>
    <OptionPicker kind="materials" id={id} label={label} value={material?.id ?? ""}
      selectedLabel={material ? `${material.code} · ${material.name}` : undefined}
      disabled={disabled} invalid={!!error} describedBy={fieldDescription(id, undefined, error)} inputRef={inputRef}
      renderRecord={(record) => <>
        {record.name} <span className="text-muted-foreground">· {record.code} · {record.unit.symbol}</span>
        {!record.openingEstablished && <span className="block text-xs text-muted-foreground">Pending opening</span>}
      </>}
      onSelect={(record) => { if (record) onSelect({ ...record, unitSymbol: record.unit.symbol }) }} />
  </FieldControl>
}

export function JobFormProblem({ message, children }: { message: string; children?: ReactNode }) {
  const feedback = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (!document.activeElement?.matches('[aria-invalid="true"]')) feedback.current?.focus()
  }, [message])
  return <Alert ref={feedback} tabIndex={-1} variant="destructive" role="alert">
    <AlertTitle>{message}</AlertTitle>
    {children && <AlertDescription className="space-y-2">{children}</AlertDescription>}
  </Alert>
}

export function JobConfirmation({ open, close, confirm, trigger, title, description, action, disabled, children }: {
  open: boolean; close: () => void; confirm: () => void; trigger: RefObject<HTMLButtonElement | null>
  title: string; description: string; action: string; disabled?: boolean; children: ReactNode
}) {
  return <AlertDialog open={open} onOpenChange={(next) => { if (!next) close() }}>
    <AlertDialogContent className="max-h-[calc(100dvh-2rem)] w-[calc(100%-2rem)] max-w-3xl! overflow-y-auto"
      onCloseAutoFocus={(event) => { event.preventDefault(); trigger.current?.focus() }}>
      <AlertDialogHeader><AlertDialogTitle>{title}</AlertDialogTitle>
        <AlertDialogDescription>{description}</AlertDialogDescription>
      </AlertDialogHeader>
      {children}
      <AlertDialogFooter>
        <AlertDialogCancel>Back to form</AlertDialogCancel>
        <AlertDialogAction disabled={disabled} onClick={confirm}>{action}</AlertDialogAction>
      </AlertDialogFooter>
    </AlertDialogContent>
  </AlertDialog>
}

const jobErrors: Readonly<Record<string, string>> = {
  "job.duplicateReference": "A job already uses this reference.",
  "job.duplicateRequirement": "Include each material only once.",
  "job.requirementLimit": "A draft supports up to 100 distinct materials.",
  "job.materialInactive": "A selected material is inactive. Review your material selection.",
  "job.emptyBom": "Add at least one material requirement before reviewing activation.",
  "job.draftRequired": "This job has moved beyond draft. Review the current job.",
  "job.invalidState": "The job state changed. Review the current records.",
  "job.staleAllocationPlan": "Stock or requirements changed during review. Review the refreshed allocation plan before confirming again.",
  "job.requirementConflict": "The requirement or its remaining demand changed. Refresh the review before continuing.",
  "stock.reservationConflict": "The reservation or its remaining quantity changed. Refresh the review before continuing.",
  "stock.insufficientAvailable": "The requested quantity exceeds current free stock. Refresh the review before continuing.",
  "stock.openingRequired": "A selected material still needs approved opening.",
  "quantity.invalid": "Enter an exact positive quantity within the supported range.",
  "resource.notFound": "The job or a selected record is no longer available.",
}

export function jobWriteError(error: unknown) {
  return error instanceof ApiError && Object.hasOwn(jobErrors, error.code) ? jobErrors[error.code] : writeError(error)
}

export function needsJobRefresh(error: unknown) {
  return error instanceof ApiError && error.status === 409
    && error.code !== "job.duplicateReference" && error.code !== "operation.keyConflict"
}

export function mapJobErrors<T extends FieldValues>(
  form: UseFormReturn<T>, fields: readonly Path<T>[], error: unknown, getField: (path: string) => string = (path) => path,
) {
  if (error instanceof ApiError) {
    mapFormErrors(form, fields, (error.problem?.errors ?? []).map((issue) => ({ ...issue, path: getField(issue.path) })))
  }
}

export function reasonableEvidence(text: string, required: boolean) {
  const reason = text.trim()
  if (required && !reason) return "Enter a reason."
  if (reason.length > 1000) return "Use up to 1,000 characters."
}

export function singleLine(text: string, limit: number) {
  return text.length > 0 && text.length <= limit && !Array.from(text).some((character) => {
    const code = character.codePointAt(0)!
    return code <= 31 || (code >= 127 && code <= 159)
  })
}

export function validJobPayload(body: unknown) {
  return supportedPayload(body) ? undefined : "Keep the request under 128 KiB."
}
