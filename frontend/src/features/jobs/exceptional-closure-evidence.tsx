import { Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { EvidenceItem } from "@/features/reconciliation/evidence"
import type { ExceptionalClosureBasisDto, ExceptionalClosureLineDto } from "@/lib/api/generated/types.gen"
import { canReadStockHistory, canReadWasteReplacement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { dispositionsPath, movementPath } from "@/lib/navigation/inventory-paths"
import { jobOverrunPath, jobRevisionPath, wasteReplacementPath } from "@/lib/navigation/job-paths"
import { JobCard, JobTable, Quantity } from "./job-values"

const quantities = [
  ["approved", "Approved target"], ["ordinaryGrossIssued", "Gross ordinary issues"],
  ["returned", "Reusable ordinary returns"], ["ordinaryIssued", "Current ordinary net issues"],
  ["waste", "Recorded waste"], ["replacement", "Effective replacement"],
  ["overrun", "Effective overrun"], ["issued", "Total net issued"],
  ["installationTarget", "Installation target with overrun"], ["reserved", "Unused reserved stock"],
] as const

export function ClosureBasisEvidence({ basis, capturedAt }: { basis: ExceptionalClosureBasisDto; capturedAt?: string }) {
  const { account } = useVerifiedStaff()
  const materials = new Map(basis.materials.map((row) => [row.requirementId, row]))
  return <>
    <JobCard title={capturedAt ? "Material commitments at submission" : "Current material commitments"}>
      {capturedAt && <p className="text-sm text-muted-foreground">Captured <Timestamp value={capturedAt} /></p>}
      <div className="flex flex-wrap gap-4">
        <RecordLink to={jobRevisionPath(basis.jobId, basis.originalRevision)}>Original BOM revision {basis.originalRevision}</RecordLink>
        <RecordLink to={jobRevisionPath(basis.jobId, basis.approvedRevision)}>Reviewed BOM revision {basis.approvedRevision}</RecordLink>
      </div>
      <JobTable label="Material commitments by requirement" className="min-w-270">
        <TableHeader><TableRow><TableHead scope="col">Material</TableHead>
          {quantities.map(([key, text]) => <TableHead scope="col" key={key}>{text}</TableHead>)}</TableRow></TableHeader>
        <TableBody>{basis.materials.map((row) => <TableRow key={row.requirementId}>
          <TableCell>{row.materialName} <span className="text-muted-foreground">({row.materialCode})</span></TableCell>
          {quantities.map(([key]) => <TableCell key={key}><Quantity value={row[key]} unit={row.unit} /></TableCell>)}
        </TableRow>)}</TableBody>
      </JobTable>
    </JobCard>
    <JobCard title="Unused reservations reviewed for release">
      {basis.reservations.length === 0 ? <p className="text-sm">There were no unused reservations in this review.</p>
        : <ul className="space-y-2 text-sm">{basis.reservations.map((row) => {
          const material = materials.get(row.requirementId)
          return <li key={row.id} className="break-all">
            {material?.materialName} <Quantity value={row.quantity} unit={material?.unit ?? ""} /> from reservation {row.id}, version {row.version}
          </li>
        })}</ul>}
    </JobCard>
    {basis.activity.length > 0 && <JobCard title="Linked stock evidence">
      <ul className="space-y-2 text-sm">{basis.activity.map((row) => {
        const label = `${materials.get(row.requirementId)?.materialName ?? "Material"} · ${row.kind.replaceAll("_", " ")} · ${row.id}`
        const movement = row.kind === "issue" || row.kind === "reusable_return_movement"
        const history = canReadStockHistory(account)
        const replacement = canReadWasteReplacement(account)
        const path = movement && history ? movementPath(row.id)
          : row.sourceIssueId && history ? dispositionsPath(row.sourceIssueId)
          : row.kind === "approved_overrun" && replacement ? jobOverrunPath(basis.jobId, row.id)
          : row.kind === "approved_replacement" && replacement ? wasteReplacementPath(basis.jobId, row.id) : null
        return <li key={row.id} className="break-all">
          {path ? <RecordLink to={path}>{label}</RecordLink> : label}
        </li>
      })}</ul>
    </JobCard>}
  </>
}

export function SettlementEvidence({ lines, basis, cancelled }: {
  lines: ExceptionalClosureLineDto[]; basis: ExceptionalClosureBasisDto; cancelled: boolean
}) {
  return <div className="space-y-3">{lines.map((line) => {
    const material = basis.materials.find((row) => row.requirementId === line.requirementId)
    return <dl className="grid gap-3 border-b pb-3 text-sm sm:grid-cols-2" key={line.requirementId}>
      <EvidenceItem name={material?.materialName ?? "Material"}>
        <Quantity value={line.accountedQuantity} unit={material?.unit ?? ""} /> {cancelled ? "retained" : "installed"}
      </EvidenceItem>
      <EvidenceItem name="Evidence reference">{line.evidenceReference}</EvidenceItem>
      {line.shortfallReason && <EvidenceItem name="Reason for shortfall">{line.shortfallReason}</EvidenceItem>}
      {line.retentionReason && <EvidenceItem name="Custody and retention reason">{line.retentionReason}</EvidenceItem>}
    </dl>
  })}</div>
}