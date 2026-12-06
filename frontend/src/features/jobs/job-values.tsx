import { ArrowLeft } from "lucide-react"
import type { ReactNode } from "react"
import { Link, NavLink } from "react-router"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Table } from "@/components/ui/table"
import type { JobMaterialDto, JobSummaryDto } from "@/lib/api/generated/types.gen"
import { jobPath, jobReservationsPath, jobsPath } from "@/lib/navigation/job-paths"

export const jobStatusLabels: Record<JobSummaryDto["status"], string> = {
  draft: "Draft", active: "Active", completed: "Completed", cancelled: "Cancelled",
}

export function JobStatus({ status }: { status: JobSummaryDto["status"] }) {
  return <Badge variant={status === "draft" || status === "cancelled" ? "secondary" : "outline"}
    className={status === "active" || status === "completed" ? "border-success/30 bg-success/8 text-success" : undefined}>
    {jobStatusLabels[status]}
  </Badge>
}

export function MaterialName({ material }: { material: Pick<JobMaterialDto, "name" | "code"> }) {
  return <div className="min-w-32 max-w-64 whitespace-normal wrap-break-word">
    <span className="block font-medium">{material.name}</span>
    <span className="text-xs text-muted-foreground">{material.code}</span>
  </div>
}

export function Quantity({ value, unit, absent = "—" }: { value: string | null; unit: string; absent?: string }) {
  return value === null ? <span className="text-muted-foreground">{absent}</span>
    : <span className="tabular-nums whitespace-nowrap">{value} {unit}</span>
}

export function JobTable({ label, children, className }: { label: string; children: ReactNode; className?: string }) {
  return <Table aria-label={label} className={className} containerProps={{
    tabIndex: 0, role: "region", "aria-label": `${label} table scroll area`, className: "min-w-0 focus-visible:outline focus-visible:outline-ring",
  }}>{children}</Table>
}

export function JobCard({ title, detail, actions, children }: {
  title: string; detail?: string; actions?: ReactNode; children: ReactNode
}) {
  return <Card className="min-w-0 gap-4">
    <CardHeader className="flex flex-wrap items-center justify-between gap-3">
      <div className="min-w-0 space-y-1">
        <h2 className="font-semibold">{title}</h2>
        {detail && <p className="text-sm text-muted-foreground">{detail}</p>}
      </div>
      {actions}
    </CardHeader>
    <CardContent className="min-w-0 space-y-4">{children}</CardContent>
  </Card>
}

export function BackToJobs({ jobId }: { jobId?: string }) {
  return <Button variant="outline" asChild><Link to={jobId ? jobPath(jobId) : jobsPath}>
    <ArrowLeft aria-hidden="true" />{jobId ? "Job details" : "Jobs"}
  </Link></Button>
}

export function JobNavigation({ id }: { id: string }) {
  return <nav aria-label="Job sections" className="flex flex-wrap gap-2 border-b pb-2">
    <Button variant="ghost" asChild><NavLink to={jobPath(id)} end className="aria-[current=page]:bg-muted">Overview</NavLink></Button>
    <Button variant="ghost" asChild><NavLink to={jobReservationsPath(id)} className="aria-[current=page]:bg-muted">Reservations</NavLink></Button>
  </nav>
}
