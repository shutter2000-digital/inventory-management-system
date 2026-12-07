import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { Link, useNavigate, useParams } from "react-router"
import { z } from "zod"
import { NotesField } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { mapStockFormErrors } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { isZeroQuantity } from "@/features/materials/quantity"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canRecordCount } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { adjustmentPath, countPath, countsPath, materialAdjustmentsPath, recountPath } from "@/lib/navigation/reconciliation-paths"
import { countQuery, requestAdjustment } from "./api"
import { BackLink, Confirmation, CountEvidence, reconciliationProblem, recordedQuantity, validReason } from "./evidence"

export function RequestAdjustmentPage() {
  const id = z.uuid().safeParse(useParams().countId).data
  const { scope, account } = useVerifiedStaff()
  const count = useQuery({ ...countQuery(scope, id ?? "unselected"), enabled: !!id })
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const navigate = useNavigate()
  const form = useForm({ defaultValues: { reason: "" } })
  const trigger = useRef<HTMLButtonElement>(null)
  const [review, setReview] = useState<string>()
  const [problem, setProblem] = useState<{ message: string; code?: string }>()
  const [attempted, setAttempted] = useState(false)
  const evidence = count.isSuccess ? count.data : undefined
  const zero = !!evidence && isZeroQuantity(evidence.difference)
  const blocked = problem?.code === "count.stale" || problem?.code === "adjustment.requestExists"
    || problem?.code === "adjustment.noDiscrepancy"

  function prepare({ reason }: { reason: string }) {
    if (!evidence || zero || locked || attempted || blocked) return
    const text = reason.trim()
    if (!validReason(text)) {
      form.setError("reason", { message: "Enter a meaningful reason of up to 1,000 characters." }, { shouldFocus: true })
      return
    }
    setProblem(undefined)
    setReview(text)
  }

  async function submit() {
    if (!evidence || zero || !review || locked || blocked) return
    setReview(undefined)
    const outcome = await operation.submit(requestAdjustment({ countId: evidence.id, reason: review }))
    if (outcome.status === "committed" || outcome.status === "replayed") {
      navigate(adjustmentPath(outcome.data.id))
    } else if (outcome.status === "unresolved") {
      setAttempted(true)
    } else if (outcome.status === "rejected") {
      setProblem({ message: reconciliationProblem(outcome.error),
        code: outcome.error instanceof ApiError ? outcome.error.code : undefined })
      mapStockFormErrors(form, outcome.error, ["reason"])
    }
  }

  return <>
    <PageHeader title="Request adjustment" actions={<BackLink to={id ? countPath(id) : countsPath}>Count evidence</BackLink>} />
    {!id || count.isError ? <ReadFailure error={count.error} retry={id ? () => void count.refetch() : undefined} />
      : !evidence ? <LoadingState label="Loading count evidence…" /> : <>
        <CountEvidence count={evidence} />
        {problem && <ErrorState title={problem.code === "count.stale" ? "Fresh count required" : "Adjustment request blocked"}
          description={problem.message} />}
        {blocked && <div className="flex flex-wrap gap-2">
          <Button asChild variant="outline"><Link to={materialAdjustmentsPath(evidence.materialId)}>Adjustment history</Link></Button>
          {problem?.code === "count.stale" && canRecordCount(account) && <Button asChild>
            <Link to={recountPath(evidence.materialId)}>Record a fresh count</Link>
          </Button>}
        </div>}
        {zero ? <Alert>
          <AlertTitle>Count matches expected stock</AlertTitle><AlertDescription>There is no discrepancy to request.</AlertDescription>
        </Alert> : attempted ? <Alert>
          <AlertTitle>Review the request outcome</AlertTitle>
          <AlertDescription>Use the operation status above or review adjustment history for this material.</AlertDescription>
          <Button asChild variant="outline" size="sm"><Link to={materialAdjustmentsPath(evidence.materialId)}>Adjustment history</Link></Button>
        </Alert> : <Card className="max-w-2xl">
          <CardHeader><h2 className="font-semibold">Reason for the adjustment</h2>
            <p className="text-sm text-muted-foreground">The recorded difference determines the quantity. Submission sends the request for review and leaves stock unchanged.</p>
          </CardHeader>
          <CardContent>
            <form noValidate className="space-y-4" onSubmit={form.handleSubmit(prepare)}>
              <NotesField id="adjustment-request-reason" label="Request reason" required maxLength={1000}
                error={form.formState.errors.reason?.message} disabled={locked} {...form.register("reason")} />
              <Button ref={trigger} type="submit" disabled={locked || blocked}>Review request</Button>
            </form>
          </CardContent>
        </Card>}
      </>}
    <Confirmation open={!!review} title="Submit adjustment request?" action="Submit request"
      description={evidence
        ? `Request ${recordedQuantity(evidence.difference, evidence.quantityPrecision, true)} against the recorded count. Stock changes only after independent approval.`
        : "Submit the recorded discrepancy for independent approval."}
      trigger={trigger} blocked={locked || blocked || !evidence} onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      <p className="text-sm whitespace-pre-wrap wrap-break-word">{review}</p>
    </Confirmation>
  </>
}
