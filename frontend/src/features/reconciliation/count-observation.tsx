import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { Link, useNavigate, useSearchParams } from "react-router"
import { z } from "zod"
import { FieldControl, NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { mapStockFormErrors } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { requiredQuantity } from "@/features/materials/quantity"
import { balanceQuery } from "@/features/stock/api"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { MaterialDto, RecordStockCountRequest, StockBalanceDto } from "@/lib/api/generated/types.gen"
import { zRecordStockCountBody } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { countPath, countsPath } from "@/lib/navigation/reconciliation-paths"
import { recordCount } from "./api"
import { BackLink, Confirmation, precisionLabel, reconciliationProblem } from "./evidence"

type ObservationFields = { observedQuantity: string; notes: string }

export function CountObservationPage() {
  const [search] = useSearchParams()
  const [materialId, setMaterialId] = useState(() => z.uuid().safeParse(search.get("materialId")).data ?? "")
  const [pickedLabel, setPickedLabel] = useState<string>()
  const [basis, setBasis] = useState<StockBalanceDto>()
  const [preparing, setPreparing] = useState(false)
  const [recount, setRecount] = useState(false)
  const [problem, setProblem] = useState<string>()
  const [review, setReview] = useState<RecordStockCountRequest>()
  const [attempted, setAttempted] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const navigate = useNavigate()
  const { scope } = useVerifiedStaff()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm<ObservationFields>({ defaultValues: { observedQuantity: "", notes: "" } })
  const balance = useQuery({ ...balanceQuery(scope, materialId), enabled: !!materialId })
  const current = balance.data?.materialId === materialId ? balance.data : undefined
  const eligible = current?.active && current.openingEstablished && !balance.isError
  const changed = !!(basis && current && (basis.physicalVersion !== current.physicalVersion || !eligible))
  const freshRequired = recount || changed

  function chooseMaterial(material: MaterialDto | null) {
    if (locked || preparing) return
    setMaterialId(material?.id ?? "")
    setPickedLabel(material ? `${material.code} · ${material.name}` : undefined)
    setBasis(undefined)
    setRecount(false)
    setProblem(undefined)
    form.resetField("observedQuantity", { defaultValue: "" })
  }

  async function begin() {
    if (!eligible || preparing || locked || attempted) return
    setPreparing(true)
    setProblem(undefined)
    try {
      const updated = await balance.refetch()
      if (scope.signal.aborted) return
      if (updated.isError || updated.data?.materialId !== materialId) {
        setProblem("Could not refresh the material. Check the current stock before counting.")
        return
      }
      if (!updated.data.active || !updated.data.openingEstablished) return
      form.resetField("observedQuantity", { defaultValue: "" })
      setBasis(updated.data)
      setRecount(false)
      requestAnimationFrame(() => form.setFocus("observedQuantity"))
    } finally {
      setPreparing(false)
    }
  }

  function prepare(values: ObservationFields) {
    if (!basis || !eligible || freshRequired || locked || attempted) return
    setProblem(undefined)
    const quantity = requiredQuantity(values.observedQuantity, basis.unit.precision, true)
    if (quantity.value === null) {
      form.setError("observedQuantity", { message: quantity.error }, { shouldFocus: true })
      return
    }
    const notes = values.notes.trim()
    const request = zRecordStockCountBody.safeParse({
      materialId: basis.materialId, expectedPhysicalVersion: basis.physicalVersion, observedQuantity: quantity.value,
      ...(notes ? { notes } : {}),
    })
    if (!request.success) {
      form.setError("notes", { message: "Use at most 1,000 characters." }, { shouldFocus: true })
      return
    }
    setReview(request.data)
  }

  async function submit() {
    if (!review || !eligible || freshRequired || locked) return
    setReview(undefined)
    const outcome = await operation.submit(recordCount(review))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      navigate(countPath(outcome.data.id))
    } else if (outcome.status === "unresolved") {
      setAttempted(true)
    } else if (outcome.status === "rejected") {
      setProblem(reconciliationProblem(outcome.error))
      mapStockFormErrors(form, outcome.error, ["observedQuantity", "notes"])
      if (outcome.error instanceof ApiError && outcome.error.status === 409) {
        setRecount(true)
        form.resetField("observedQuantity", { defaultValue: "" })
        void balance.refetch()
      }
    }
  }

  return <>
    <PageHeader title="Record physical count" actions={<BackLink to={countsPath}>Counts</BackLink>} />
    {attempted ? <Alert>
      <AlertTitle>Review the recorded outcome</AlertTitle>
      <AlertDescription>Use the operation status above to resolve the submission. Review the count history before starting another observation.</AlertDescription>
    </Alert> : <>
      <Card className="max-w-2xl">
        <CardHeader><h2 className="font-semibold">Prepare the observation</h2></CardHeader>
        <CardContent className="space-y-4">
          <FieldControl id="count-material" label="Material">
            <OptionPicker id="count-material" kind="materials" label="Material" value={materialId}
              selectedLabel={current ? `${current.code} · ${current.name}` : pickedLabel}
              disabled={locked || preparing} onSelect={chooseMaterial} />
          </FieldControl>
          {materialId && (balance.isPending ? <LoadingState label="Checking stock eligibility…" />
            : balance.isError ? <ReadFailure error={balance.error} retry={() => void balance.refetch()} />
            : current && <>
              {!current.active ? <p role="status" className="text-sm">This material is archived. Choose an active material.</p>
                : !current.openingEstablished ? <p role="status" className="text-sm">Approved opening is required before counting this material.</p>
                : <p className="text-sm text-muted-foreground">
                  Count in {current.unit.symbol}. Coordinate stockroom activity before starting and until you record the observation.
                </p>}
              <div className="flex flex-wrap gap-2">
                {eligible && (!basis || freshRequired) && <Button type="button" disabled={locked || preparing}
                  onClick={() => void begin()}>{preparing ? "Checking current stock…" : freshRequired ? "Begin fresh count" : "Begin physical count"}</Button>}
                <Button type="button" variant="outline" disabled={locked || preparing || balance.isFetching}
                  onClick={() => void balance.refetch()}>Refresh stock context</Button>
              </div>
            </>)}
        </CardContent>
      </Card>
      {freshRequired && !problem && <ErrorState title="Fresh count required"
        description="Stock changed after this observation began. Coordinate the stockroom and record a new physical observation." />}
      {problem && <ErrorState title={freshRequired ? "Fresh count required" : "Count could not be recorded"} description={problem} />}
      {basis && !freshRequired && eligible && <Card className="max-w-2xl">
        <CardHeader><h2 className="font-semibold">Enter the physical observation</h2></CardHeader>
        <CardContent>
          <form className="space-y-4" noValidate onSubmit={form.handleSubmit(prepare)}>
            <TextField id="observed-quantity" label="Counted stock" required inputMode="decimal" autoComplete="off"
              description={`${basis.unit.symbol} · ${precisionLabel(basis.unit.precision)}. Enter zero if the physical count is zero.`}
              error={form.formState.errors.observedQuantity?.message} disabled={locked} {...form.register("observedQuantity")} />
            <NotesField id="count-notes" label="Observation notes" maxLength={1000} disabled={locked}
              error={form.formState.errors.notes?.message} {...form.register("notes")} />
            <Button ref={trigger} type="submit" disabled={locked}>Review count</Button>
          </form>
        </CardContent>
      </Card>}
    </>}
    <Confirmation open={!!review} title="Record this count?" action="Record count"
      description={`Record ${review?.observedQuantity ?? ""} ${basis?.unit.symbol ?? ""} as observed. Recording the count leaves stock unchanged.`}
      trigger={trigger} blocked={locked || freshRequired || !eligible} onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {freshRequired && <p role="alert" className="text-sm">Physical evidence changed. Close this review and begin a fresh count.</p>}
    </Confirmation>
    {attempted && !locked && <Button variant="outline" asChild><Link to={countsPath}>View count history</Link></Button>}
  </>
}
