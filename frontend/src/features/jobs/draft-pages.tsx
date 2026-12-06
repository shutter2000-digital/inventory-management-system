import { useId, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Plus, X } from "lucide-react"
import { Controller, useFieldArray, useForm, type Path } from "react-hook-form"
import { Link, useNavigate, useParams } from "react-router"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { OpeningBadge } from "@/components/inventory/status-badge"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { requiredQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import type { JobDetailDto, JobLineRequest } from "@/lib/api/generated/types.gen"
import { zCreateJobDraftBody, zSetDraftJobRequirementBody, zSetDraftJobRequirementPath } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { hasStandardMaterialScope } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobPath, jobRequirementPath } from "@/lib/navigation/job-paths"
import { createJob, jobDetail, updateRequirement } from "./api"
import { JobFormProblem, JobMaterialPicker, jobWriteError, mapJobErrors, needsJobRefresh,
  reasonableEvidence, singleLine, validJobPayload, type MaterialChoice } from "./job-forms"
import { BackToJobs, JobCard, MaterialName, Quantity } from "./job-values"

const maximumRequirements = 100
type DraftLine = { material: MaterialChoice | null; quantity: string }
type Draft = { jobCardReference: string; title: string; lines: DraftLine[] }
const blankLine = (): DraftLine => ({ material: null, quantity: "" })

function draftField(path: string) {
  const line = /^requirements\[(\d{1,2})\]\.(materialId|requiredQuantity)$/.exec(path)
  return line ? `lines.${line[1]}.${line[2] === "materialId" ? "material" : "quantity"}` : path
}

export function NewJobPage() {
  const { account } = useVerifiedStaff()
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const canPick = hasStandardMaterialScope(account)
  const form = useForm<Draft>({ defaultValues: { jobCardReference: "", title: "", lines: [] } })
  const { fields, append, remove } = useFieldArray({ control: form.control, name: "lines" })
  const { errors } = form.formState
  const [problem, setProblem] = useState<string>()
  const [attempted, setAttempted] = useState(false)

  async function save(values: Draft) {
    if (locked || attempted) return
    setProblem(undefined)
    form.clearErrors()
    let invalid = false
    const issue = (path: Path<Draft>, message: string) => {
      form.setError(path, { type: "validate", message }, { shouldFocus: !invalid })
      invalid = true
    }
    const jobCardReference = values.jobCardReference.trim().normalize("NFC")
    const title = values.title.trim().normalize("NFC")
    if (!singleLine(jobCardReference, 128)) issue("jobCardReference", "Enter a single-line job reference of up to 128 characters.")
    if (!singleLine(title, 200)) issue("title", "Enter a single-line title of up to 200 characters.")

    const seen = new Set<string>()
    const requirements: JobLineRequest[] = []
    values.lines.forEach(({ material, quantity }, index) => {
      if (!canPick || !material?.active) {
        issue(`lines.${index}.material`, "Choose an active material.")
        return
      }
      if (seen.has(material.id)) issue(`lines.${index}.material`, "This material already has a requirement.")
      seen.add(material.id)
      const parsed = requiredQuantity(quantity, material.quantityPrecision, false)
      if (parsed.error) issue(`lines.${index}.quantity`, parsed.error)
      if (parsed.value) requirements.push({ materialId: material.id, requiredQuantity: parsed.value })
    })
    if (invalid) return
    const body = zCreateJobDraftBody.safeParse({ jobCardReference, title, requirements })
    if (!body.success) { setProblem("Review the job details and use up to 100 material requirements."); return }
    const size = validJobPayload(body.data)
    if (size) { setProblem(size); return }
    const outcome = await operation.submit(createJob(body.data))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      void navigate(jobPath(outcome.data.job.id), { replace: true })
    } else if (outcome.status === "unresolved") {
      setAttempted(true)
    } else if (outcome.status === "rejected") {
      setProblem(jobWriteError(outcome.error))
      const fields = values.lines.flatMap((_, index): Path<Draft>[] => [`lines.${index}.material`, `lines.${index}.quantity`])
      mapJobErrors(form, ["jobCardReference", "title", ...fields], outcome.error, draftField)
    }
  }

  return <>
    <PageHeader title="New job draft" description="Record the external job card and any known material requirements." actions={<BackToJobs />} />
    {attempted && !locked ? <JobCard title="Draft change confirmed">
      <p className="text-sm">Open the current job from the operation result or return to Jobs.</p>
      <Button variant="outline" type="button" onClick={() => {
        form.reset()
        setAttempted(false)
        operation.dismiss()
      }}>Start a new draft</Button>
    </JobCard> : <form noValidate onSubmit={form.handleSubmit(save)} className="min-w-0 space-y-5">
      <fieldset disabled={locked} className="min-w-0 space-y-5">
        {problem && <JobFormProblem message={problem} />}
        <JobCard title="Job card">
          <div className="grid gap-4 sm:grid-cols-2">
            <TextField id="draft-reference" label="Job reference" required maxLength={128}
              error={errors.jobCardReference?.message} {...form.register("jobCardReference")} />
            <TextField id="draft-title" label="Job title" required maxLength={200}
              error={errors.title?.message} {...form.register("title")} />
          </div>
        </JobCard>
        <JobCard title="Material requirements"
          detail={canPick ? "Quantities use each material’s base unit. Pending opening can be recorded in a draft."
            : "You can save a draft without material lines. Adding a new material requires catalogue access."}
          actions={canPick && <Button type="button" variant="outline" disabled={fields.length >= maximumRequirements || locked}
            onClick={() => append(blankLine(), { focusName: `lines.${fields.length}.material` })}>
            <Plus aria-hidden="true" />Add material
          </Button>}>
          {fields.length === 0 && <p className="text-sm text-muted-foreground">No materials added.</p>}
          {canPick && fields.map((field, index) => <DraftMaterialLine key={field.id} index={index} form={form} locked={locked}
            remove={() => { remove(index); form.clearErrors("lines") }} />)}
          {fields.length === maximumRequirements && <p className="text-sm text-muted-foreground">100 material limit reached.</p>}
        </JobCard>
        <Button type="submit" disabled={locked}>{operation.state.phase === "submitting" ? "Saving draft…" : "Save draft"}</Button>
      </fieldset>
    </form>}
  </>
}

