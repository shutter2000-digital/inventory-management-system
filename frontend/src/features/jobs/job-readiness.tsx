import { useQuery } from "@tanstack/react-query"
import { Link } from "react-router"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { PrintRecord } from "@/components/inventory/print-record"
import { StaffReference } from "@/components/inventory/staff-reference"
import { LoadingState } from "@/components/shared/states"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { isZeroQuantity } from "@/features/materials/quantity"
import type { JobMaterialReadinessDto, JobReadinessDto } from "@/lib/api/generated/types.gen"
import { canReadStockHistory, canRequestExceptionalClosure, canRequestWasteReplacement, jobAccess, meetsRequirement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobIssuesHistoryPath } from "@/lib/navigation/inventory-paths"
import { jobClosurePath, newExceptionalClosurePath, newJobOverrunPath } from "@/lib/navigation/job-paths"
import { jobReadiness } from "./api"
import { JobCard, JobTable, MaterialName, Quantity, jobStatusLabels } from "./job-values"

const coverageLabels = { covered: "Covered", partiallyCovered: "Partially covered", unallocated: "Unallocated" } as const
const closureQuantities = [
  ["originalApprovedQuantity", "First approved"],
  ["approvedQuantity", "Current approved"],
  ["grossIssued", "Gross issued"],
  ["reusableReturned", "Reusable returned"],
  ["effectiveNetIssued", "Net issued"],
  ["outstandingReserved", "Outstanding reserved"],
] as const satisfies readonly (readonly [keyof JobMaterialReadinessDto, string])[]
const materialQuantities = [
  ...closureQuantities,
  ["effectivePostIssueWaste", "Recorded waste"],
  ["nonWasteNetIssued", "Ordinary net issued excluding waste"],
  ["effectiveWasteReplacement", "Effective replacement issued"],
  ["executedOverrun", "Overrun issued to date"],
  ["effectiveOverrun", "Effective overrun issued"],
  ["unallocatedDemand", "Unallocated demand"],
  ["remainingIssueDemand", "Remaining to issue"],
] as const satisfies readonly (readonly [keyof JobMaterialReadinessDto, string])[]

export function JobReadiness({ id }: { id: string }) {
  const { scope } = useVerifiedStaff()
  const query = useQuery(jobReadiness(scope, id))
  if (query.isPending) return <JobCard title="Material readiness"><LoadingState label="Loading readiness…" /></JobCard>
  if (query.isError) return <JobCard title="Material readiness"><ReadFailure error={query.error} retry={() => void query.refetch()} /></JobCard>
  const view = query.data
  const historical = view.status === "completed" || view.status === "cancelled"
  return <>
    <JobCard title={historical ? "Current material history" : "Material readiness"}
      detail={historical ? "Historical quantities may reflect reusable returns recorded after closure."
        : view.hasApprovedRequirements ? "Coverage and net issuance are tracked separately." : undefined}
      actions={<div className="flex flex-wrap gap-2">
        {view.hasApprovedRequirements && !query.isFetching && <PrintRecord title="Job material summary" report="jobs">
          <h2 className="text-lg font-bold">{view.jobCardReference} · {jobStatusLabels[view.status]}</h2>
          <p>First approved revision {view.originalApprovedRevision} · Current approved revision {view.currentApprovedRevision}</p>
          <p>Material position as of <Timestamp value={view.asOf} />. Waste is included in ordinary net issues.</p>
          {historical && <p>Later returns may differ from the original closure record.</p>}
          {view.requirements.map(line => <section key={line.requirementId} className="mt-4 break-inside-avoid border-t pt-2">
            <h3 className="font-bold">{line.material.code} · {line.material.name} ({line.material.unitSymbol})</h3>
            <dl className="grid grid-cols-2 gap-x-6">
              {materialQuantities.map(([key, label]) => line[key] !== undefined &&
                <div key={key} className="flex justify-between gap-2">
                  <dt>{label}</dt><dd className="tabular-nums">{line[key] ?? "—"}</dd>
                </div>)}
            </dl>
          </section>)}
        </PrintRecord>}
        <Button variant="outline" size="sm" disabled={query.isFetching} onClick={() => void query.refetch()}>Refresh readiness</Button>
      </div>}>
      {!view.hasApprovedRequirements
        ? <p className="text-sm">No approved material requirements.</p>
        : <ReadinessTable view={view} />}
      <p className="text-xs text-muted-foreground">As of <Timestamp value={view.asOf} /></p>
      {!historical && <ClosureReadiness view={view} />}
    </JobCard>
    {view.closure && <ClosureEvidence view={view} closure={view.closure} />}
  </>
}

