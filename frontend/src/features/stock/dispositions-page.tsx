import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link, useParams } from "react-router"
import { z } from "zod"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { maximumPage, pageSize } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { JobCard, JobTable, Quantity } from "@/features/jobs/job-values"
import { isZeroQuantity } from "@/features/materials/quantity"
import type { IssueDispositionsDto, StockMovementDto } from "@/lib/api/generated/types.gen"
import { canRequestPostIssueWaste, canPostReturn, canRequestWasteReplacement, hasPermission, permissions } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementPath, movementsPath, postingPath, returnSourcePath } from "@/lib/navigation/inventory-paths"
import { newWasteRequestPath } from "@/lib/navigation/reconciliation-paths"
import { jobPath, newWasteReplacementPath } from "@/lib/navigation/job-paths"
import { dispositionsQuery, movementQuery } from "./api"
import { canViewIssueDispositions, issueSourceLabel } from "./issue-values"

export function DispositionsPage() {
  const id = z.uuid().safeParse(useParams().movementId).data
  return <>
    <PageHeader title="Issue dispositions" actions={<Button variant="outline" asChild><Link to={movementsPath}>Stock movements</Link></Button>} />
    {id ? <SourceHistory key={id} id={id} /> : <ReadFailure error={null} />}
  </>
}

function SourceHistory({ id }: { id: string }) {
  const { account, scope } = useVerifiedStaff()
  const [page, setPage] = useState(1)
  const movement = useQuery(movementQuery(scope, id))
  const source = movement.isSuccess && canViewIssueDispositions(account, movement.data) ? movement.data : undefined
  const query = useQuery({ ...dispositionsQuery(scope, id, { page, pageSize }), enabled: !!source })
  if (movement.isError) return <ReadFailure error={movement.error} retry={() => void movement.refetch()} />
  if (movement.isPending) return <LoadingState label="Loading original issue…" />
  if (!source) return <ReadFailure error={null} />
  if (query.isError) return <ReadFailure error={query.error} retry={() => void query.refetch()} />
  if (query.isPending) return <LoadingState label="Loading issue dispositions…" />
  const capacity = query.data
  const pages = Math.min(maximumPage, Math.max(1, Math.ceil(capacity.dispositions.totalCount / pageSize)))
  const linkJob = hasPermission(account, permissions.jobsRead) && capacity.jobId
  return <>
    <JobCard title="Original issue" detail={`${source.materialCode} · ${source.materialName}`} actions={
      !isZeroQuantity(capacity.remainingDispositionCapacity) && <div className="flex flex-wrap gap-2">
        {canPostReturn(account) && <Button asChild><Link to={returnSourcePath(source.id)}>Record reusable return</Link></Button>}
        {linkJob && canRequestPostIssueWaste(account) && <Button variant="outline" asChild>
          <Link to={newWasteRequestPath(source.id)}>Request post-issue waste</Link>
        </Button>}
      </div>}>
      <IssueSourceFacts source={source} capacity={capacity} canReadJobs={!!linkJob} />
      <div className="flex flex-wrap gap-3">
        <RecordLink to={movementPath(source.id)}>Original movement</RecordLink>
        <RecordLink to={postingPath(source.postingId)}>Original posting</RecordLink>
        {linkJob && <RecordLink to={jobPath(linkJob)}>View job</RecordLink>}
      </div>
    </JobCard>
    <JobCard title="Disposition history">
      {capacity.dispositions.items.length ? <JobTable label="Recorded dispositions" className="min-w-136">
        <TableHeader><TableRow>{["Event", "Quantity", "Reason", "Effective date", "Recorded", "Recorded by"].map((label) =>
          <TableHead key={label} scope="col">{label}</TableHead>)}</TableRow></TableHeader>
        <TableBody>{capacity.dispositions.items.map((row) => <TableRow key={row.id}>
          <TableCell>{row.returnMovementId
            ? <RecordLink to={movementPath(row.returnMovementId)}>Reusable return {row.eventNo}</RecordLink>
            : <div className="space-y-1"><span>Post-issue waste</span>
              {linkJob && row.kind === "post_issue_waste" && canRequestWasteReplacement(account) &&
                <RecordLink to={newWasteReplacementPath(linkJob, row.id)}>Request replacement for waste {row.eventNo}</RecordLink>}
            </div>}</TableCell>
          <TableCell><Quantity value={row.quantity} unit={capacity.unit.symbol} /></TableCell>
          <TableCell className="max-w-56 whitespace-pre-wrap wrap-break-word">{row.reason ?? "Approved waste"}</TableCell>
          <TableCell>{row.effectiveDate}</TableCell>
          <TableCell><Timestamp value={row.recordedAt} /></TableCell>
          <TableCell>{row.actor.displayName}</TableCell>
        </TableRow>)}</TableBody>
      </JobTable> : <p className="text-sm">No dispositions on this page.</p>}
      <nav aria-label="Disposition pages" className="flex flex-wrap items-center gap-3 text-xs">
        <Button size="sm" variant="outline" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous page</Button>
        <span>Page {page} of {pages}</span>
        <Button size="sm" variant="outline" disabled={page >= pages} onClick={() => setPage(page + 1)}>Next page</Button>
      </nav>
    </JobCard>
  </>
}

export function IssueSourceFacts({ source, capacity, canReadJobs }: {
  source: StockMovementDto; capacity: IssueDispositionsDto; canReadJobs: boolean
}) {
  const quantities = [
    ["Originally issued", capacity.issuedQuantity], ["Effective reusable returns", capacity.effectiveReturnedQuantity],
    ["Recorded post-issue waste", capacity.effectivePostIssueWasteQuantity], ["Remaining return capacity", capacity.remainingDispositionCapacity],
  ] as const
  return <div className="min-w-0 space-y-3">
    <p className="text-sm wrap-break-word">{issueSourceLabel(source, canReadJobs)}
      {canReadJobs && source.jobCardReference && ` · ${source.jobCardReference}`}
      {" · "}<time dateTime={source.effectiveDate}>{source.effectiveDate}</time>{" · Line "}{source.lineNo}</p>
    <dl className="grid gap-3 text-sm sm:grid-cols-2 xl:grid-cols-4">{quantities.map(([label, value]) => <div key={label}>
      <dt className="text-muted-foreground">{label}</dt><dd><Quantity value={value} unit={capacity.unit.symbol} /></dd>
    </div>)}</dl>
    <p className="text-xs text-muted-foreground">Source precision · {capacity.unit.precision === 0
      ? "whole quantities" : `up to ${capacity.unit.precision} decimal places`}</p>
  </div>
}