function DraftMaterialLine({ index, form, locked, remove }: {
  index: number; form: ReturnType<typeof useForm<Draft>>; locked: boolean; remove: () => void
}) {
  const id = useId()
  const { errors } = form.formState
  return <div className="grid grid-cols-[minmax(0,1fr)_auto] items-end gap-3 border-t pt-3 md:grid-cols-[minmax(0,1.5fr)_minmax(0,1fr)_auto]">
    <Controller control={form.control} name={`lines.${index}.material`} render={({ field }) =>
      <>
        <div className="col-span-2 md:col-span-1">
          <JobMaterialPicker id={`${id}-material`} label={`Material ${index + 1}`} material={field.value} disabled={locked}
            inputRef={field.ref} error={errors.lines?.[index]?.material?.message}
            onSelect={(material) => { field.onChange(material); form.clearErrors(`lines.${index}`) }} />
        </div>
        <TextField id={`${id}-quantity`} label={field.value ? `Required quantity (${field.value.unitSymbol})` : "Required quantity"}
          inputMode="decimal" required maxLength={20} error={errors.lines?.[index]?.quantity?.message}
          {...form.register(`lines.${index}.quantity`)} />
      </>} />
    <Button type="button" variant="ghost" size="icon" aria-label={`Remove unsaved line ${index + 1}`} disabled={locked} onClick={remove}>
      <X aria-hidden="true" />
    </Button>
  </div>
}

export function JobRequirementPage() {
  const { jobId, materialId } = useParams()
  if (materialId && !zSetDraftJobRequirementPath.shape.materialId.safeParse(materialId).success) {
    return <><BackToJobs jobId={jobId} /><ReadFailure error={null} /></>
  }
  return <RequirementRead key={materialId ?? "new"} id={jobId!} materialId={materialId} />
}

function RequirementRead({ id, materialId }: { id: string; materialId?: string }) {
  const { scope } = useVerifiedStaff()
  const query = useQuery(jobDetail(scope, id))
  if (!query.data) {
    return query.isPending ? <LoadingState label="Loading draft requirements…" />
      : <><BackToJobs jobId={id} /><ReadFailure error={query.error} retry={() => void query.refetch()} /></>
  }
  return <RequirementEditor initial={query.data} materialId={materialId}
    reload={async () => (await query.refetch({ throwOnError: true })).data!} />
}

type RequirementDraft = DraftLine & { reason: string }

