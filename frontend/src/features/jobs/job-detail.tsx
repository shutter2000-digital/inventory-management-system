import { useId, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link, Outlet, useNavigate, useParams } from "react-router"
import { TextField } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { RecordLink } from "@/components/inventory/record-links"
import { StaffReference } from "@/components/inventory/staff-reference"
import { OpeningBadge } from "@/components/inventory/status-badge"
import { PageHeader } from "@/components/shared/page-header"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import type { JobRequirementRevisionDto, JobSummaryDto } from "@/lib/api/generated/types.gen"
import { zGetJobPath } from "@/lib/api/generated/zod.gen"
import {
  canPostIssue, canRequestJobReduction, canPreviewJobAllocation, canReadStockDetail, hasStandardMaterialScope, jobAccess, meetsRequirement,
} from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancePath } from "@/lib/navigation/inventory-paths"
import { isJobRevision, jobAllocationPath, jobIssuePath, jobRequirementPath, jobRevisionPath, newJobReductionPath } from "@/lib/navigation/job-paths"
import { jobDetail, jobRevision } from "./api"
import { JobReadiness } from "./job-readiness"
import { BackToJobs, JobCard, JobNavigation, JobStatus, JobTable, MaterialName, Quantity } from "./job-values"

export function JobRecordRoute() {
  const { jobId } = useParams()
  if (!zGetJobPath.shape.id.safeParse(jobId).success) return <><BackToJobs /><ReadFailure error={null} /></>
  return <Outlet key={jobId} />
}

export function JobDetailPage() {
  const id = useParams().jobId!
  const { account, scope } = useVerifiedStaff()
  const detail = useQuery(jobDetail(scope, id))
  if (detail.isPending) return <LoadingState label="Loading job details…" />
  if (detail.isError) return <><BackToJobs /><ReadFailure error={detail.error} retry={() => void detail.refetch()} /></>
  const { job, requirementRevision } = detail.data
  const editable = job.status === "draft" && meetsRequirement(account, jobAccess.update)
  const hasDraft = job.currentApprovedRevision === null

  return <>
    <PageHeader title={job.title} description={`Job card ${job.jobCardReference}`} actions={<>
      <JobStatus status={job.status} />
      {job.status === "active" && canPostIssue(account) && <Button asChild><Link to={jobIssuePath(id)}>Issue stock</Link></Button>}
      <BackToJobs />
    </>} />
    <JobNavigation id={id} />
    <JobCard title={job.status === "draft" ? "Draft requirements" : hasDraft ? "Last draft requirements" : "Current approved BOM"}
      actions={<div className="flex flex-wrap gap-2">
        {job.status === "draft" && canPreviewJobAllocation(account) &&
          <Button asChild><Link to={jobAllocationPath(id)}>Preview allocation</Link></Button>}
        {editable && hasStandardMaterialScope(account) && requirementRevision.lines.length < 100 &&
          <Button variant="outline" asChild><Link to={jobRequirementPath(id)}>Add requirement</Link></Button>}
      </div>}>
      <RevisionEvidence revision={requirementRevision} />
      <RequirementTable revision={requirementRevision} editable={editable}
        allowReduction={job.status === "active" && canRequestJobReduction(account)} />
    </JobCard>
    <JobReadiness id={id} />
    <JobCard title="Requirement revisions">
      <RevisionLinks job={job} />
      <RevisionLookup job={job} />
    </JobCard>
  </>
}

function RevisionLinks({ job }: { job: JobSummaryDto }) {
  return <dl className="grid gap-4 text-sm sm:grid-cols-2">
    <div><dt className="text-muted-foreground">First approved BOM</dt>
      <dd>{job.originalApprovedRevision === null ? "Awaiting approval"
        : <RecordLink to={jobRevisionPath(job.id, job.originalApprovedRevision)}>Revision {job.originalApprovedRevision}</RecordLink>}</dd>
    </div>
    <div><dt className="text-muted-foreground">Current approved BOM</dt>
      <dd>{job.currentApprovedRevision === null ? "Awaiting approval"
        : <RecordLink to={jobRevisionPath(job.id, job.currentApprovedRevision)}>Revision {job.currentApprovedRevision}</RecordLink>}</dd>
    </div>
  </dl>
}

function RevisionLookup({ job }: { job: JobSummaryDto }) {
  const field = useId()
  const [error, setError] = useState<string>()
  const navigate = useNavigate()
  return <form noValidate className="flex flex-wrap items-start gap-2" onSubmit={(event) => {
    event.preventDefault()
    const input = event.currentTarget.elements.namedItem("revision") as HTMLInputElement
    const value = input.value.trim()
    if (!isJobRevision(value)) {
      setError("Enter a valid positive revision.")
      input.focus()
      return
    }
    void navigate(jobRevisionPath(job.id, value))
  }}>
    <div className="w-44">
      <TextField id={field} label="Revision number" name="revision" required maxLength={19} inputMode="numeric"
        error={error} onChange={() => setError(undefined)} />
    </div>
    <Button variant="outline" type="submit" className="mt-[1.375rem] h-9">View revision</Button>
  </form>
}

