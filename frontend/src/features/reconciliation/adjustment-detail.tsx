import { useRef, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link, useParams } from "react-router"
import { useForm } from "react-hook-form"
import { z } from "zod"
import { NotesField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { mapStockFormErrors } from "@/components/inventory/stock-form-validation"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { quantityMillionths } from "@/features/materials/quantity"
import { balanceQuery } from "@/features/stock/api"
import { balanceQuantities, BalanceQuantity } from "@/features/stock/balance-values"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import type { AdjustmentDto, StockBalanceDto } from "@/lib/api/generated/types.gen"
import { zGetStockAdjustmentResponse } from "@/lib/api/generated/zod.gen"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { canReadStockDetail, canReadStockHistory, canRecordCount, hasPermission, meetsRequirement,
  permissions, reconciliationAccess } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { postingPath } from "@/lib/navigation/inventory-paths"
import { jobsPath } from "@/lib/navigation/job-paths"
import { adjustmentsPath, countPath, recountPath } from "@/lib/navigation/reconciliation-paths"
import { adjustmentQuery, countQuery, decideAdjustment, reconciliationActions } from "./api"
import {
  AdjustmentStatus, BackLink, CommittedEvidence, Confirmation, EvidenceItem, MaterialLabel, ObservedQuantities,
  precisionLabel, reconciliationProblem, recordedQuantity, useMaterialIdentity, validReason,
} from "./evidence"

export function AdjustmentDetailPage() {
  const id = z.uuid().safeParse(useParams().adjustmentId).data
  const { scope } = useVerifiedStaff()
  const query = useQuery({ ...adjustmentQuery(scope, id ?? "unselected"), enabled: !!id })
  return <>
    <PageHeader title="Adjustment evidence" actions={<BackLink to={adjustmentsPath}>Adjustments</BackLink>} />
    {!id || query.isError ? <ReadFailure error={query.error} retry={id ? () => void query.refetch() : undefined} />
      : query.isPending ? <LoadingState label="Loading adjustment evidence…" />
      : <AdjustmentRecord key={id} adjustment={query.data} refreshRequest={async () => (await query.refetch()).isSuccess}
        refreshing={query.isFetching} />}
  </>
}

type Decision = "approve" | "reject"
const decisionLabels = { approve: "Approve adjustment", reject: "Reject adjustment" } as const

function AdjustmentRecord({ adjustment, refreshRequest, refreshing }: {
  adjustment: AdjustmentDto; refreshRequest: () => Promise<boolean>; refreshing: boolean
}) {
  const { scope, account } = useVerifiedStaff()
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const { state } = operation
  const canReadCount = meetsRequirement(account, reconciliationAccess.counts)
  const canReadBalance = canReadStockDetail(account)
  const observation = useQuery({ ...countQuery(scope, adjustment.countId), enabled: canReadCount })
  const balance = useQuery({ ...balanceQuery(scope, adjustment.materialId), enabled: canReadBalance })
  const material = useMaterialIdentity(adjustment.materialId)
  const unit = material?.baseUnitId === adjustment.baseUnitId ? material.unit.symbol : undefined
  const counted = observation.isSuccess ? observation.data : undefined
  const current = balance.isSuccess ? balance.data : undefined
  const ownRequest = adjustment.requestedBy === account.userId
  const pending = adjustment.status === "pending"
  const reviewer = meetsRequirement(account, reconciliationAccess.decide)
  const [challenge, setChallenge] = useState<{ action: Decision; version: string; reason: string }>()
  const [problem, setProblem] = useState<{ message: string; code?: string }>()
  const [needsRefresh, setNeedsRefresh] = useState(false)
  const [staleCount, setStaleCount] = useState(false)
  const [reloading, setReloading] = useState(false)
  const trigger = useRef<HTMLButtonElement | null>(null)
  const form = useForm({ defaultValues: { reason: "" } })
  const original = (state.phase === "committed" || state.phase === "replayed")
    && (state.action === reconciliationActions.request || state.action === reconciliationActions.approve || state.action === reconciliationActions.reject)
    ? zGetStockAdjustmentResponse.safeParse(state.result).data : undefined
  const originalHere = original?.id === adjustment.id ? original : undefined
  const recoveredDecision = state.phase === "recovered" && (state.action === reconciliationActions.approve || state.action === reconciliationActions.reject)
    && state.references?.some(({ type, id }) => type === "adjustment_request" && id === adjustment.id)
  const canDecide = pending && reviewer && !ownRequest && !(originalHere && originalHere.status !== "pending") && !recoveredDecision
  const versionChanged = !!challenge && challenge.version !== adjustment.version
  const staleEvidence = staleCount || !!current && current.physicalVersion !== adjustment.physicalVersionAtCount
  const reservationConflict = !!current && quantityMillionths(adjustment.observedQuantity) < quantityMillionths(current.reserved)
  const staleProblem = problem?.code === "count.stale"
  const reservationProblem = problem?.code === "adjustment.reservedConflict"
  const signed = recordedQuantity(adjustment.quantityDelta, adjustment.quantityPrecision, true)

  async function refresh() {
    setReloading(true)
    try {
      const [loaded, refreshedBalance] = await Promise.all([
        refreshRequest(), canReadBalance && balance.refetch(), canReadCount && observation.refetch(),
      ])
      if (loaded) setNeedsRefresh(false)
      if (reservationProblem && refreshedBalance && refreshedBalance.isSuccess
        && quantityMillionths(adjustment.observedQuantity) >= quantityMillionths(refreshedBalance.data.reserved)) {
        setProblem(undefined)
      }
    } finally {
      setReloading(false)
    }
  }

  function review(action: Decision, button: HTMLButtonElement) {
    if (!canDecide || locked || refreshing || reloading || needsRefresh || (action === "approve" && staleCount)) return
    trigger.current = button
    void form.handleSubmit(({ reason }) => {
      const text = reason.trim()
      if (!validReason(text)) {
        form.setError("reason", { message: "Enter a meaningful decision reason of up to 1,000 characters." }, { shouldFocus: true })
        return
      }
      setChallenge({ action, version: adjustment.version, reason: text })
    })()
  }

  async function confirm() {
    if (!challenge || !canDecide || locked || versionChanged || needsRefresh) return
    setChallenge(undefined)
    setProblem(undefined)
    const outcome = await operation.submit(decideAdjustment(adjustment.id, challenge.action, {
      expectedVersion: challenge.version, reason: challenge.reason,
    }))
    if (outcome.status !== "rejected") return
    const code = outcome.error instanceof ApiError ? outcome.error.code : undefined
    setProblem({ code, message: reconciliationProblem(outcome.error) })
    mapStockFormErrors(form, outcome.error, ["reason"])
    if (code === "count.stale") setStaleCount(true)
    if (code === "resource.staleVersion" || code === "adjustment.invalidState") setNeedsRefresh(true)
    if (canReadBalance && (code === "count.stale" || code === "adjustment.reservedConflict")) void balance.refetch()
  }

  return <>
    {originalHere && (state.phase === "committed" || state.phase === "replayed") && <CommittedEvidence
      title={state.phase === "replayed" ? "Original adjustment result confirmed"
        : originalHere.status === "pending" ? "Adjustment request submitted" : "Adjustment decision recorded"} operationId={state.id}>
      <p>Original result <AdjustmentStatus status={originalHere.status} /> {recordedQuantity(originalHere.quantityDelta, originalHere.quantityPrecision, true)}
        {unit ? ` ${unit}` : ""}.</p>
      <p>{originalHere.status === "posted" ? "The signed adjustment was posted." : "This action left stock unchanged."}</p>
    </CommittedEvidence>}
    <Card className="min-w-0">
      <CardHeader className="gap-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="font-semibold">Recorded observation and request</h2>
          <AdjustmentStatus status={adjustment.status} />
        </div>
        <MaterialLabel materialId={adjustment.materialId} baseUnitId={adjustment.baseUnitId} />
      </CardHeader>
      <CardContent className="space-y-4">
        <ObservedQuantities {...adjustment} difference={adjustment.quantityDelta} precision={adjustment.quantityPrecision} unit={unit} />
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <EvidenceItem name="Observation time">{counted ? <Timestamp value={counted.countedAt} /> : "Available from the original count with count access"}</EvidenceItem>
          {counted && <EvidenceItem name="Counted by"><StaffReference id={counted.countedBy} /></EvidenceItem>}
          <EvidenceItem name="Recorded precision">{precisionLabel(adjustment.quantityPrecision)}</EvidenceItem>
          <EvidenceItem name="Requested by"><StaffReference id={adjustment.requestedBy} /></EvidenceItem>
          <EvidenceItem name="Requested at"><Timestamp value={adjustment.requestedAt} /></EvidenceItem>
          <EvidenceItem name="Request reason">{adjustment.reason}</EvidenceItem>
        </dl>
        {canReadCount && <RecordLink to={countPath(adjustment.countId)}>View original count</RecordLink>}
      </CardContent>
    </Card>
    {adjustment.decidedAt && <Card>
      <CardHeader><h2 className="font-semibold">Recorded decision</h2></CardHeader>
      <CardContent className="space-y-4">
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          {adjustment.decidedBy && <EvidenceItem name="Decided by"><StaffReference id={adjustment.decidedBy} /></EvidenceItem>}
          <EvidenceItem name="Decision time"><Timestamp value={adjustment.decidedAt} /></EvidenceItem>
          <EvidenceItem name="Decision reason">{adjustment.decisionReason}</EvidenceItem>
          <EvidenceItem name="Stock effect">{adjustment.status === "posted" ? `Posted ${signed}${unit ? ` ${unit}` : ""}` : "Stock unchanged"}</EvidenceItem>
        </dl>
        {adjustment.postingId && canReadStockHistory(account) &&
          <RecordLink to={postingPath(adjustment.postingId)}>View stock posting and movement</RecordLink>}
      </CardContent>
    </Card>}
    {canReadBalance && (current ? <CurrentStock balance={current} /> : balance.isPending
      ? <LoadingState label="Loading current stock context…" />
      : <p className="text-sm text-muted-foreground">Current stock context is unavailable. The recorded evidence is shown above.</p>)}
    {pending && staleEvidence && <Alert variant={staleProblem ? "destructive" : "default"} className="border-warning/45">
      <AlertTitle>Fresh count required</AlertTitle>
      <AlertDescription>{staleProblem ? problem.message : "Physical activity changed this evidence."} An independent reviewer can still reject the outdated request.</AlertDescription>
      {canRecordCount(account) && <Button asChild size="sm" variant="outline"><Link to={recountPath(adjustment.materialId)}>Record a fresh count</Link></Button>}
    </Alert>}
    {pending && (reservationConflict || reservationProblem) && <Alert variant={reservationProblem ? "destructive" : "default"} className="border-warning/45">
      <AlertTitle>{reservationProblem ? "Reservation conflict" : "Counted stock is below current reservations"}</AlertTitle>
      <AlertDescription>{reservationProblem ? problem.message : "Have authorized staff resolve the job allocation before approving."}</AlertDescription>
      {hasPermission(account, permissions.jobsRead) && <Button asChild size="sm" variant="outline"><Link to={jobsPath}>View jobs</Link></Button>}
    </Alert>}
    {problem && !staleProblem && !reservationProblem && <ErrorState title="Decision could not be recorded"
      description={problem.message} />}
    {pending && reviewer && ownRequest && <Alert>
      <AlertTitle>Independent reviewer required</AlertTitle>
      <AlertDescription>Another authorized staff member must approve or reject your request.</AlertDescription>
    </Alert>}
    {canDecide && <Card className="max-w-2xl">
      <CardHeader className="gap-2">
        <h2 className="font-semibold">Independent decision</h2>
        <p className="text-sm text-muted-foreground">Approval posts {signed}{unit ? ` ${unit}` : ""}. Rejection records a decision and leaves stock unchanged.</p>
      </CardHeader>
      <CardContent className="space-y-4">
        <NotesField id="adjustment-decision-reason" label="Decision reason" required maxLength={1000} disabled={locked}
          error={form.formState.errors.reason?.message} {...form.register("reason")} />
        <div className="flex flex-wrap gap-2">
          <Button type="button" disabled={locked || needsRefresh || refreshing || reloading || staleCount}
            onClick={(event) => review("approve", event.currentTarget)}>Approve adjustment</Button>
          <Button type="button" variant="outline" disabled={locked || needsRefresh || refreshing || reloading}
            onClick={(event) => review("reject", event.currentTarget)}>Reject adjustment</Button>
          <Button type="button" variant="outline" disabled={locked || refreshing || reloading} onClick={() => void refresh()}>Refresh review</Button>
        </div>
      </CardContent>
    </Card>}
    <Confirmation open={!!challenge} title={challenge ? `${decisionLabels[challenge.action]}?` : "Decide adjustment"}
      description={challenge?.action === "approve" ? `Post the reviewed adjustment of ${signed}${unit ? ` ${unit}` : ""}.`
        : "Record the rejection and keep the original count and request in history."}
      action={challenge ? decisionLabels[challenge.action] : "Confirm"} trigger={trigger} blocked={locked || !canDecide || versionChanged}
      onClose={() => setChallenge(undefined)} onConfirm={() => void confirm()}>
      {versionChanged ? <p role="alert" className="text-sm">The request changed. Close this review and check the updated evidence.</p>
        : <>
          {challenge?.action === "approve" && <dl className="grid grid-cols-2 gap-3 border-y py-3 text-sm">
            <EvidenceItem name="Expected stock">{recordedQuantity(adjustment.expectedOnHand, adjustment.quantityPrecision)} {unit}</EvidenceItem>
            <EvidenceItem name="Counted stock">{recordedQuantity(adjustment.observedQuantity, adjustment.quantityPrecision)} {unit}</EvidenceItem>
            <EvidenceItem name="Requested by"><StaffReference id={adjustment.requestedBy} /></EvidenceItem>
            {current && <EvidenceItem name="Current reservations"><BalanceQuantity balance={current} field="reserved" /> {current.unit.symbol}</EvidenceItem>}
          </dl>}
          <p className="text-sm whitespace-pre-wrap wrap-break-word">{challenge?.reason}</p>
        </>}
    </Confirmation>
  </>
}

function CurrentStock({ balance }: { balance: StockBalanceDto }) {
  return <Card className="min-w-0">
    <CardHeader className="gap-1">
      <h2 className="font-semibold">Current stock</h2>
      <p className="text-sm text-muted-foreground">Live balance as of <Timestamp value={balance.asOf} /></p>
    </CardHeader>
    <CardContent>
      <dl className="grid gap-4 text-sm sm:grid-cols-3">
        {balanceQuantities.map(([field, label]) => <EvidenceItem name={field === "reserved" ? "Current reservations" : label} key={field}>
          <BalanceQuantity balance={balance} field={field} /> {balance.openingEstablished && balance.unit.symbol}
        </EvidenceItem>)}
      </dl>
    </CardContent>
  </Card>
}
