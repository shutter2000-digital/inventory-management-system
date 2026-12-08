import { useRef, useState } from "react"
import { useForm } from "react-hook-form"
import { NotesField } from "@/components/inventory/field-control"
import { ErrorState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { Confirmation, validReason } from "@/features/reconciliation/evidence"
import { isBusinessLocked, type BusinessCommand } from "@/lib/api/business-operations"
import { ApiError } from "@/lib/api/client"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { JobCard } from "./job-values"

export type JobDecisionChoice =
  | { action: "approve"; reason: string; reviewToken: string }
  | { action: "reject"; reason: string }

export function CopyJobRequestLink({ path }: { path: string }) {
  const [message, setMessage] = useState("")

  async function copy() {
    try {
      await navigator.clipboard.writeText(new URL(path, window.location.origin).href)
      setMessage("Request link copied.")
    } catch {
      setMessage("Copy the request link from your browser address bar.")
    }
  }

  return <div className="flex flex-wrap items-center gap-3">
    <Button type="button" variant="outline" onClick={() => void copy()}>Copy request link</Button>
    <p className="text-sm text-muted-foreground">Share this link with an appointed Director for review.</p>
    {message && <span className="text-sm" role="status">{message}</span>}
  </div>
}

export function JobExceptionDecision<T>({ title, approveLabel, approval, rejection, reviewToken, blocker, refreshing,
  refresh, command, errorMessage, onCommitted }: {
  title: string
  approveLabel: string
  approval?: string
  rejection: string
  reviewToken?: string | null
  blocker?: string
  refreshing: boolean
  refresh: () => Promise<boolean>
  command: (choice: JobDecisionChoice) => BusinessCommand<T>
  errorMessage: (error: unknown) => string
  onCommitted: (record: T) => void
}) {
  const operation = useBusinessOperation()
  const locked = isBusinessLocked(operation.state)
  const form = useForm({ defaultValues: { reason: "" } })
  const trigger = useRef<HTMLButtonElement>(null)
  const [review, setReview] = useState<JobDecisionChoice>()
  const [problem, setProblem] = useState<string>()
  const [needsRefresh, setNeedsRefresh] = useState(false)
  const canApprove = !!reviewToken && !blocker && !!approval
  const changed = review?.action === "approve" && (!canApprove || review.reviewToken !== reviewToken)
  const blocked = locked || refreshing || needsRefresh

  function prepare(action: JobDecisionChoice["action"], button: HTMLButtonElement) {
    if (blocked || (action === "approve" && !canApprove)) return
    trigger.current = button
    void form.handleSubmit(({ reason }) => {
      if (!validReason(reason))
        return form.setError("reason", { message: "Enter a meaningful decision reason." }, { shouldFocus: true })
      setReview(action === "approve" && reviewToken ? { action, reason: reason.trim(), reviewToken }
        : { action: "reject", reason: reason.trim() })
    })()
  }

  async function submit() {
    if (!review || changed || blocked) return
    setReview(undefined)
    setProblem(undefined)
    const result = await operation.submit(command(review))
    if (result.status === "committed" || result.status === "replayed") {
      onCommitted(result.data)
    } else if (result.status === "rejected") {
      setProblem(errorMessage(result.error))
      if (result.error instanceof ApiError && result.error.status === 409) setNeedsRefresh(true)
    }
  }

  async function refreshReview() {
    if (await refresh()) {
      setNeedsRefresh(false)
      setProblem(undefined)
    }
  }

  const approving = review?.action === "approve"
  return <>
    {blocker && <Alert variant="destructive">
      <AlertTitle>Approval blocked</AlertTitle>
      <AlertDescription>{blocker}</AlertDescription>
    </Alert>}
    {problem && <ErrorState title="Decision could not be recorded" description={problem} />}
    <JobCard title="Independent decision">
      <NotesField id="job-exception-decision-reason" label="Decision reason" required maxLength={1000} disabled={locked}
        error={form.formState.errors.reason?.message} {...form.register("reason")} />
      <div className="flex flex-wrap gap-2">
        <Button type="button" disabled={!canApprove || blocked} onClick={(event) => prepare("approve", event.currentTarget)}>{approveLabel}</Button>
        <Button type="button" variant="outline" disabled={blocked} onClick={(event) => prepare("reject", event.currentTarget)}>Reject request</Button>
        <Button type="button" variant="outline" disabled={locked || refreshing} onClick={() => void refreshReview()}>Refresh review</Button>
      </div>
    </JobCard>
    <Confirmation open={!!review} title={`${approving ? "Approve" : "Reject"} ${title}?`}
      description={approving ? approval ?? "Check the reviewed evidence before approval." : rejection}
      action={approving ? "Confirm approval" : "Confirm rejection"} trigger={trigger}
      blocked={changed || blocked} onClose={() => setReview(undefined)} onConfirm={() => void submit()}>
      {changed ? <p role="alert">The review evidence changed. Close this review and check the request.</p>
        : <p className="whitespace-pre-wrap wrap-break-word">{review?.reason}</p>}
    </Confirmation>
  </>
}