import { Link } from "react-router"
import { RecordLink } from "@/components/inventory/record-links"
import { Timestamp } from "@/components/inventory/read-feedback"
import { Button } from "@/components/ui/button"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { JobCard, JobTable, MaterialName, Quantity } from "@/features/jobs/job-values"
import type { SessionDto, StockIssueLineRequest, StockIssueResultDto, StockMovementDto, StockReturnResultDto } from "@/lib/api/generated/types.gen"
import { canReadStockHistory, hasPermission, permissions } from "@/lib/auth/permissions"
import { dispositionsPath, movementPath, postingPath } from "@/lib/navigation/inventory-paths"
import { jobPath } from "@/lib/navigation/job-paths"
import { BalanceSnapshot } from "./balance-values"

export const issueModeLabels: Record<StockIssueLineRequest["kind"], string> = {
  reserved: "Reserved for job", unreservedJob: "Unreserved for job", unreservedNonJob: "Approved non-job purpose",
}

const historyModes: Record<NonNullable<StockMovementDto["issueSource"]>, StockIssueLineRequest["kind"]> = {
  reserved: "reserved", unreserved_job: "unreservedJob", non_job: "unreservedNonJob",
}

export function issueSourceLabel(row: StockMovementDto, canReadJobs: boolean) {
  if (row.issueSource === "non_job") return issueModeLabels.unreservedNonJob
  return canReadJobs && row.issueSource ? issueModeLabels[historyModes[row.issueSource]] : "Source details unavailable"
}

export function canViewIssueDispositions(account: SessionDto, row: StockMovementDto) {
  return canReadStockHistory(account) && row.kind === "issue" && (row.issueSource === "non_job" || hasPermission(account, permissions.jobsRead))
}

export function CommittedStockPosting({ result, replayed, account, another }: {
  result: StockIssueResultDto | StockReturnResultDto; replayed: boolean; account: SessionDto; another: () => void
}) {
  const issuance = "consumedReservations" in result
  const materials = new Map(result.balances.map((balance) => [balance.materialId, balance]))
  const jobs = hasPermission(account, permissions.jobsRead)
  const reference = issuance ? result.reference : null
  const notes = issuance ? result.notes : null
  return <>
    <JobCard title={replayed ? "Original stock posting confirmed" : issuance ? "Stock issue posted" : "Reusable return posted"}
      detail="Recorded lines and balances at commit." actions={<div className="flex flex-wrap gap-2">
        <Button asChild variant="outline"><Link to={postingPath(result.postingId)}>View committed posting</Link></Button>
        <Button type="button" onClick={another}>{issuance ? "New issue" : "New return"}</Button>
      </div>}>
      <p className="text-sm">Effective date <time dateTime={result.effectiveDate}>{result.effectiveDate}</time>
        {" · Recorded "}<Timestamp value={result.committedAt} /></p>
      {reference && <p className="text-sm wrap-break-word">Issue reference · {reference}</p>}
      {notes && <p className="text-sm whitespace-pre-wrap wrap-break-word">{notes}</p>}
      <JobTable label="Committed posting lines" className="min-w-116">
        <TableHeader><TableRow>{["Line", "Material", "Quantity", "Source and evidence", "Movement"].map((label) =>
          <TableHead key={label} scope="col">{label}</TableHead>)}</TableRow></TableHeader>
        <TableBody>{result.lines.map((line) => {
          const material = materials.get(line.materialId)
          const source = "issueMovementId" in line
          const movementId = source ? line.returnMovementId : line.movementId
          return <TableRow key={movementId}>
            <TableCell>{line.lineNo}</TableCell><TableCell>{material ? <MaterialName material={material} /> : "Material details unavailable"}</TableCell>
            <TableCell><Quantity value={source ? line.quantity : line.issuedQuantity} unit={source ? line.unit.symbol : line.unitSymbol} /></TableCell>
            <TableCell className="max-w-72 whitespace-normal wrap-break-word">
              {source ? <><RecordLink to={dispositionsPath(line.issueMovementId)}>Original issue dispositions</RecordLink>
                <p>{line.reason}</p><p>Capacity after line · <Quantity value={line.remainingDispositionCapacity} unit={line.unit.symbol} /></p></>
                : <><p>{issueModeLabels[line.kind]}</p>{line.purpose && <p>{line.purpose}</p>}</>}
              {jobs && line.jobId && <RecordLink to={jobPath(line.jobId)}>View job</RecordLink>}
              {issuance && jobs && result.consumedReservations.filter((event) => event.movementId === movementId).map((event) =>
                <p key={event.eventId}>Reservation event {event.eventNo} · <Quantity value={event.consumedQuantity}
                  unit={material?.unit.symbol ?? ""} /></p>)}
            </TableCell>
            <TableCell><RecordLink to={movementPath(movementId)}>View movement</RecordLink></TableCell>
          </TableRow>
        })}</TableBody>
      </JobTable>
    </JobCard>
    <BalanceSnapshot balances={result.balances} />
  </>
}
