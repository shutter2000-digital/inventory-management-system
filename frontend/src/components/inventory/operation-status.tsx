import { useEffect, useState } from "react"
import { Link, useLocation } from "react-router"
import { CheckCircle2, CircleAlert } from "lucide-react"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { useAuthSession } from "@/lib/auth/use-session"
import { jobExceptionRequestTypes } from "@/lib/navigation/job-paths"
import { receivePath } from "@/lib/navigation/inventory-paths"
import { CopyOperationReference } from "./copy-operation-reference"

export function OperationStatusPanel() {
  const { state, check, retry, dismiss, clearReviewedReminder } = useBusinessOperation()
  const { session } = useAuthSession()
  const { pathname } = useLocation()
  const references = state.phase === "idle" ? undefined : state.references
  const [links, setLinks] = useState<{ operation: string; session: typeof session; paths: Array<{ path: string; label: string }> }>()
  const operationId = state.phase === "idle" ? undefined : state.id
  const reallocation = state.phase !== "idle" && state.action === "ReallocateJobStock"
  const retryAt = state.phase === "unknown" ? state.retryAt : undefined
  const [releasedRetry, setReleasedRetry] = useState<number>()

  useEffect(() => {
    if (retryAt === undefined) return
    const timer = window.setTimeout(() => setReleasedRetry(retryAt), Math.max(0, retryAt - Date.now()))
    return () => window.clearTimeout(timer)
  }, [retryAt])

  useEffect(() => {
    if (!references?.length || !operationId) return
    let active = true
    void import("@/features/catalogue/api").then(({ referencePath }) => {
      const jobRequest = references.find((reference) => jobExceptionRequestTypes.includes(reference.type))
      const targets = reallocation ? references.filter((reference) => reference.type === "job")
        : jobRequest ? [jobRequest, ...references.filter((reference) => reference !== jobRequest)] : references
      const paths = targets.flatMap((reference, index) => {
        const path = referencePath(reference, session, references)
        if (!path) return []
        const label = reallocation ? index === 0 ? "View source job" : "View destination job" : "View current record"
        return [{ path, label }]
      })
      if (active) setLinks({ operation: operationId, session, paths: reallocation ? paths : paths.slice(0, 1) })
    })
    return () => { active = false }
  }, [references, operationId, reallocation, session])

  if (state.phase === "idle") return null
  if (state.phase === "committed" || state.phase === "replayed" || state.phase === "recovered") {
    if (state.action === "PostStockReceipt" && pathname === receivePath) return null
    const liveLinks = links?.operation === state.id && links.session === session ? links.paths : []
    if (state.phase === "committed" && !liveLinks.some(({ path }) => path === pathname)) return null
    const title = state.phase === "replayed" ? "Original change confirmed"
      : state.phase === "recovered" ? "Committed change found" : "Change saved"
    return (
      <Alert role="status" variant="default">
        <CheckCircle2 aria-hidden="true" />
        <AlertTitle>{title}</AlertTitle>
        <AlertDescription className="flex flex-wrap items-center gap-2">
          {liveLinks.filter(({ path }) => path !== pathname).map(({ path, label }) =>
            <Button key={path} variant="outline" size="sm" asChild><Link to={path}>{label}</Link></Button>)}
          <Button variant="ghost" size="sm" onClick={dismiss}>Dismiss</Button>
        </AlertDescription>
      </Alert>
    )
  }
  if (state.phase === "submitting") return null
  const checking = state.phase === "checking"
  return (
    <Alert role="status" className="border-warning/45">
      <CircleAlert className="text-warning" aria-hidden="true" />
      <AlertTitle>{checking ? "Checking the operation…" : "Outcome unknown"}</AlertTitle>
      <AlertDescription className="space-y-3">
        <p>{state.message ?? "Checking for an authorized committed result."}</p>
        {!checking && <div className="flex flex-wrap items-center gap-2">
          <Button size="sm" onClick={() => void check()}>Check operation status</Button>
          {state.canRetry ? (
            <Button size="sm" variant="outline" disabled={retryAt !== undefined && releasedRetry !== retryAt}
              onClick={() => void retry()}>Retry same request</Button>
          ) : (
            <AlertDialog>
              <AlertDialogTrigger asChild><Button size="sm" variant="ghost">Clear after review</Button></AlertDialogTrigger>
              <AlertDialogContent>
                <AlertDialogHeader>
                  <AlertDialogTitle>Clear the operation reminder?</AlertDialogTitle>
                  <AlertDialogDescription>
                    Review the current records and confirm the result with authorized staff before attempting another change.
                    Clearing the reminder records no outcome.
                  </AlertDialogDescription>
                </AlertDialogHeader>
                <AlertDialogFooter>
                  <AlertDialogCancel>Keep reminder</AlertDialogCancel>
                  <AlertDialogAction onClick={clearReviewedReminder}>Clear reminder</AlertDialogAction>
                </AlertDialogFooter>
              </AlertDialogContent>
            </AlertDialog>
          )}
          <CopyOperationReference key={state.id} operationId={state.id} />
        </div>}
      </AlertDescription>
    </Alert>
  )
}
