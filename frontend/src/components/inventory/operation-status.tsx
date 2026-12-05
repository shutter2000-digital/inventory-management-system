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
import { receivePath } from "@/lib/navigation/inventory-paths"

export function OperationStatusPanel() {
  const { state, check, retry, dismiss, clearReviewedReminder } = useBusinessOperation()
  const { session } = useAuthSession()
  const { pathname } = useLocation()
  const references = state.phase === "idle" ? undefined : state.references
  const [link, setLink] = useState<{ operation: string; path: string }>()
  const operationId = state.phase === "idle" ? undefined : state.id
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
      const path = references.map((reference) => referencePath(reference, session)).find(Boolean)
      if (active && path) setLink({ operation: operationId, path })
    })
    return () => { active = false }
  }, [references, operationId, session])

  if (state.phase === "idle") return null
  if (state.phase === "committed" || state.phase === "replayed" || state.phase === "recovered") {
    if (state.action === "PostStockReceipt" && pathname === receivePath) return null
    const liveLink = link?.operation === state.id ? link.path : undefined
    if (state.phase === "committed" && liveLink !== pathname) return null
    const title = state.phase === "replayed" ? "Original change confirmed"
      : state.phase === "recovered" ? "Committed change found" : "Change saved"
    return (
      <Alert role="status" variant="default">
        <CheckCircle2 aria-hidden="true" />
        <AlertTitle>{title}</AlertTitle>
        <AlertDescription className="flex flex-wrap items-center gap-2">
          {liveLink && liveLink !== pathname && <Button variant="outline" size="sm" asChild><Link to={liveLink}>View current record</Link></Button>}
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
        <p className="text-xs">Operation ID <code className="font-mono break-all">{state.id}</code></p>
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
        </div>}
      </AlertDescription>
    </Alert>
  )
}
