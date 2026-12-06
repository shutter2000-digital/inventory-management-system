import { useQuery } from "@tanstack/react-query"
import { ListFilter, InventoryTable, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { AddRecord, RecordLink } from "@/components/inventory/record-links"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import type { JobSummaryDto } from "@/lib/api/generated/types.gen"
import { zJobSummaryDto } from "@/lib/api/generated/zod.gen"
import { jobAccess, meetsRequirement } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobPath, newJobPath } from "@/lib/navigation/job-paths"
import { jobsList } from "./api"
import { JobStatus, jobStatusLabels } from "./job-values"

const sorts = ["updatedAt", "jobCardReference"] as const
const statuses = [["all", "All statuses"], ...zJobSummaryDto.shape.status.options.map((status) => [status, jobStatusLabels[status]] as const)] as const
const columns: InventoryColumn<JobSummaryDto>[] = [
  { id: "jobCardReference", header: "Job reference", cell: ({ row }) =>
    <RecordLink to={jobPath(row.original.id)}>{row.original.jobCardReference}</RecordLink> },
  { id: "title", header: "Title", cell: ({ row }) => <span className="block max-w-80 whitespace-normal wrap-break-word">{row.original.title}</span> },
  { id: "status", header: "Status", cell: ({ row }) => <JobStatus status={row.original.status} /> },
  { id: "requirements", header: "Materials", cell: ({ row }) => row.original.requirementCount },
  { id: "updatedAt", header: "Last updated", cell: ({ row }) => <Timestamp value={row.original.updatedAt} /> },
]

export function JobListPage() {
  const { account, scope } = useVerifiedStaff()
  const filters = usePagedList(sorts, "desc")
  const status = zJobSummaryDto.shape.status.safeParse(filters.params.get("status")).data
  const list = useQuery({ ...jobsList(scope, { ...filters.query, status }), enabled: !filters.waiting })

  return <>
    <PageHeader title="Jobs" description="Find job cards, review material readiness, and manage reservations."
      actions={meetsRequirement(account, jobAccess.create) && <AddRecord to={newJobPath}>New job draft</AddRecord>} />
    <InventoryTable caption="Jobs" columns={columns} result={list.data} loading={list.isPending}
      refreshing={list.isFetching} error={list.error} filters={filters} sortable={sorts}
      rowKey={(row) => row.id} minimumWidth="min-w-156" alignEnd={["requirements"]}
      search={{ label: "Search jobs", placeholder: "Job reference or title" }}
      filtered={filters.filtered || !!status} clearFilters={() => filters.clear({ status: undefined })}
      additionalFilters={<ListFilter label="Job status" value={status ?? "all"} choices={statuses}
        onChange={(value) => filters.setFilter("status", value)} />}
      emptyDescription="Job drafts and approved jobs will appear here." refresh={() => void list.refetch()} />
  </>
}
