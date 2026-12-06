import { useEffect, useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { ArrowLeft, CheckCircle2 } from "lucide-react"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { NotesField, TextField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { CopyOperationReference } from "@/components/inventory/copy-operation-reference"
import { stockWriteError } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { BalanceSnapshot } from "@/features/stock/balance-values"
import { isBusinessLocked } from "@/lib/api/business-operations"
import type { OpeningBatchDto } from "@/lib/api/generated/types.gen"
import { zOpeningApproveRequest, zOpeningRejectRequest } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canReadStockDetail, canReadStockHistory, hasPermission, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancesPath, batchPath, openingPath, postingPath } from "@/lib/navigation/inventory-paths"
import { batchQuery, batchSchema, decideBatchCommand, openingActions, openingDecisionSchema, submitBatchCommand } from "./api"
import { BatchEvidence, BatchStatus, OpeningLines } from "./batch-evidence"

type ReviewAction = "submit" | "approve" | "reject"
const reviewLabels: Record<ReviewAction, string> = {
  submit: "Submit for approval", approve: "Approve opening", reject: "Reject batch",
}
const reviewDescriptions: Record<ReviewAction, string> = {
  submit: "Submission sends the batch for independent review. Quantities remain pending until approval.",
  approve: "Approval establishes opening for every line together. The signed-off baseline becomes part of the permanent stock record.",
  reject: "Rejection records your decision and leaves stock unchanged.",
}

export function OpeningBatchPage() {
  const id = z.uuid().safeParse(useParams().batchId).data
  const { scope, account } = useVerifiedStaff()
  const operation = useBusinessOperation()
  const query = useQuery({ ...batchQuery(scope, id ?? "unselected"), enabled: !!id })
  const state = operation.state
  const committed = state.phase === "committed" || state.phase === "replayed" ? state : undefined
  const storedDecision = committed && (committed.action === openingActions.approve || committed.action === openingActions.reject)
    ? openingDecisionSchema.safeParse(committed.result).data : undefined
  const decision = storedDecision?.batch.id === id ? storedDecision : undefined
  const submitted = committed?.action === openingActions.submit ? batchSchema.safeParse(committed.result).data : undefined
  const batch = query.isSuccess ? decision?.batch ?? (submitted?.id === id ? submitted : query.data) : undefined
  const ownDraft = batch?.status === "draft" && batch.preparedBy === account.userId && hasPermission(account, p.openingPrepare)
  const locked = isBusinessLocked(state)

  return <>
    <PageHeader title="Opening batch" description={batch?.sourceReference}
      actions={<>
        <Button asChild variant="outline"><Link to={openingPath}><ArrowLeft aria-hidden="true" />Opening stock</Link></Button>
        {ownDraft && batch && !locked && <Button asChild variant="outline"><Link to={`${batchPath(batch.id)}/edit`}>Edit draft</Link></Button>}
      </>} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending && <LoadingState label="Loading opening batch…" />}
    {batch && <>
      <div className="flex flex-wrap items-center gap-2"><BatchStatus status={batch.status} />
        <span className="text-sm text-muted-foreground">{batch.lines.length} material {batch.lines.length === 1 ? "line" : "lines"}</span></div>
      {decision && <OpeningDecisionResult decision={decision} />}
      {batch.status === "posted" && !decision && <Alert>
        <CheckCircle2 className="text-success" aria-hidden="true" />
        <AlertTitle>Opening established</AlertTitle>
        <AlertDescription>{batch.lines.every((line) => line.openingMovementId === null)
          ? "The approved lines established verified zero stock. The batch holds the establishment evidence."
          : "The approved lines established opening. Positive quantities have linked movements."}</AlertDescription>
      </Alert>}
      {batch.status === "rejected" && !decision && <Alert>
        <AlertTitle>Batch rejected</AlertTitle><AlertDescription>The decision is recorded with the batch evidence. Stock is unchanged.</AlertDescription>
      </Alert>}
      <BatchEvidence batch={batch} />
      <OpeningLines batch={batch} />
      <BatchActions batch={batch} refresh={() => void query.refetch()} />
    </>}
  </>
}

