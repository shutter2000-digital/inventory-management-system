import { useEffect, useRef } from "react"
import { CircleAlert } from "lucide-react"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Button } from "@/components/ui/button"
import { useAuthSession } from "@/lib/auth/use-session"
import type { useCredentialAction } from "./use-credential-action"

export function SessionNotice() {
  const { session } = useAuthSession()
  if (!session.notice) return null
  const success = session.notice.tone === "success"
  return (
    <Alert variant={success ? "default" : "destructive"} role={success ? "status" : "alert"}
      className={success ? "border-success/40 text-success" : undefined}>
      <AlertDescription className="text-current">{session.notice.message}</AlertDescription>
    </Alert>
  )
}

export function CredentialFeedback({ action }: { action: ReturnType<typeof useCredentialAction> }) {
  const focus = useRef<HTMLDivElement>(null)
  useEffect(() => { if (action.problem) focus.current?.focus() }, [action.problem])

  if (!action.problem && !action.tokenRefreshed) return null
  if (action.tokenRefreshed) {
    return <p role="status" className="text-sm text-success">Form security refreshed. Submit again when ready.</p>
  }

  return (
    <Alert ref={focus} tabIndex={-1} variant="destructive">
      <CircleAlert aria-hidden="true" />
      <AlertTitle>{action.problem?.title}</AlertTitle>
      {action.problem?.message && <AlertDescription>{action.problem.message}</AlertDescription>}
      {action.problem?.csrf && (
        <Button type="button" className="col-start-2 mt-2 w-fit" variant="outline"
          disabled={action.refreshing} onClick={() => void action.refreshToken()}>
          {action.refreshing ? "Refreshing…" : "Refresh form security"}
        </Button>
      )}
    </Alert>
  )
}