export function JobRevisionPage() {
  const { jobId, revision } = useParams()
  const id = jobId!
  return revision && isJobRevision(revision) ? <RevisionPage key={revision} id={id} revision={revision} />
    : <><BackToJobs jobId={id} /><ReadFailure error={null} /></>
}

function RevisionPage({ id, revision }: { id: string; revision: string }) {
  const { scope } = useVerifiedStaff()
  const snapshot = useQuery(jobRevision(scope, id, revision))
  return <>
    <PageHeader title={`Requirement revision ${revision}`} description="Recorded material requirements and approval evidence."
      actions={<BackToJobs jobId={id} />} />
    {snapshot.isPending ? <LoadingState label="Loading requirement revision…" /> : snapshot.isError
      ? <ReadFailure error={snapshot.error} retry={() => void snapshot.refetch()} />
      : <JobCard title={snapshot.data.approvedAt ? "Approved BOM snapshot" : "Draft snapshot"}>
        <RevisionEvidence revision={snapshot.data} />
        <RequirementTable revision={snapshot.data} historical />
      </JobCard>}
  </>
}

function RevisionEvidence({ revision }: { revision: JobRequirementRevisionDto }) {
  return <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-4">
    <div><dt className="text-muted-foreground">Revision</dt><dd>{revision.revision}</dd></div>
    <div><dt className="text-muted-foreground">Recorded</dt><dd><Timestamp value={revision.createdAt} /></dd></div>
    <div><dt className="text-muted-foreground">Recorded by</dt><dd><StaffReference id={revision.createdBy} /></dd></div>
    {revision.approvedAt && <div><dt className="text-muted-foreground">Approved</dt><dd><Timestamp value={revision.approvedAt} /></dd></div>}
    {revision.approvedBy && <div><dt className="text-muted-foreground">Approved by</dt><dd><StaffReference id={revision.approvedBy} /></dd></div>}
    {revision.signOffReference && <div><dt className="text-muted-foreground">External sign-off reference</dt>
      <dd className="wrap-break-word">{revision.signOffReference}</dd></div>}
    {revision.reason && <div className="sm:col-span-2"><dt className="text-muted-foreground">Reason</dt>
      <dd className="whitespace-pre-wrap wrap-break-word">{revision.reason}</dd></div>}
  </dl>
}

function RequirementTable({ revision, editable = false, historical = false, allowReduction = false }: {
  revision: JobRequirementRevisionDto; editable?: boolean; historical?: boolean; allowReduction?: boolean
}) {
  const { account } = useVerifiedStaff()
  const stock = canReadStockDetail(account) && !historical
  if (!revision.lines.length) return <p className="text-sm text-muted-foreground">No material requirements.</p>
  return <JobTable label={historical ? "Recorded requirements" : "Material requirements"} className="min-w-96">
    <TableHeader className="bg-muted/50"><TableRow>
      <TableHead scope="col">Material</TableHead><TableHead scope="col">Required</TableHead>
      {editable && <TableHead scope="col">Opening</TableHead>}
      {(editable || stock || allowReduction) && <TableHead scope="col"><span className="sr-only">Actions</span></TableHead>}
    </TableRow></TableHeader>
    <TableBody>{revision.lines.map((line) => <TableRow key={line.id}>
      <TableCell><MaterialName material={line.material} /></TableCell>
      <TableCell><Quantity value={line.requiredQuantity} unit={line.material.unitSymbol} /></TableCell>
      {editable && <TableCell><OpeningBadge established={line.material.openingEstablished} />
        {!line.material.active && <span className="mt-1 block text-xs text-warning">Inactive material</span>}</TableCell>}
      {(editable || stock || allowReduction) && <TableCell><div className="flex flex-wrap justify-end gap-x-3">
        {allowReduction && <RecordLink to={newJobReductionPath(revision.jobId, line.id)}>
          <span aria-label={`Request reduction for ${line.material.name}`}>Request reduction</span>
        </RecordLink>}
        {stock && <RecordLink to={balancePath(line.material.materialId)}>Stock balance</RecordLink>}
        {editable && line.material.active && <RecordLink to={jobRequirementPath(revision.jobId, line.material.materialId)}>
          <span aria-label={`Update ${line.material.name}`}>Update quantity</span>
        </RecordLink>}
      </div></TableCell>}
    </TableRow>)}</TableBody>
  </JobTable>
}
