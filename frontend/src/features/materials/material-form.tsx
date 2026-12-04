import { useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { Controller, useForm, useWatch } from "react-hook-form"
import { useParams } from "react-router"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState } from "@/components/shared/states"
import { SectionHeader } from "@/components/shared/page-layout"
import { FieldGroup } from "@/components/ui/field"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Separator } from "@/components/ui/separator"
import { FieldControl, fieldDescription, NotesField, TextField } from "@/components/inventory/field-control"
import { catalogueDetail, recordPath } from "@/features/catalogue/api"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { RecordForm, RecordSaveError, useRecordSave } from "@/features/catalogue/record-editor"
import { mapFormErrors } from "@/features/catalogue/record-errors"
import { BackToCatalogue, RecordPage } from "@/features/catalogue/record-page"
import type { MaterialDto } from "@/lib/api/generated/types.gen"
import { zCreateMaterialBody, zUpdateMaterialBody } from "@/lib/api/generated/zod.gen"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { thresholdValue } from "./quantity"

const fields = ["code", "name", "categoryId", "baseUnitId", "quantityPrecision", "lowStockThreshold", "notes"] as const
const quantityOptions = [0, 1, 2, 3, 4, 5, 6]
const quantityDescription = "Enter a threshold in the material's base unit. Leave blank for no threshold or use 0 for an explicit zero."

function valuesFor(record?: MaterialDto) {
  return {
    code: record?.code ?? "",
    name: record?.name ?? "",
    categoryId: record?.categoryId ?? "",
    baseUnitId: record?.baseUnitId ?? "",
    quantityPrecision: String(record?.quantityPrecision ?? 0),
    lowStockThreshold: record?.lowStockThreshold ?? "",
    notes: record?.notes ?? "",
  }
}

export function MaterialFormPage() {
  const { id } = useParams()
  return id ? <RecordPage kind="materials">{(record, refresh) =>
    <MaterialEditor key={record.id} record={record} refresh={refresh} />}</RecordPage> : <MaterialEditor />
}

