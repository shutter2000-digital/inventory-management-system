import { useRef, useState } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { useForm } from "react-hook-form"
import { NotesField } from "@/components/inventory/field-control"
import { mapStockFormErrors } from "@/components/inventory/stock-form-validation"
import { ErrorState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { isBusinessLocked, type BusinessCommand } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { ReceiptCorrectionDto } from "@/lib/api/generated/types.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canDecidePostIssueWaste, canDecideReceiptCorrection, canDecideWriteOff } from "@/lib/auth/permissions"
import { protectedQueryKey } from "@/lib/auth/session"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { Confirmation, recordedQuantity, validReason } from "./evidence"
import { receiptCorrectionError, receiptCorrectionProblem } from "./receipt-correction-api"
import {
  wasteError, wasteProblem, writeOffError, writeOffProblem, type PostIssueWaste,
  type StockControlChoice, type StockControlFamily, type WriteOff,
} from "./stock-control-api"

export function StockControlDecision<T extends WriteOff | PostIssueWaste | ReceiptCorrectionDto>({
  family, record, refreshing, refresh, command, onCommitted, correctionAmount,
}: {
  family: StockControlFamily | "receiptCorrection"; record: T; refreshing: boolean; refresh: () => Promise<boolean>
  correctionAmount?: string
  command: (id: string, choice: StockControlChoice) => BusinessCommand<T>; onCommitted: (record: T) => void
}) {
  const { scope, account } = useVerifiedStaff()
  const cache = useQueryClient()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const [challenge, setChallenge] = useState<StockControlChoice>()
  const [problem, setProblem] = useState<string>()
  const [requiresRefresh, setRequiresRefresh] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const form = useForm({ defaultValues: { reason: "" } })
  const { summary, approvalBlocker, reviewToken } = record
  const waste = family === "postIssueWaste"
  const correction = family === "receiptCorrection"
  const reviewer = correction ? canDecideReceiptCorrection(account) : waste ? canDecidePostIssueWaste(account) : canDecideWriteOff(account)
  const requestedBy = typeof summary.requestedBy === "string" ? summary.requestedBy : summary.requestedBy.id
  const own = requestedBy === account.userId
  const version = "version" in record ? record.version : record.summary.version
  const hasReviewBasis = "reviewedBasis" in record ? !!record.reviewedBasis : !!record.currentTarget && !!correctionAmount
  const canDecide = reviewer && summary.status === "pending" && !own
  const canApprove = canDecide && !approvalBlocker && !!reviewToken && hasReviewBasis
  const changed = !!challenge && (challenge.body.expectedVersion !== version
    || (challenge.kind === "approve" && challenge.body.reviewToken !== reviewToken))
  const refreshingReview = refreshing || requiresRefresh

  function prepare(kind: StockControlChoice["kind"], button: HTMLButtonElement) {
    if (!canDecide || refreshingReview || locked || (kind === "approve" && (!canApprove || !reviewToken))) return
    trigger.current = button
    void form.handleSubmit(({ reason }) => {
      if (!validReason(reason)) {
        form.setError("reason", { message: "Enter a meaningful decision reason." }, { shouldFocus: true })
        return
      }
      const body = { expectedVersion: version, reason: reason.trim() }
      setChallenge(kind === "approve" && reviewToken
        ? { kind: "approve", body: { ...body, reviewToken } } : { kind: "reject", body })
    })()
  }

  async function confirm() {
    if (!challenge || changed || locked || refreshingReview || !canDecide || (challenge.kind === "approve" && !canApprove)) return
    setChallenge(undefined)
    setProblem(undefined)
    const result = await operation.submit(command(summary.id, challenge))
    if (result.status === "committed" || result.status === "replayed") {
      onCommitted(result.data)
      const posted = "effect" in result.data ? result.data.effect : result.data.decision?.postingId
      if (posted) void cache.invalidateQueries({ queryKey: protectedQueryKey(scope, "reporting") })
    } else if (result.status === "rejected") {
      setProblem(correction ? receiptCorrectionError(result.error) : waste ? wasteError(result.error) : writeOffError(result.error))
      mapStockFormErrors(form, result.error, ["reason"])
      if (result.error instanceof ApiError && result.error.status === 409) setRequiresRefresh(true)
    }
  }

  async function refreshReview() {
    if (await refresh()) {
      setRequiresRefresh(false)
      setProblem(undefined)
    }
  }

  const approveLabel = challenge?.kind === "approve"
  const unit = "material" in summary ? summary.material.unit : undefined
  const amount = unit ? `${recordedQuantity(summary.quantity, unit.precision)} ${unit.symbol}` : correctionAmount
  const label = correction ? "receipt correction" : waste ? "post-issue waste" : "write-off"
  return <>
    {summary.status === "pending" && reviewer && own && <Alert>
      <AlertTitle>Independent reviewer required</AlertTitle>
      <AlertDescription>Another authorized Director must decide your request.</AlertDescription>
    </Alert>}
    {canDecide && approvalBlocker && <Alert variant="destructive">
      <AlertTitle>Approval blocked</AlertTitle>
      <AlertDescription>{correction ? receiptCorrectionProblem(approvalBlocker) : waste ? wasteProblem(approvalBlocker) : writeOffProblem(approvalBlocker)}</AlertDescription>
    </Alert>}
    {problem && <ErrorState title="Decision could not be recorded" description={problem} />}
    {canDecide && <Card className="max-w-2xl">
      <CardHeader><h2 className="font-semibold">Independent decision</h2></CardHeader>
      <CardContent className="space-y-4">
        <NotesField id="stock-control-decision-reason" label="Decision reason" required maxLength={1000} disabled={locked}
          error={form.formState.errors.reason?.message} {...form.register("reason")} />
        <div className="flex flex-wrap gap-2">
          <Button type="button" disabled={!canApprove || locked || refreshingReview}
            onClick={(event) => prepare("approve", event.currentTarget)}>{waste ? "Approve waste" : `Approve ${label}`}</Button>
          <Button type="button" variant="outline" disabled={locked || refreshingReview}
            onClick={(event) => prepare("reject", event.currentTarget)}>Reject request</Button>
          <Button type="button" variant="outline" disabled={locked || refreshing}
            onClick={() => void refreshReview()}>Refresh review</Button>
        </div>
      </CardContent>
    </Card>}
    <Confirmation open={!!challenge} title={approveLabel ? `Approve ${label}?` : `Reject ${waste ? "waste" : label} request?`}
      description={approveLabel ? waste
        ? `Record ${amount} as waste against the original issue and reduce its remaining disposition capacity.`
        : correction ? `Deduct ${amount} from available stock and keep the original receipt in history.`
        : `Deduct ${amount} from the reviewed stock position.`
        : "Record the rejection and leave stock unchanged."}
      action={approveLabel ? "Confirm approval" : "Confirm rejection"} trigger={trigger}
      blocked={changed || locked || refreshingReview || !canDecide || (approveLabel && !canApprove)}
      onClose={() => setChallenge(undefined)} onConfirm={() => void confirm()}>
      {changed ? <p role="alert">The evidence changed. Close this review before making a decision.</p>
        : <p className="whitespace-pre-wrap wrap-break-word">{challenge?.body.reason}</p>}
    </Confirmation>
  </>
}
