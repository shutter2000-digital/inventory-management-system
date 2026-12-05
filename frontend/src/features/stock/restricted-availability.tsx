import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link } from "react-router"
import { Search } from "lucide-react"
import { TextField } from "@/components/inventory/field-control"
import { PageHeader } from "@/components/shared/page-header"
import { EmptyState, LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { ApiError } from "@/lib/api/client"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { availabilityQuery } from "./api"

export function RestrictedAvailability() {
  const { scope } = useVerifiedStaff()
  const [input, setInput] = useState("")
  const [code, setCode] = useState("")
  const result = useQuery({ ...availabilityQuery(scope, code), enabled: !!code })
  const item = result.data

  return <>
    <PageHeader title="Stock availability" description="Look up availability for an active material by its exact code."
      actions={<Button asChild variant="outline"><Link to="/app/materials">Find a material code</Link></Button>} />
    <Card>
      <CardContent>
        <form role="search" aria-label="Stock availability" className="flex flex-wrap items-end gap-3"
          onSubmit={(event) => {
            event.preventDefault()
            const term = input.trim().normalize("NFC")
            if (term && term === code) void result.refetch()
            else setCode(term)
          }}>
          <div className="min-w-0 flex-1 basis-48">
            <TextField type="search" id="availability-code" label="Material code" autoComplete="off" required maxLength={64}
              value={input} onChange={(event) => { setInput(event.target.value); setCode("") }} />
          </div>
          <Button type="submit" disabled={!input.trim() || result.isFetching}><Search aria-hidden="true" />Check availability</Button>
        </form>
      </CardContent>
    </Card>
    {code && result.isPending && <LoadingState label="Checking stock availability…" />}
    {code && result.isError && (result.error instanceof ApiError && result.error.status === 404
      ? <EmptyState title="No active material found" description="Check the material code or use the materials list to find an active code." />
      : <ReadFailure error={result.error} retry={() => void result.refetch()} />)}
    {code && item && !result.isError && <Card role="status">
      <CardContent className="grid min-w-0 gap-4 sm:grid-cols-[1fr_auto]">
        <div className="min-w-0 space-y-1">
          <p className="text-xs font-medium text-muted-foreground wrap-break-word">{item.code}</p>
          <h2 className="text-lg font-semibold wrap-break-word">{item.name}</h2>
          <p className="text-sm text-muted-foreground">Base unit {item.unit}</p>
        </div>
        <div className="min-w-0 space-y-1 sm:text-right">
          <p className="text-sm text-muted-foreground">Available quantity</p>
          <p className="text-2xl font-semibold tabular-nums wrap-break-word">{item.available ?? "Pending opening"}</p>
          {item.available === null && <p className="text-sm text-muted-foreground">Availability appears after opening is approved.</p>}
        </div>
      </CardContent>
    </Card>}
  </>
}
