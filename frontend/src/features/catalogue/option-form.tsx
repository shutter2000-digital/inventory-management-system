import { useState } from "react"
import { Controller, useForm } from "react-hook-form"
import { useParams } from "react-router"
import { PageUnavailable } from "@/app/route-states"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState } from "@/components/shared/states"
import { FieldGroup } from "@/components/ui/field"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { FieldControl, fieldDescription, TextField } from "@/components/inventory/field-control"
import { zCreateMaterialCategoryBody, zCreateUnitOfMeasureBody, zUpdateMaterialCategoryBody,
  zUpdateUnitOfMeasureBody } from "@/lib/api/generated/zod.gen"
import { catalogueHome, recordPath, type CatalogueRecordFor } from "./api"
import { RecordForm, RecordSaveError, useRecordSave } from "./record-editor"
import { mapFormErrors } from "./record-errors"
import { BackToCatalogue, RecordPage } from "./record-page"

type Kind = "categories" | "units"
const fields = ["code", "name", "symbol", "precision"] as const
const precisionOptions = [0, 1, 2, 3, 4, 5, 6]
const precisionHelp = "Choose 0 for whole quantities. Once a unit has recorded use, its meaning is protected."

function valuesFor(record?: CatalogueRecordFor<Kind>) {
  const unit = record && "symbol" in record ? record : undefined
  return { code: record?.code ?? "", name: record?.name ?? "", symbol: unit?.symbol ?? "", precision: String(unit?.precision ?? 0) }
}

export function OptionFormPage() {
  const { id, kind } = useParams()
  if (kind !== "categories" && kind !== "units") return <PageUnavailable />
  return id ? <RecordPage kind={kind}>{(record, refresh) =>
    <OptionEditor key={record.id} kind={kind} record={record} refresh={refresh} />}</RecordPage> : <OptionEditor key={kind} kind={kind} />
}

function OptionEditor({ kind, record, refresh }: { kind: Kind; record?: CatalogueRecordFor<Kind>; refresh?: () => void }) {
  const [revision, setRevision] = useState(record?.version)
  const form = useForm({ defaultValues: valuesFor(record) })
  const { errors, isDirty, isSubmitting } = form.formState
  const transaction = useRecordSave(form, fields, kind, record?.id, refresh)
  const unit = kind === "units"
  const label = unit ? "unit" : "category"
  const disabled = record?.active === false || transaction.locked
  const recordRoute = record ? recordPath(kind, record.id) : undefined

  const submit = form.handleSubmit(async (values) => {
    if (disabled) return
    const nameAndCode = { name: values.name.trim().normalize("NFC"), code: values.code.trim().normalize("NFC") }
    const draft = unit ? { ...nameAndCode, symbol: values.symbol.trim().normalize("NFC"), precision: Number(values.precision) }
      : nameAndCode
    const create = unit ? zCreateUnitOfMeasureBody : zCreateMaterialCategoryBody
    const update = unit ? zUpdateUnitOfMeasureBody : zUpdateMaterialCategoryBody
    const parsed = revision === undefined ? create.safeParse(draft) : update.safeParse({ ...draft, expectedVersion: revision })
    if (!parsed.success) {
      mapFormErrors(form, fields, parsed.error.issues.map((issue) => ({ path: issue.path[0], message: issue.message })))
      return
    }
    await transaction.save(parsed.data)
  })

  return (
    <>
      <BackToCatalogue kind={kind} to={recordRoute} />
      <PageHeader title={record ? `Edit ${label}` : `Add ${label}`}
        description={unit ? "Set the unit symbol and maximum precision for material quantities."
          : "Define a category that staff can use to find and group materials."} />
      <RecordSaveError error={transaction.error} latest={record?.version !== revision ? record : undefined}
        onUseLatest={record?.active ? () => { setRevision(record.version); form.reset(valuesFor(record)); transaction.clearError() } : undefined} />
      {record?.active === false && <ErrorState title={unit ? "Unit archived" : "Category archived"}
        description="This record is available for historical reference." />}
      <RecordForm onSubmit={(event) => void submit(event)} dirty={isDirty} leaving={transaction.leaving} disabled={disabled}
        submitting={isSubmitting} submitLabel={record ? "Save changes" : `Create ${label}`} cancelTo={recordRoute ?? catalogueHome(kind)}>
        <FieldGroup className="grid gap-4 sm:grid-cols-2">
          <TextField id="option-code" label={unit ? "Unit code" : "Category code"} required readOnly={disabled} maxLength={64}
            error={errors.code?.message} {...form.register("code")} />
          <TextField id="option-name" label={unit ? "Unit name" : "Category name"} required readOnly={disabled} maxLength={200}
            error={errors.name?.message} {...form.register("name")} />
          {unit && <>
            <TextField id="unit-symbol" label="Unit symbol" required readOnly={disabled} maxLength={32}
              error={errors.symbol?.message} {...form.register("symbol")} />
            <Controller control={form.control} name="precision" render={({ field }) => (
              <FieldControl id="unit-precision" label="Maximum precision" description={precisionHelp} required error={errors.precision?.message}>
                <Select value={field.value} onValueChange={field.onChange} disabled={disabled}>
                  <SelectTrigger id="unit-precision" className="h-9 w-full" ref={field.ref}
                    aria-invalid={!!errors.precision} aria-describedby={fieldDescription("unit-precision", precisionHelp, errors.precision?.message)}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent position="popper">
                    {precisionOptions.map((option) => <SelectItem key={option} value={String(option)}>
                      {option === 0 ? "0 · Whole quantities" : `${option} decimal place${option === 1 ? "" : "s"}`}
                    </SelectItem>)}
                  </SelectContent>
                </Select>
              </FieldControl>
            )} />
          </>}
        </FieldGroup>
      </RecordForm>
    </>
  )
}
