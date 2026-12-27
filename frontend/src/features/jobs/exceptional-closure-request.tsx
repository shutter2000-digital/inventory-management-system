import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Controller, useForm, useWatch } from "react-hook-form"
import { useNavigate, useParams } from "react-router"
import { AttestationField, NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Confirmation, validReason } from "@/features/reconciliation/evidence"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { CreateExceptionalClosureRequest, ExceptionalClosureBasisDto, ExceptionalClosureLineDto } from "@/lib/api/generated/types.gen"
import { zCreateExceptionalJobClosureBody } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { exceptionalClosurePath } from "@/lib/navigation/job-paths"
import { closureVariantLabel, closureVariants, exceptionalClosureBasis, exceptionalClosureError, requestExceptionalClosure,
  type ClosureVariant,
} from "./exceptional-closure-api"
import { ClosureBasisEvidence, SettlementEvidence } from "./exceptional-closure-evidence"
import { BackToJobs, JobCard } from "./job-values"
import { validateSettlement } from "./exceptional-settlement"

const attestations = [
  ["installationConfirmed", "Installation is complete"],
  ["customerHandoverConfirmed", "Customer handover took place"],
  ["materialReconciliationConfirmed", "Issued material, reusable returns and waste are reconciled"],
] as const

type Form = {
  variant: ClosureVariant
  reason: string
  lines: { amount: string; reference: string; shortfall: string; retention: string }[]
  confirmation: Record<typeof attestations[number][0], boolean> & { supervisorConfirmation: string; externalHandoverReference: string }
}

export function ExceptionalClosureRequestPage() {
  const { scope } = useVerifiedStaff()
  const { jobId } = useParams()
  const query = useQuery(exceptionalClosureBasis(scope, jobId!))
  return <>
    <PageHeader title="Request exceptional closure" actions={<BackToJobs jobId={jobId} />} />
    {query.isPending ? <LoadingState label="Loading current material commitments..." />
      : query.isError ? <ReadFailure error={query.error} retry={() => void query.refetch()} />
      : <ClosureRequestForm key={query.data.reviewToken} basis={query.data} refreshing={query.isFetching}
          refresh={async () => (await query.refetch()).isSuccess} />}
  </>
}