function BatchActions({ batch, refresh }: { batch: OpeningBatchDto; refresh: () => void }) {
  const { account } = useVerifiedStaff()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const preparer = batch.preparedBy === account.userId
  const canSubmit = batch.status === "draft" && preparer && hasPermission(account, p.openingPrepare)
  const approver = batch.status === "pending" && hasPermission(account, p.openingApprove)
  const canDecide = approver && !preparer
  const [reason, setReason] = useState("")
  const [signOffReference, setSignOffReference] = useState("")
  const [challenge, setChallenge] = useState<{ action: ReviewAction; version: string; reason: string; signOff: string }>()
  const [problem, setProblem] = useState<string>()
  const [reasonError, setReasonError] = useState<string>()
  const [signOffError, setSignOffError] = useState<string>()
  const trigger = useRef<HTMLButtonElement>(null)

  function review(action: ReviewAction, button: HTMLButtonElement) {
    if (locked || (action === "submit" ? !canSubmit : !canDecide)) return
    const reasonText = reason.trim()
    const signOff = signOffReference.trim()
    const missingReason = action !== "submit" && !reasonText ? "Enter a decision reason." : undefined
    const missingSignOff = action === "approve" && !signOff ? "Enter the sign-off reference." : undefined
    setProblem(undefined)
    setReasonError(missingReason)
    setSignOffError(missingSignOff)
    if (missingReason || missingSignOff) {
      document.getElementById(missingReason ? "opening-decision-reason" : "opening-signoff")?.focus()
      return
    }
    trigger.current = button
    setChallenge({ action, version: batch.version, reason: reasonText, signOff })
  }

  async function confirm() {
    if (!challenge || locked) return
    const { action, version } = challenge
    setChallenge(undefined)
    if (batch.version !== version || (action === "submit" ? !canSubmit : !canDecide)) {
      setProblem("The batch changed. Review its current evidence before confirming again.")
      refresh()
      return
    }
    const decisionBody = action === "approve"
      ? zOpeningApproveRequest.safeParse({ expectedVersion: version, reason: challenge.reason, signOffReference: challenge.signOff })
      : zOpeningRejectRequest.safeParse({ expectedVersion: version, reason: challenge.reason })
    if (action !== "submit" && !decisionBody.success) {
      setProblem("Review the decision evidence and the current batch revision.")
      return
    }
    const outcome = action === "submit" ? await operation.submit(submitBatchCommand(batch.id, { expectedVersion: version }))
      : decisionBody.data && await operation.submit(decideBatchCommand(batch.id, action, decisionBody.data))
    if (outcome && outcome.status === "rejected") {
      setProblem(stockWriteError(outcome.error))
      refresh()
    }
  }

  return <>
    {problem && <div role="alert"><ErrorState title="Batch action needs attention" description={problem} /></div>}
    {canSubmit && <Card>
      <CardContent className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-sm text-muted-foreground">Send the observed quantities and source evidence to an independent approver.</p>
        <Button disabled={locked} onClick={(event) => review("submit", event.currentTarget)}>Submit for approval</Button>
      </CardContent>
    </Card>}
    {batch.status === "draft" && !preparer && hasPermission(account, p.openingPrepare) &&
      <p className="text-sm text-muted-foreground">Only the recorded preparer can edit or submit this draft.</p>}
    {approver && preparer && <Alert>
      <AlertTitle>Independent approval required</AlertTitle>
      <AlertDescription>Another authorized staff member must decide this batch because you prepared it.</AlertDescription>
    </Alert>}
    {canDecide && <Card>
      <CardHeader>
        <h2 className="font-semibold">Independent decision</h2>
        <p className="text-sm text-muted-foreground">Review every material line, the observation date and the source records before deciding.</p>
      </CardHeader>
      <CardContent className="grid grid-cols-1 gap-4 md:grid-cols-2">
        <NotesField id="opening-decision-reason" label="Decision reason" required maxLength={1000} value={reason} disabled={locked}
          error={reasonError} onChange={(event) => { setReason(event.target.value); setReasonError(undefined) }} />
        <TextField id="opening-signoff" label="Sign-off reference" value={signOffReference} disabled={locked} maxLength={128}
          description="Required for approval. Enter the reference to the reviewed sign-off record."
          error={signOffError} onChange={(event) => { setSignOffReference(event.target.value); setSignOffError(undefined) }} />
        <div className="flex flex-wrap justify-end gap-2 md:col-span-2">
          <Button variant="outline" disabled={locked} onClick={(event) => review("reject", event.currentTarget)}>Reject batch</Button>
          <Button disabled={locked} onClick={(event) => review("approve", event.currentTarget)}>Approve opening</Button>
        </div>
      </CardContent>
    </Card>}
    <AlertDialog open={!!challenge} onOpenChange={(open) => { if (!open) setChallenge(undefined) }}>
      {challenge && <AlertDialogContent className="w-[calc(100%-2rem)] sm:max-w-md" onCloseAutoFocus={(event) => {
        if (trigger.current?.isConnected && !trigger.current.disabled) {
          event.preventDefault()
          trigger.current.focus()
        }
      }}>
        <AlertDialogHeader>
          <AlertDialogTitle>{reviewLabels[challenge.action]}?</AlertDialogTitle>
          <AlertDialogDescription>{reviewDescriptions[challenge.action]}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Cancel</AlertDialogCancel>
          <AlertDialogAction disabled={locked} onClick={() => void confirm()}>{reviewLabels[challenge.action]}</AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>}
    </AlertDialog>
  </>
}

function OpeningDecisionResult({ decision }: { decision: z.infer<typeof openingDecisionSchema> }) {
  const { account } = useVerifiedStaff()
  const announcement = useRef<HTMLDivElement>(null)
  useEffect(() => {
    announcement.current?.focus({ preventScroll: true })
    announcement.current?.scrollIntoView?.({ block: "start" })
  }, [])
  const result = decision.result
  if (!result) return <Alert role="status" tabIndex={-1} ref={announcement} className="scroll-mt-20">
    <CheckCircle2 aria-hidden="true" /><AlertTitle>Rejection recorded</AlertTitle>
    <AlertDescription>The batch is rejected. Stock is unchanged.</AlertDescription>
  </Alert>
  return <>
    <Alert role="status" tabIndex={-1} ref={announcement} className="scroll-mt-20">
      <CheckCircle2 className="text-success" aria-hidden="true" />
      <AlertTitle>{result.postingId ? "Opening established" : "Verified zero established"}</AlertTitle>
      <AlertDescription className="space-y-2">
        <p>{result.postingId ? "The approved baseline committed with its recorded positive movements."
          : "All approved quantities were zero. This batch is the establishment evidence."}</p>
        <p>Effective date {result.effectiveDate} · Committed <Timestamp value={result.committedAt} /></p>
        <div className="flex flex-wrap gap-2">
          {result.postingId && canReadStockHistory(account) && <Button asChild variant="outline" size="sm">
            <Link to={postingPath(result.postingId)}>View opening posting</Link></Button>}
          {canReadStockDetail(account) && <Button asChild variant="outline" size="sm"><Link to={balancesPath}>View current balances</Link></Button>}
          <CopyOperationReference operationId={result.operationId} />
        </div>
      </AlertDescription>
    </Alert>
    <BalanceSnapshot balances={result.balances} />
  </>
}
