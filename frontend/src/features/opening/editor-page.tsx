import { useEffect, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { ArrowLeft } from "lucide-react"
import { useFieldArray, useForm, useWatch, type Path } from "react-hook-form"
import { Link, useNavigate, useParams } from "react-router"
import { z } from "zod"
import { TextField } from "@/components/inventory/field-control"
import { MaterialLines, materialSelection, type MaterialLineInput } from "@/components/inventory/material-lines"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { mapStockFormErrors, stockWriteError, supportedPayload } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { requiredQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import type { OpeningBatchDto } from "@/lib/api/generated/types.gen"
import { zOpeningCreateRequest } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { hasStandardMaterialScope } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { batchPath, openingPath } from "@/lib/navigation/inventory-paths"
import { batchQuery, createBatchCommand, replaceBatchCommand } from "./api"
import { OpeningLines, openingStatusLabels, useOpeningMaterials } from "./batch-evidence"

type OpeningDraft = { baselineDate: string; sourceReference: string; lines: MaterialLineInput[] }
const emptyLine = (): MaterialLineInput => ({ material: null, quantity: "", sourceRowReference: "" })

export function OpeningEditorPage() {
  const { scope } = useVerifiedStaff()
  const parameter = useParams().batchId
  const id = z.uuid().safeParse(parameter).data
  const query = useQuery({ ...batchQuery(scope, id ?? "unselected"), enabled: !!id })
  if (parameter && !query.data) return <>
    <PageHeader title="Edit opening draft" actions={<EditorBack to={openingPath} />} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : <LoadingState label="Loading opening draft…" />}
  </>
  return <OpeningDraftForm key={id ?? "new"} latest={query.data} refresh={() => { if (id) void query.refetch() }} />
}

function OpeningDraftForm({ latest, refresh }: { latest?: OpeningBatchDto; refresh: () => void }) {
  const { account } = useVerifiedStaff()
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const [original] = useState(latest)
  const [revision, setRevision] = useState(original?.version)
  const [problem, setProblem] = useState<string>()
  const feedback = useRef<HTMLDivElement>(null)
  const originalLines = original?.lines ?? []
  const knownMaterials = useOpeningMaterials(originalLines)
  const canSelect = hasStandardMaterialScope(account)
  const locked = isBusinessLocked(operation.state)
  const editing = !!original
  const eligible = !editing || (latest?.status === "draft" && latest.preparedBy === account.userId)
  const stale = !!latest && latest.version !== revision
  const form = useForm<OpeningDraft>({
    defaultValues: {
      baselineDate: original?.baselineDate ?? "", sourceReference: original?.sourceReference ?? "",
      lines: original?.lines.map((line) => ({
        material: { id: line.materialId, baseUnitId: line.baseUnitId, code: line.materialId,
          name: "Saved material", precision: null, unit: null },
        quantity: line.quantity, sourceRowReference: line.sourceRowReference ?? "",
      })) ?? [emptyLine()],
    },
  })
  const { fields, append, remove } = useFieldArray({ control: form.control, name: "lines" })
  const lines = useWatch({ control: form.control, name: "lines" })
  const errors = form.formState.errors
  useEffect(() => { if (problem) feedback.current?.focus() }, [problem])

  function withCurrentLabel(material: MaterialLineInput["material"]) {
    const current = material ? knownMaterials.get(material.id) : undefined
    return material && current?.baseUnitId === material.baseUnitId ? materialSelection(current) : material
  }

  async function save(values: OpeningDraft) {
    if (locked || !eligible || stale) return
    form.clearErrors()
    setProblem(undefined)
    let invalid = false
    function issue(path: Path<OpeningDraft>, message: string) {
      form.setError(path, { type: "validation", message }, { shouldFocus: !invalid })
      invalid = true
    }
    if (!z.iso.date().safeParse(values.baselineDate).success) issue("baselineDate", "Enter the observation date.")
    const sourceReference = values.sourceReference.trim()
    if (!sourceReference || sourceReference.length > 128) issue("sourceReference", "Enter a source reference of up to 128 characters.")
    const seen = new Set<string>()
    const requestLines = values.lines.flatMap((line, index) => {
      const material = withCurrentLabel(line.material)
      if (!material) { issue(`lines.${index}.material`, "Select a material awaiting opening."); return [] }
      const current = knownMaterials.get(material.id)
      if (current && current.baseUnitId !== material.baseUnitId)
        issue(`lines.${index}.material`, "The base unit changed. Review and select the material again.")
      if (seen.has(material.id)) issue(`lines.${index}.material`, "Use each material once per opening batch.")
      seen.add(material.id)
      const quantity = requiredQuantity(line.quantity, material.precision ?? 6, true)
      if (quantity.error) issue(`lines.${index}.quantity`, quantity.error)
      const sourceRowReference = line.sourceRowReference?.trim() || null
      if (sourceRowReference && sourceRowReference.length > 128) issue(`lines.${index}.sourceRowReference`, "Use up to 128 characters.")
      return quantity.value === null ? [] : [{ materialId: material.id, baseUnitId: material.baseUnitId, quantity: quantity.value, sourceRowReference }]
    })
    if (invalid) { setProblem("Review the highlighted fields before saving the draft."); return }
    const payload = zOpeningCreateRequest.safeParse({ baselineDate: values.baselineDate, sourceReference, lines: requestLines })
    if (!payload.success || !supportedPayload(payload.data)) {
      setProblem("Use one to 100 valid lines and keep the request under 128 KiB.")
      return
    }
    const outcome = await operation.submit(original && revision !== undefined
      ? replaceBatchCommand(original.id, { ...payload.data, expectedVersion: revision })
      : createBatchCommand(payload.data))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      void navigate(batchPath(outcome.data.id))
    } else if (outcome.status === "rejected") {
      setProblem(stockWriteError(outcome.error))
      const fields = values.lines.flatMap((_, index): Path<OpeningDraft>[] => [
        `lines.${index}.material`, `lines.${index}.quantity`, `lines.${index}.sourceRowReference`,
      ])
      mapStockFormErrors(form, outcome.error, ["baselineDate", "sourceReference", ...fields])
      refresh()
    }
  }

  const back = original ? batchPath(original.id) : openingPath
  if (original && (original.preparedBy !== account.userId || original.status !== "draft")) {
    return <>
      <PageHeader title="Edit opening draft" actions={<EditorBack to={back} />} />
      <ErrorState title="Editing unavailable" description="Only the recorded preparer can edit a batch while it is a draft." />
    </>
  }
  return <>
    <PageHeader title={editing ? "Edit opening draft" : "New opening batch"}
      description="Capture the observed quantities and source records for independent review."
      actions={<EditorBack to={back} />} />
    {stale && latest && <div className="space-y-3">
      <Alert className="border-warning/40">
        <AlertTitle>Opening draft changed</AlertTitle>
        <AlertDescription>
          Review server revision {latest.version} and compare it with the draft below before applying your edits.
          Current source {latest.sourceReference} · {latest.baselineDate} · {openingStatusLabels[latest.status]}.
        </AlertDescription>
      </Alert>
      <OpeningLines batch={latest} label="Current server lines" />
      {eligible && <Button variant="outline" disabled={locked} onClick={() => { setRevision(latest.version); setProblem(undefined) }}>
        Keep my edits and use current revision
      </Button>}
    </div>}
    {!eligible && <ErrorState title="Batch is no longer editable" description="Your draft is shown below for reference. Open the batch to review its current state." />}
    {problem && <div tabIndex={-1} role="alert" ref={feedback}><ErrorState title="Opening draft needs attention" description={problem} /></div>}
    {!canSelect && <Alert><AlertTitle>Material selection unavailable</AlertTitle>
      <AlertDescription>Your account needs standard material read access to add or replace material selections.</AlertDescription></Alert>}
    <form className="min-w-0 space-y-5" noValidate onSubmit={form.handleSubmit(save)} aria-busy={operation.state.phase === "submitting"}>
      <fieldset className="min-w-0 space-y-5" disabled={locked || !eligible}>
        <Card>
          <CardHeader><h2 className="font-semibold">Observation evidence</h2></CardHeader>
          <CardContent className="grid grid-cols-1 gap-4 sm:grid-cols-[minmax(0,1fr)_minmax(0,2fr)]">
            <TextField type="date" label="Observation date" id="opening-date" required
              error={errors.baselineDate?.message} {...form.register("baselineDate")} />
            <TextField label="Source reference" id="opening-source" required maxLength={128}
              error={errors.sourceReference?.message} {...form.register("sourceReference")} />
          </CardContent>
        </Card>
        <MaterialLines opening canSelect={canSelect} disabled={locked || !eligible}
          rows={fields.map((field, index) => {
            const line = lines[index] ?? field
            return { key: field.id, line: { ...line, material: withCurrentLabel(line.material) },
              materialError: errors.lines?.[index]?.material?.message,
              quantity: { ...form.register(`lines.${index}.quantity`), error: errors.lines?.[index]?.quantity?.message },
              source: { ...form.register(`lines.${index}.sourceRowReference`), error: errors.lines?.[index]?.sourceRowReference?.message },
              onMaterial: (material) => {
                form.setValue(`lines.${index}.material`, material)
                form.clearErrors([`lines.${index}.material`, `lines.${index}.quantity`])
              },
            }
          })} onAdd={() => append(emptyLine())} onRemove={remove} />
        <div className="flex flex-wrap items-center justify-between gap-3 border-t pt-4">
          <p className="text-sm text-muted-foreground">Saving records the draft. Stock is established after independent approval.</p>
          <Button type="submit" disabled={stale || (!canSelect && !editing)}>
            {operation.state.phase === "submitting" ? "Saving draft…" : "Save draft"}
          </Button>
        </div>
      </fieldset>
    </form>
  </>
}

function EditorBack({ to }: { to: string }) {
  return <Button asChild variant="outline"><Link to={to}><ArrowLeft aria-hidden="true" />
    {to === openingPath ? "Opening stock" : "Back to batch"}</Link></Button>
}