function ClosureRequestForm({ basis, refreshing, refresh }: { basis: ExceptionalClosureBasisDto; refreshing: boolean; refresh: () => Promise<boolean> }) {
  const navigate = useNavigate()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm<Form>({ defaultValues: {
    variant: "completeUnderConsumption", reason: "",
    lines: basis.materials.map(() => ({ amount: "", reference: "", shortfall: "", retention: "" })),
    confirmation: { installationConfirmed: false, customerHandoverConfirmed: false, materialReconciliationConfirmed: false,
      supervisorConfirmation: "", externalHandoverReference: "" },
  } })
  const errors = form.formState.errors
  const variant = useWatch({ control: form.control, name: "variant" })
  const cancelling = variant === "cancelWithIssuedMaterial"
  const trigger = useRef<HTMLButtonElement>(null)
  const [review, setReview] = useState<CreateExceptionalClosureRequest>()
  const [problem, setProblem] = useState<string>()
  const [stale, setStale] = useState(false)
  const disabled = locked || refreshing || stale

  function prepare(values: Form) {
    if (disabled) return
    setProblem(undefined)
    const lines: ExceptionalClosureLineDto[] = []
    for (const [index, material] of basis.materials.entries()) {
      const result = validateSettlement(values.variant, material, values.lines[index])
      if ("field" in result) {
        form.setError(`lines.${index}.${result.field}`, { message: result.message }, { shouldFocus: true })
        return
      }
      lines.push(result.line)
    }
    if (!validReason(values.reason)) {
      form.setError("reason", { message: "Enter a meaningful closure reason." }, { shouldFocus: true })
      return
    }
    const confirmation = values.confirmation
    if (!cancelling) {
      if (attestations.some(([key]) => !confirmation[key])) {
        setProblem("Confirm installation, handover and material reconciliation.")
        return
      }
      if (!validReason(confirmation.supervisorConfirmation)) {
        form.setError("confirmation.supervisorConfirmation", { message: "Record the supervisor's confirmation." }, { shouldFocus: true })
        return
      }
    }
    const request = zCreateExceptionalJobClosureBody.safeParse({
      variant: values.variant, reviewToken: basis.reviewToken, lines, reason: values.reason.trim(),
      confirmation: cancelling ? null : { ...confirmation,
        supervisorConfirmation: confirmation.supervisorConfirmation.trim(),
        externalHandoverReference: confirmation.externalHandoverReference.trim() || undefined },
    })
    if (request.success) setReview(request.data)
    else setProblem("Check the reviewed quantities and closure evidence.")
  }

  async function submit() {
    if (!review || disabled) return
    setReview(undefined)
    const result = await operation.submit(requestExceptionalClosure(basis.jobId, review))
    if (result.status === "committed" || result.status === "replayed")
      void navigate(exceptionalClosurePath(basis.jobId, result.data.id))
    else if (result.status === "rejected") {
      setProblem(exceptionalClosureError(result.error))
      if (result.error instanceof ApiError && result.error.status === 409) setStale(true)
    }
  }

  return <>
    <ClosureBasisEvidence basis={basis} />
    {problem && <ErrorState title="Closure request could not be submitted" description={problem} />}
    <JobCard title="Closure and site evidence" actions={<Button type="button" variant="outline" disabled={locked || refreshing}
      onClick={() => void refresh().then((ok) => { if (ok) { setStale(false); setProblem(undefined) } })}>Refresh evidence</Button>}>
      <form className="space-y-5" noValidate onSubmit={(event) => void form.handleSubmit(prepare)(event)}>
        <fieldset disabled={locked} className="space-y-4">
          <label htmlFor="closure-variant" className="block text-sm font-medium">Closure type</label>
          <select id="closure-variant" className="w-full max-w-md rounded-md border bg-background px-3 py-2 text-sm" {...form.register("variant")}>
            {Object.entries(closureVariants).map(([value, label]) => <option value={value} key={value}>{label}</option>)}
          </select>
          {basis.materials.map((row, i) => <fieldset className="space-y-3 rounded-md border p-4" key={row.requirementId}>
            <legend className="px-1 text-sm font-medium">{row.materialName} ({row.materialCode})</legend>
            <TextField id={`closure-amount-${i}`} label={`Verified ${cancelling ? "retained" : "installed"} quantity (${row.unit})`}
              inputMode="decimal" required error={errors.lines?.[i]?.amount?.message} {...form.register(`lines.${i}.amount`)} />
            <TextField id={`closure-evidence-${i}`} label={cancelling ? "Custodian or site record reference" : "Installation evidence reference"}
              required maxLength={128} error={errors.lines?.[i]?.reference?.message} {...form.register(`lines.${i}.reference`)} />
            {variant === "completeUnderConsumption" && <NotesField id={`closure-shortfall-${i}`} label="Reason for any shortfall"
              maxLength={1000} error={errors.lines?.[i]?.shortfall?.message} {...form.register(`lines.${i}.shortfall`)} />}
            {cancelling && <NotesField id={`closure-retention-${i}`} label="Why the issued material cannot be reclaimed"
              maxLength={1000} error={errors.lines?.[i]?.retention?.message} {...form.register(`lines.${i}.retention`)} />}
          </fieldset>)}
          {!cancelling && <>
            {attestations.map(([key, label]) => <Controller key={key} control={form.control} name={`confirmation.${key}`}
              render={({ field }) => <AttestationField id={key} label={label} checked={field.value}
                onCheckedChange={(checked) => field.onChange(checked === true)} />} />)}
            <NotesField id="closure-supervisor" label="Supervisor confirmation" required maxLength={1000}
              error={errors.confirmation?.supervisorConfirmation?.message} {...form.register("confirmation.supervisorConfirmation")} />
            <TextField id="closure-handover" label="External handover reference" maxLength={128}
              {...form.register("confirmation.externalHandoverReference")} />
          </>}
          <NotesField id="closure-reason" label="Closure reason" required maxLength={1000}
            error={errors.reason?.message} {...form.register("reason")} />
        </fieldset>
        <Button type="submit" ref={trigger} disabled={disabled || basis.materials.length === 0}>Review closure request</Button>
      </form>
    </JobCard>
    <Confirmation open={!!review} title="Submit exceptional closure?" description="An independent Director reviews the evidence and any unused reservation releases."
      action="Submit request" trigger={trigger} blocked={disabled} onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {review && <>
        <p className="text-sm font-medium">{closureVariantLabel(review.variant)}</p>
        <SettlementEvidence lines={review.lines} basis={basis} cancelled={review.variant === "cancelWithIssuedMaterial"} />
        <p className="whitespace-pre-wrap text-sm">{review.reason}</p>
      </>}
    </Confirmation>
  </>
}