function MaterialEditor({ record, refresh }: { record?: MaterialDto; refresh?: () => void }) {
  const { scope } = useVerifiedStaff()
  const queries = useQueryClient()
  const [revision, setRevision] = useState(record?.version)
  const form = useForm({ defaultValues: valuesFor(record) })
  const transaction = useRecordSave(form, fields, "materials", record?.id, refresh)
  const [categoryId, unitId, precision] = useWatch({ control: form.control, name: ["categoryId", "baseUnitId", "quantityPrecision"] })
  const category = useQuery({ ...catalogueDetail(scope, "categories", categoryId), enabled: !!categoryId })
  const unit = useQuery({ ...catalogueDetail(scope, "units", unitId), enabled: !!unitId })
  const originalUnit = unitId === record?.unit.id ? record.unit : undefined
  const symbol = unit.data?.symbol ?? originalUnit?.symbol
  const allowedPrecision = unit.data?.precision ?? originalUnit?.precision
  const unitLabel = unit.data ? `${unit.data.name} (${unit.data.symbol})${unit.data.active ? "" : " · Archived"}`
    : originalUnit ? `${originalUnit.name} (${originalUnit.symbol})` : unit.isError ? "Unit unavailable" : undefined
  const categoryLabel = category.data ? `${category.data.name}${category.data.active ? "" : " · Archived"}`
    : category.isError ? "Category unavailable" : undefined
  const archived = record?.active === false
  const historical = record?.openingEstablished === true
  const disabled = archived || transaction.locked
  const { errors, isDirty, isSubmitting } = form.formState
  const recordRoute = record ? recordPath("materials", record.id) : undefined

  const submit = form.handleSubmit(async (values) => {
    if (disabled) return
    const precisionNumber = Number(values.quantityPrecision)
    if (!/^[0-6]$/.test(values.quantityPrecision) || (allowedPrecision !== undefined && precisionNumber > allowedPrecision)) {
      form.setError("quantityPrecision", { type: "precision", message: "Use a precision supported by the selected unit." }, { shouldFocus: true })
      return
    }
    const threshold = thresholdValue(values.lowStockThreshold, precisionNumber)
    if (threshold.error) {
      form.setError("lowStockThreshold", { type: "quantity", message: threshold.error }, { shouldFocus: true })
      return
    }
    const draft = {
      code: values.code.trim().normalize("NFC"), name: values.name.trim().normalize("NFC"),
      categoryId: values.categoryId, baseUnitId: values.baseUnitId, quantityPrecision: precisionNumber,
      notes: values.notes.trim() || null,
    }
    const parsed = revision !== undefined
      ? zUpdateMaterialBody.safeParse({ ...draft, expectedVersion: revision, lowStockThreshold: threshold.value })
      : zCreateMaterialBody.safeParse({ ...draft, lowStockThreshold: threshold.value ?? undefined })
    if (!parsed.success) {
      mapFormErrors(form, fields, parsed.error.issues.map((issue) => ({
        path: issue.path[0],
        message: issue.path[0] === "baseUnitId" ? "Choose an active base unit."
          : issue.path[0] === "categoryId" ? "Choose an active category." : issue.message,
      })))
      return
    }
    await transaction.save(parsed.data)
  })

  const precisionDescription = historical ? "Opening has been established. The base unit and quantity precision are protected."
    : allowedPrecision === undefined ? "Select a base unit to see its permitted precision."
      : `The selected unit allows up to ${allowedPrecision} decimal places. Use 0 for whole quantities.`

  return (
    <>
      <BackToCatalogue kind="materials" to={recordRoute} />
      <PageHeader title={record ? "Edit material" : "Add material"}
        description={record ? "Update the catalogue details for this material." : "Create a catalogue record with opening pending."} />
      <RecordSaveError error={transaction.error} latest={record?.version !== revision ? record : undefined}
        onUseLatest={record?.active ? () => { setRevision(record.version); form.reset(valuesFor(record)); transaction.clearError() } : undefined} />
      {archived && <ErrorState title="Material archived" description="This record is available for historical reference." />}
      <RecordForm onSubmit={(event) => void submit(event)} dirty={isDirty} leaving={transaction.leaving} disabled={disabled}
        submitting={isSubmitting} submitLabel={record ? "Save changes" : "Create material"} cancelTo={recordRoute ?? "/app/materials"}>
        <SectionHeader title="Identification" />
        <FieldGroup className="grid gap-4 sm:grid-cols-2">
          <TextField id="material-code" label="Material code" required maxLength={64} readOnly={disabled}
            error={errors.code?.message} {...form.register("code")} />
          <TextField id="material-name" label="Material name" required maxLength={200} readOnly={disabled}
            error={errors.name?.message} {...form.register("name")} />
          <Controller control={form.control} name="categoryId" render={({ field }) => (
            <FieldControl id="material-category" label="Category" required error={errors.categoryId?.message}>
              <OptionPicker kind="categories" id="material-category" label="Category" value={field.value} inputRef={field.ref}
                disabled={disabled} invalid={!!errors.categoryId} describedBy={fieldDescription("material-category", undefined, errors.categoryId?.message)}
                selectedLabel={categoryLabel} onSelect={(row) => {
                  if (!row) return
                  queries.setQueryData(catalogueDetail(scope, "categories", row.id).queryKey, row)
                  field.onChange(row.id)
                  form.clearErrors("categoryId")
                }} />
            </FieldControl>
          )} />
        </FieldGroup>
        <Separator />
        <SectionHeader title="Quantity settings" />
        <FieldGroup className="grid gap-4 sm:grid-cols-2">
          <Controller control={form.control} name="baseUnitId" render={({ field }) => (
            <FieldControl id="material-base-unit" label="Base unit" required error={errors.baseUnitId?.message}>
              <OptionPicker kind="units" id="material-base-unit" label="Base unit" value={field.value} inputRef={field.ref}
                disabled={disabled || historical} invalid={!!errors.baseUnitId}
                describedBy={fieldDescription("material-base-unit", undefined, errors.baseUnitId?.message)}
                selectedLabel={unitLabel} onSelect={(row) => {
                  if (!row) return
                  queries.setQueryData(catalogueDetail(scope, "units", row.id).queryKey, row)
                  field.onChange(row.id)
                  form.clearErrors("baseUnitId")
                }} />
            </FieldControl>
          )} />
          <Controller control={form.control} name="quantityPrecision" render={({ field }) => (
            <FieldControl id="material-precision" label="Quantity precision" required description={precisionDescription}
              error={errors.quantityPrecision?.message}>
              <Select value={field.value} onValueChange={field.onChange} disabled={disabled || historical || !unitId}>
                <SelectTrigger id="material-precision" ref={field.ref} className="h-9 w-full"
                  aria-invalid={!!errors.quantityPrecision}
                  aria-describedby={fieldDescription("material-precision", precisionDescription, errors.quantityPrecision?.message)}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent position="popper">
                  {quantityOptions.map((option) => <SelectItem key={option} value={String(option)}
                    disabled={allowedPrecision !== undefined && option > allowedPrecision}>
                    {option === 0 ? "0 · Whole quantities" : `${option} decimal place${option === 1 ? "" : "s"}`}
                  </SelectItem>)}
                </SelectContent>
              </Select>
            </FieldControl>
          )} />
          <TextField id="material-threshold" label={symbol ? `Low-stock threshold (${symbol})` : "Low-stock threshold"}
            inputMode={precision === "0" ? "numeric" : "decimal"} description={quantityDescription}
            error={errors.lowStockThreshold?.message} readOnly={disabled} {...form.register("lowStockThreshold")} />
        </FieldGroup>
        <Separator />
        <NotesField id="material-notes" label="Notes" maxLength={1000} readOnly={disabled}
          error={errors.notes?.message} {...form.register("notes")} />
      </RecordForm>
    </>
  )
}
