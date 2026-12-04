import { useState } from "react"
import { useForm } from "react-hook-form"
import { useParams } from "react-router"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState } from "@/components/shared/states"
import { SectionHeader } from "@/components/shared/page-layout"
import { FieldGroup } from "@/components/ui/field"
import { Separator } from "@/components/ui/separator"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { recordPath } from "@/features/catalogue/api"
import { RecordForm, RecordSaveError, useRecordSave } from "@/features/catalogue/record-editor"
import { mapFormErrors } from "@/features/catalogue/record-errors"
import { BackToCatalogue, RecordPage } from "@/features/catalogue/record-page"
import type { SupplierDto } from "@/lib/api/generated/types.gen"
import { zCreateSupplierBody, zUpdateSupplierBody } from "@/lib/api/generated/zod.gen"

const fields = ["code", "name", "contactName", "phone", "email", "notes"] as const
function valuesFor(record?: SupplierDto) {
  return {
    code: record?.code ?? "", name: record?.name ?? "",
    contactName: record?.contactName ?? "", phone: record?.phone ?? "", email: record?.email ?? "", notes: record?.notes ?? "",
  }
}

export function SupplierFormPage() {
  const { id } = useParams()
  return id ? <RecordPage kind="suppliers">{(record, refresh) =>
    <SupplierEditor key={record.id} record={record} refresh={refresh} />}</RecordPage> : <SupplierEditor />
}

function SupplierEditor({ record, refresh }: { record?: SupplierDto; refresh?: () => void }) {
  const form = useForm({ defaultValues: valuesFor(record) })
  const { errors, isSubmitting, isDirty } = form.formState
  const [revision, setRevision] = useState(record?.version)
  const transaction = useRecordSave(form, fields, "suppliers", record?.id, refresh)
  const disabled = record?.active === false || transaction.locked
  const recordRoute = record ? recordPath("suppliers", record.id) : undefined
  const submit = form.handleSubmit(async (values) => {
    if (disabled) return
    const draft = {
      code: values.code.trim().normalize("NFC"), name: values.name.trim().normalize("NFC"),
      contactName: values.contactName.trim() || null, phone: values.phone.trim() || null,
      email: values.email.trim() || null, notes: values.notes.trim() || null,
    }
    if (draft.email && !/^[^\s@<>]+@[^\s@<>]+$/u.test(draft.email)) {
      form.setError("email", { type: "format", message: "Enter a single email address." }, { shouldFocus: true })
      return
    }
    if (draft.phone && !/[0-9]/.test(draft.phone)) {
      form.setError("phone", { type: "format", message: "Enter a phone number containing a digit." }, { shouldFocus: true })
      return
    }
    const parsed = revision !== undefined ? zUpdateSupplierBody.safeParse({ ...draft, expectedVersion: revision })
      : zCreateSupplierBody.safeParse(draft)
    if (!parsed.success) {
      mapFormErrors(form, fields, parsed.error.issues.map((issue) => ({ path: issue.path[0], message: issue.message })))
      return
    }
    await transaction.save(parsed.data)
  })

  return (
    <>
      <BackToCatalogue kind="suppliers" to={recordRoute} />
      <PageHeader title={record ? "Edit supplier" : "Add supplier"}
        description={record ? "Update the supplier reference and approved contact details." : "Add a supplier reference for deliveries."} />
      <RecordSaveError error={transaction.error} latest={record?.version !== revision ? record : undefined}
        onUseLatest={record?.active ? () => { form.reset(valuesFor(record)); setRevision(record.version); transaction.clearError() } : undefined} />
      {record?.active === false && <ErrorState title="Supplier archived" description="This record is available for historical reference." />}
      <RecordForm onSubmit={(event) => void submit(event)} dirty={isDirty} leaving={transaction.leaving} disabled={disabled}
        submitting={isSubmitting} submitLabel={record ? "Save changes" : "Create supplier"} cancelTo={recordRoute ?? "/app/suppliers"}>
        <SectionHeader title="Supplier record" />
        <FieldGroup className="grid gap-4 sm:grid-cols-2">
          <TextField id="supplier-code" label="Supplier code" readOnly={disabled} required maxLength={128}
            error={errors.code?.message} {...form.register("code")} />
          <TextField id="supplier-name" label="Supplier name" readOnly={disabled} required maxLength={200}
            error={errors.name?.message} {...form.register("name")} />
        </FieldGroup>
        <Separator />
        <SectionHeader title="Contact details" />
        <FieldGroup className="grid gap-4 sm:grid-cols-2">
          <TextField id="supplier-contact" label="Contact name" readOnly={disabled} maxLength={200}
            error={errors.contactName?.message} {...form.register("contactName")} />
          <TextField id="supplier-phone" label="Phone" type="tel" readOnly={disabled} maxLength={64}
            error={errors.phone?.message} {...form.register("phone")} />
          <TextField id="supplier-email" label="Email" type="email" readOnly={disabled} maxLength={254}
            error={errors.email?.message} {...form.register("email")} />
        </FieldGroup>
        <NotesField id="supplier-notes" label="Notes" readOnly={disabled} maxLength={1000}
          error={errors.notes?.message} {...form.register("notes")} />
      </RecordForm>
    </>
  )
}
