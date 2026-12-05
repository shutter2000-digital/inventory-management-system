import { ErrorState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { ApiError } from "@/lib/api/client"

const utc = new Intl.DateTimeFormat("en-GB", {
  year: "numeric", month: "short", day: "numeric", hour: "2-digit", minute: "2-digit",
  second: "2-digit", hourCycle: "h23", timeZone: "UTC", timeZoneName: "short",
})

export function Timestamp({ value }: { value: string }) {
  return <time dateTime={value} className="tabular-nums">{utc.format(new Date(value))}</time>
}

export function ReadFailure({ error, retry }: { error: unknown; retry?: () => void }) {
  const status = error instanceof ApiError ? error.status : undefined
  const denied = status === 401 || status === 403
  const missing = status === 404 || !retry
  return <div className="space-y-3">
    <ErrorState title={denied ? "Access denied" : missing ? "Record unavailable" : "Could not load this record"}
      description={denied ? "Your current account cannot access this record."
        : missing ? "Check the reference or return to the list." : "Check the connection and try loading the record again."} />
    {retry && !denied && !missing && <Button type="button" variant="outline" onClick={retry}>Try again</Button>}
  </div>
}
