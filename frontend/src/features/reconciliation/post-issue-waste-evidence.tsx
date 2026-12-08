import { RecordLink } from "@/components/inventory/record-links"
import type { IssueDispositionCapacityDto, StockControlJobDto, StockControlMaterialDto } from "@/lib/api/generated/types.gen"
import { dispositionsPath } from "@/lib/navigation/inventory-paths"
import { jobPath } from "@/lib/navigation/job-paths"
import { EvidenceItem, recordedQuantity } from "./evidence"

export function WasteSourceLinks({ issueId, job }: { issueId: string; job: StockControlJobDto | null }) {
  return <div className="flex flex-wrap gap-4">
    <RecordLink to={dispositionsPath(issueId)}>View original issue and dispositions</RecordLink>
    {job && <RecordLink to={jobPath(job.id)}>Job {job.reference}</RecordLink>}
  </div>
}

export function WasteCapacity({ capacity, material }: {
  capacity: IssueDispositionCapacityDto; material: StockControlMaterialDto
}) {
  const { precision, symbol } = material.unit
  const metrics = [
    ["Originally issued", capacity.issuedQuantity],
    ["Reusable returns", capacity.effectiveReturnedQuantity],
    ["Recorded waste", capacity.effectivePostIssueWasteQuantity],
    ["Remaining disposition capacity", capacity.remainingDispositionCapacity],
  ] as const
  return <dl className="grid grid-cols-2 gap-3 text-sm lg:grid-cols-4">
    {metrics.map(([name, value]) => <EvidenceItem key={name} name={name}>{recordedQuantity(value, precision)} {symbol}</EvidenceItem>)}
  </dl>
}
