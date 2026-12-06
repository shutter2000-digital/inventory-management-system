import type { ComponentProps, ReactNode } from "react"
import { Field, FieldDescription, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Textarea } from "@/components/ui/textarea"
import { Checkbox } from "@/components/ui/checkbox"

export function FieldControl({ id, label, description, error, required, children }: {
  id: string; label: string; description?: string; error?: string; required?: boolean; children: ReactNode
}) {
  return (
    <Field data-invalid={!!error}>
      <FieldLabel htmlFor={id}>{label}{required && <span aria-hidden="true">*</span>}</FieldLabel>
      {children}
      {description && <FieldDescription id={`${id}-description`}>{description}</FieldDescription>}
      {error && <FieldError id={`${id}-error`}>{error}</FieldError>}
    </Field>
  )
}

export function fieldDescription(id: string, description?: string, error?: string) {
  return [description && `${id}-description`, error && `${id}-error`].filter(Boolean).join(" ") || undefined
}

type TextFieldProps = { label: string; id: string; description?: string; error?: string }
export function TextField({ id, label, description, error, required, ...props }: TextFieldProps & ComponentProps<typeof Input>) {
  return <FieldControl id={id} label={label} description={description} error={error} required={required}>
    <Input id={id} required={required} aria-invalid={!!error} aria-describedby={fieldDescription(id, description, error)}
      className="h-9 text-base sm:text-sm" {...props} />
  </FieldControl>
}

export function NotesField({ id, label, description, error, required, ...props }: TextFieldProps & ComponentProps<typeof Textarea>) {
  return <FieldControl id={id} label={label} description={description} error={error} required={required}>
    <Textarea id={id} required={required} aria-invalid={!!error} aria-describedby={fieldDescription(id, description, error)}
      className="min-h-24 text-base sm:text-sm" {...props} />
  </FieldControl>
}

export function AttestationField({ id, label, error, ...props }: Omit<TextFieldProps, "description"> & ComponentProps<typeof Checkbox>) {
  return <div className="space-y-1">
    <Field orientation="horizontal" data-invalid={!!error} className="items-start">
      <Checkbox id={id} className="mt-0.5" aria-invalid={!!error} aria-describedby={fieldDescription(id, undefined, error)} {...props} />
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
    </Field>
    {error && <FieldError id={`${id}-error`}>{error}</FieldError>}
  </div>
}
