import type { ReactNode } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { ArrowLeft } from "lucide-react"
import { AccessDenied, PageUnavailable } from "@/app/route-states"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { ApiError } from "@/lib/api/client"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { catalogueDetail, catalogueHome, type CatalogueKind, type CatalogueRecordFor } from "./api"

export function RecordPage<K extends CatalogueKind>({ kind, children }: {
  kind: K
  children: (record: CatalogueRecordFor<K>, refresh: () => void, refreshing: boolean) => ReactNode
}) {
  const { id } = useParams()
  const { scope } = useVerifiedStaff()
  const validId = z.uuid().safeParse(id).data
  const result = useQuery({ ...catalogueDetail(scope, kind, validId ?? ""), enabled: !!validId })
  if (!validId || (result.error instanceof ApiError && result.error.status === 404)) {
    return <><BackToCatalogue kind={kind} /><PageUnavailable /></>
  }
  if (result.error instanceof ApiError && (result.error.status === 401 || result.error.status === 403)) {
    return <AccessDenied />
  }
  if (!result.data && result.isPending) return <LoadingState label="Loading record…" />
  if (!result.data) return (
    <>
      <BackToCatalogue kind={kind} />
      <ErrorState title="Could not load the record" description="Check your connection and try again." />
      <Button variant="outline" className="self-start" onClick={() => void result.refetch()}>Try again</Button>
    </>
  )
  return (
    <>
      {!!result.error && <ErrorState title="Could not refresh the record" description="The displayed values are from the previous successful request." />}
      {children(result.data, () => void result.refetch(), result.isFetching)}
    </>
  )
}

export function BackToCatalogue({ kind, to }: { kind: CatalogueKind; to?: string }) {
  return <Button asChild variant="ghost" className="-ml-2 self-start px-2">
    <Link to={to ?? catalogueHome(kind)}><ArrowLeft aria-hidden="true" />{to ? "Back to record"
      : kind === "materials" ? "Back to materials" : kind === "suppliers" ? "Back to suppliers" : "Back to catalogue"}</Link>
  </Button>
}

export function RecordFacts({ children }: { children: ReactNode }) {
  return (
    <Card>
      <CardContent>
        <dl className="grid gap-x-8 gap-y-5 sm:grid-cols-2 lg:grid-cols-3">{children}</dl>
      </CardContent>
    </Card>
  )
}

export function Fact({ label, children }: { label: string; children: ReactNode }) {
  return <div className="min-w-0 space-y-1">
    <dt className="text-xs font-medium text-muted-foreground">{label}</dt>
    <dd className="text-sm wrap-break-word">{children ?? "Not specified"}</dd>
  </div>
}

const localTime = new Intl.DateTimeFormat("en-LK", { dateStyle: "medium", timeStyle: "short", timeZone: "Asia/Colombo" })
export function LocalTime({ value }: { value: string }) {
  return <time dateTime={value}>{localTime.format(new Date(value))}</time>
}

export function RecordDates({ createdAt, updatedAt }: { createdAt: string; updatedAt: string }) {
  return <>
    <Fact label="Created"><LocalTime value={createdAt} /></Fact>
    <Fact label="Last updated"><LocalTime value={updatedAt} /></Fact>
  </>
}