function ReadinessTable({ view }: { view: JobReadinessDto }) {
  const { account } = useVerifiedStaff()
  const canRequest = view.status === "active" && canRequestWasteReplacement(account)
  const optional = ["effectiveWasteReplacement", "executedOverrun", "effectiveOverrun"]
  const columns = materialQuantities.filter(([key]) => !optional.includes(key)
    || view.requirements.some((line) => line[key] !== undefined))
  return <JobTable label="Readiness by material" className="min-w-270">
    <TableHeader className="bg-muted/50"><TableRow>
      <TableHead scope="col">Material</TableHead>
      <TableHead scope="col">Coverage and issuance</TableHead>
      {columns.map(([key, label]) => <TableHead key={key} scope="col">{label}</TableHead>)}
      {view.currentAvailabilityDisclosed && <>
        <TableHead scope="col">Free stock</TableHead><TableHead scope="col">Coverable shortage</TableHead>
      </>}
    </TableRow></TableHeader>
    <TableBody>{view.requirements.map((line) => <TableRow key={line.requirementId}>
      <TableCell>
        <MaterialName material={line.material} />
        {canRequest && line.approvedQuantity && <Button asChild variant="link" size="sm" className="px-0">
          <Link to={newJobOverrunPath(view.jobId, line.requirementId)} aria-label={`Request overrun for ${line.material.name}`}>Request overrun</Link>
        </Button>}
      </TableCell>
      <TableCell><div className="flex flex-col items-start gap-1">
        {line.coverage && <Badge variant="outline">{coverageLabels[line.coverage]}</Badge>}
        <span className="text-xs text-muted-foreground">{line.fullyNetIssued ? "Fully net issued" : "Net issue incomplete"}</span>
      </div></TableCell>
      {columns.map(([key]) => <TableCell key={key}><Quantity value={line[key] ?? null} unit={line.material.unitSymbol} /></TableCell>)}
      {view.currentAvailabilityDisclosed && <>
        <TableCell><Quantity value={line.currentAvailable} unit={line.material.unitSymbol} absent="Unavailable" /></TableCell>
        <TableCell><Quantity value={line.currentlyCoverableShortage} unit={line.material.unitSymbol} absent="Unavailable" /></TableCell>
      </>}
    </TableRow>)}</TableBody>
  </JobTable>
}

function ClosureReadiness({ view }: { view: JobReadinessDto }) {
  const { account } = useVerifiedStaff()
  const allowed = view.actorCanClose && !!view.reviewToken && meetsRequirement(account, jobAccess.close)
  const cancelBlocked = view.cancellationBlocker === "job.closureReconciliation"
  const wasteSettlement = view.completionBlocker === "job.wasteSettlementRequired"
  return <div className="space-y-3 border-t pt-3 text-sm">
    {wasteSettlement ? <p>{view.requirements.some((line) => !isZeroQuantity(line.effectivePostIssueWaste))
      ? "Recorded waste requires an authorized settlement before the job can be completed or cancelled."
      : "An outstanding material overrun requires an authorized settlement before closure."}</p>
      : view.status === "active" && <p>{view.completionBlocker === "job.closureReconciliation"
      ? "Reconcile issued quantities and outstanding reservations before completion."
      : view.completionBlocker ? "The job cannot be completed in its current state."
        : "Material requirements for normal completion are satisfied."}</p>}
    {cancelBlocked && <p>Cancellation requires zero net issued stock. Review the original issues and eligible reusable returns.</p>}
    <div className="flex flex-wrap gap-2">
      {allowed && view.status === "active" && view.canComplete &&
        <Button asChild><Link to={jobClosurePath(view.jobId, "complete")}>Complete job</Link></Button>}
      {view.status === "active" && view.hasApprovedRequirements && canRequestExceptionalClosure(account) &&
        <Button asChild variant="outline"><Link to={newExceptionalClosurePath(view.jobId)}>Request exceptional closure</Link></Button>}
      {allowed && view.canCancel && <Button asChild variant="outline"><Link to={jobClosurePath(view.jobId, "cancel")}>Cancel job</Link></Button>}
      {(cancelBlocked || wasteSettlement) && canReadStockHistory(account) && <Button asChild variant="outline">
        <Link to={jobIssuesHistoryPath(view.jobId)}>View original issues</Link>
      </Button>}
    </div>
  </div>
}

export function ClosureEvidence({ view, closure }: { view: JobReadinessDto | undefined; closure: NonNullable<JobReadinessDto["closure"]> }) {
  const materials = new Map(view?.requirements.map((line) => [line.material.materialId, line.material]))
  const confirmation = closure.confirmation
  const fields = [
    ["Previous status", jobStatusLabels[closure.previousStatus]], ["Effective date", closure.effectiveDate],
    ["Recorded", <Timestamp value={closure.recordedAt} />], ["Recorded by", <StaffReference id={closure.actorId} />],
    ["Approved revision", closure.approvedRevision ?? "No approved revision"], ["Closure reason", closure.reason],
    ...(confirmation ? [
      ["Installation", confirmation.installationConfirmed ? "Confirmed" : "Unconfirmed"],
      ["Customer handover", confirmation.customerHandoverConfirmed ? "Confirmed" : "Unconfirmed"],
      ["Material reconciliation", confirmation.materialReconciliationConfirmed ? "Confirmed" : "Unconfirmed"],
      ["Supervisor confirmation", confirmation.supervisorConfirmation],
      ...(confirmation.externalHandoverReference ? [["External handover reference", confirmation.externalHandoverReference]] : []),
    ] : []),
  ] as const
  return <JobCard title="Original closure evidence" detail={`${jobStatusLabels[closure.status]} quantities recorded at closure.`}>
    <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-3">
      {fields.map(([label, value]) => <div key={String(label)}><dt className="text-muted-foreground">{label}</dt>
        <dd className="whitespace-pre-wrap wrap-break-word">{value}</dd></div>)}
    </dl>
    {closure.reviewedMaterials.length > 0 && <JobTable label="Quantities at closure" className="min-w-188">
      <TableHeader className="bg-muted/50"><TableRow><TableHead scope="col">Material</TableHead>
        {closureQuantities.map(([key, label]) => <TableHead key={key} scope="col">{label}</TableHead>)}
      </TableRow></TableHeader>
      <TableBody>{closure.reviewedMaterials.map((line) => {
        const material = materials.get(line.materialId)
        return <TableRow key={line.requirementId}><TableCell>{material ? <MaterialName material={material} /> : "Material details unavailable"}</TableCell>
          {closureQuantities.map(([key]) => <TableCell key={key}><Quantity value={line[key]} unit={line.unitSymbol} /></TableCell>)}
        </TableRow>
      })}</TableBody>
    </JobTable>}
  </JobCard>
}