function RequirementEditor({ initial, materialId, reload }: {
  initial: JobDetailDto; materialId?: string; reload: () => Promise<JobDetailDto>
}) {
  const { account } = useVerifiedStaff()
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const [snapshot, setSnapshot] = useState(initial)
  const [problem, setProblem] = useState<string>()
  const [stale, setStale] = useState(false)
  const [refreshing, setRefreshing] = useState(false)
  const [updated, setUpdated] = useState(false)
  const [attempted, setAttempted] = useState(false)
  const { job } = snapshot
  const adding = !materialId
  const canPick = hasStandardMaterialScope(account)
  const existing = snapshot.requirementRevision.lines.find((line) => line.material.materialId === materialId)
  const form = useForm<RequirementDraft>({ defaultValues: { material: null, quantity: existing?.requiredQuantity ?? "", reason: "" } })
  const { errors } = form.formState
  const active = job.status === "draft" && (adding ? canPick && job.requirementCount < maximumRequirements : !!existing?.material.active)
  const title = adding ? "Add draft requirement" : "Update draft requirement"

  async function save(values: RequirementDraft) {
    if (locked || stale || refreshing || !active || attempted) return
    setProblem(undefined)
    setUpdated(false)
    form.clearErrors()
    const material = existing?.material ?? (values.material && { ...values.material, materialId: values.material.id })
    if (!material?.active) { form.setError("material", { message: "Choose an active material." }, { shouldFocus: true }); return }
    if (adding && snapshot.requirementRevision.lines.some((line) => line.material.materialId === material.materialId)) {
      form.setError("material", { message: "A requirement already exists for this material. Choose another material or open the existing requirement." },
        { shouldFocus: true })
      return
    }
    const quantity = requiredQuantity(values.quantity, material.quantityPrecision, false)
    const reason = reasonableEvidence(values.reason, true)
    if (!quantity.value || reason) {
      if (quantity.error) form.setError("quantity", { message: quantity.error }, { shouldFocus: true })
      if (reason) form.setError("reason", { message: reason }, { shouldFocus: !quantity.error })
      return
    }
    const body = zSetDraftJobRequirementBody.parse({
      expectedJobVersion: job.version, expectedRequirementVersion: existing?.version ?? null,
      requiredQuantity: quantity.value, reason: values.reason.trim(),
    })
    const outcome = await operation.submit(updateRequirement(job.id, material.materialId, body))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      void navigate(jobPath(outcome.data.job.id), { replace: true })
    } else if (outcome.status === "unresolved") {
      setAttempted(true)
    } else if (outcome.status === "rejected") {
      setProblem(jobWriteError(outcome.error))
      setStale(needsJobRefresh(outcome.error))
      mapJobErrors(form, ["material", "quantity", "reason"], outcome.error, (path) =>
        path === "requiredQuantity" ? "quantity" : path === "materialId" ? "material" : path)
    }
  }

  async function refresh() {
    setRefreshing(true)
    try {
      setSnapshot(await reload())
      setStale(false)
      setProblem(undefined)
      setUpdated(true)
      form.clearErrors()
    } catch {
      setProblem("Could not refresh the draft. Try again before saving.")
    } finally {
      setRefreshing(false)
    }
  }

  return <>
    <PageHeader title={title} description={`Job card ${job.jobCardReference} · ${job.title}`} actions={<BackToJobs jobId={job.id} />} />
    {!active && <p role="status" className="text-sm text-muted-foreground">{job.status !== "draft" ? "Only drafts accept requirement changes."
      : adding ? (canPick ? "This draft has reached the 100-material limit." : "Adding a new material requires catalogue access.")
        : "This requirement is unavailable or its material is inactive."}</p>}
    {problem && <JobFormProblem message={problem}>
      {stale && <Button type="button" variant="outline" disabled={refreshing || locked} onClick={() => void refresh()}>Refresh draft</Button>}
    </JobFormProblem>}
    {updated && <p role="status" className="text-sm">Draft refreshed. Check the recorded requirement against your proposed change before saving.</p>}
    {attempted && !locked ? <JobCard title="Requirement change confirmed">
      <Button asChild><Link to={jobPath(job.id)}>View current job</Link></Button>
    </JobCard> : <form noValidate onSubmit={form.handleSubmit(save)} className="max-w-3xl">
      <fieldset disabled={locked || refreshing || !active} className="min-w-0 space-y-4">
        <JobCard title={adding ? "New material requirement" : "Material requirement"}>
          <Controller name="material" control={form.control} render={({ field }) => {
            const material = existing?.material ?? field.value
            const previouslyAdded = adding && snapshot.requirementRevision.lines.find((line) => line.material.materialId === field.value?.id)
            return <>
              {adding && canPick && <JobMaterialPicker id="draft-material" label="Material" inputRef={field.ref} material={field.value}
                disabled={locked || refreshing || !active} error={errors.material?.message}
                onSelect={(choice) => { field.onChange(choice); form.clearErrors("material") }} />}
              {existing && <div className="flex flex-wrap items-start gap-4"><MaterialName material={existing.material} />
                <div className="text-sm">Recorded quantity <Quantity value={existing.requiredQuantity} unit={existing.material.unitSymbol} /></div>
              </div>}
              {material && <OpeningBadge established={material.openingEstablished} />}
              {previouslyAdded && <p className="text-sm">A requirement now exists.{" "}
                <Link className="underline" to={jobRequirementPath(job.id, previouslyAdded.material.materialId)}>Open recorded requirement</Link></p>}
              <TextField id="draft-quantity" label={material ? `Required quantity (${material.unitSymbol})` : "Required quantity"}
                inputMode="decimal" maxLength={20} required error={errors.quantity?.message} {...form.register("quantity")} />
            </>
          }} />
          <NotesField id="draft-reason" label="Reason for change" required maxLength={1000}
            error={errors.reason?.message} {...form.register("reason")} />
        </JobCard>
        <Button type="submit" disabled={stale || locked || !active || refreshing}>Save requirement</Button>
      </fieldset>
    </form>}
  </>
}
