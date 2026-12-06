import { useId, useState, type Ref } from "react"
import { useQuery } from "@tanstack/react-query"
import { ChevronDown } from "lucide-react"
import { FieldControl, TextField, fieldDescription } from "@/components/inventory/field-control"
import { ReadFailure, Timestamp } from "@/components/inventory/read-feedback"
import { maximumPage, pageSize } from "@/components/inventory/use-list-filters"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { JobPicker } from "@/features/jobs/job-picker"
import { JobTable } from "@/features/jobs/job-values"
import { TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import type { JobSummaryDto, MaterialDto, StockMovementDto } from "@/lib/api/generated/types.gen"
import { hasPermission, permissions } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { movementsQuery } from "./api"
import { canViewIssueDispositions, issueSourceLabel } from "./issue-values"
import { SignedQuantity } from "./movement-values"

export function IssueSourcePicker({ label, value, selectedLabel, disabled, error, inputRef, onSelect }: {
  label: string; value: string; selectedLabel?: string; disabled: boolean; error?: string
  inputRef?: Ref<HTMLButtonElement>; onSelect: (row: StockMovementDto) => void
}) {
  const id = useId()
  const [open, setOpen] = useState(false)
  return <FieldControl id={id} label={label} required error={error}>
    <Dialog open={open && !disabled} onOpenChange={setOpen}>
      <DialogTrigger asChild><Button id={id} type="button" ref={inputRef} disabled={disabled} variant="outline"
        aria-label={label} aria-invalid={!!error} aria-describedby={fieldDescription(id, undefined, error)}
        className="h-auto min-h-9 justify-between py-2 text-left whitespace-normal">
        <span className="min-w-0 wrap-break-word">{selectedLabel ?? (value ? "Selected issue" : "Choose an original issue")}</span>
        <ChevronDown aria-hidden="true" />
      </Button></DialogTrigger>
      <DialogContent className="max-h-[calc(100dvh-2rem)] min-w-0 overflow-y-auto sm:max-w-4xl">
        <DialogHeader><DialogTitle>Choose original issue</DialogTitle>
          <DialogDescription>Filter committed issues by material, effective date or an authorized job.</DialogDescription></DialogHeader>
        {open && !disabled && <SourceSearch onSelect={(row) => { onSelect(row); setOpen(false) }} />}
      </DialogContent>
    </Dialog>
  </FieldControl>
}

function SourceSearch({ onSelect }: { onSelect: (row: StockMovementDto) => void }) {
  const { account, scope } = useVerifiedStaff()
  const id = useId()
  const canReadJobs = hasPermission(account, permissions.jobsRead)
  const [material, setMaterial] = useState<MaterialDto | null>(null)
  const [job, setJob] = useState<JobSummaryDto | null>(null)
  const [from, setFrom] = useState("")
  const [to, setTo] = useState("")
  const [page, setPage] = useState(1)
  const rangeError = !!from && !!to && from > to
  const result = useQuery({ ...movementsQuery(scope, {
    type: "issue", materialId: material?.id, jobId: canReadJobs ? job?.id : undefined, from: from || undefined, to: to || undefined,
    page, pageSize, sort: "effectiveDate", direction: "desc",
  }), enabled: !rangeError })
  const choices = result.data?.items.filter((row) => canViewIssueDispositions(account, row)) ?? []
  const end = Math.min(maximumPage, Math.max(1, Math.ceil((result.data?.totalCount ?? 0) / pageSize)))
  return <>
    <div className="grid min-w-0 gap-2 sm:grid-cols-2 lg:grid-cols-4">
      <FieldControl id={`${id}-material`} label="Filter by material">
        <OptionPicker id={`${id}-material`} label="Filter by material" kind="materials" includeArchived allowClear="All materials"
          value={material?.id ?? ""} selectedLabel={material?.name} onSelect={(value) => { setMaterial(value); setPage(1) }} />
      </FieldControl>
      {canReadJobs && <JobPicker label="Filter by job" value={job?.id} selectedLabel={job?.jobCardReference} allowClear
        onSelect={(value) => { setJob(value); setPage(1) }} />}
      <TextField id={`${id}-from`} label="From date" type="date" value={from} onChange={(event) => { setFrom(event.target.value); setPage(1) }} />
      <TextField id={`${id}-to`} label="To date" type="date" value={to} onChange={(event) => { setTo(event.target.value); setPage(1) }}
        error={rangeError ? "Choose an end date on or after the start date." : undefined} />
    </div>
    {!rangeError && (result.isPending ? <LoadingState label="Loading original issues…" /> : result.isError
      ? <ReadFailure error={result.error} retry={() => void result.refetch()} /> : <>
        {choices.length === 0 ? <p className="text-sm">No selectable issues on this page.</p> : <JobTable label="Original committed issues" className="min-w-148">
          <TableHeader><TableRow>{["Material", "Source", "Issued", "Recorded", ""].map((label, index) =>
            <TableHead key={label || index} scope="col">{label}</TableHead>)}</TableRow></TableHeader>
          <TableBody>{choices.map((row) => <TableRow key={row.id}>
            <TableCell className="max-w-56 whitespace-normal wrap-break-word">{row.materialName}<br />{row.materialCode}</TableCell>
            <TableCell className="max-w-48 whitespace-normal wrap-break-word">{issueSourceLabel(row, canReadJobs)}
              {canReadJobs && row.jobCardReference && <p>{row.jobCardReference}</p>}</TableCell>
            <TableCell><SignedQuantity value={row.quantityDelta} unit={row.unit} /></TableCell>
            <TableCell><Timestamp value={row.recordedAt} /><br />Line {row.lineNo}</TableCell>
            <TableCell><Button type="button" variant="outline" size="sm" onClick={() => onSelect(row)}>Select issue</Button></TableCell>
          </TableRow>)}</TableBody>
        </JobTable>}
        <nav aria-label="Original issue pages" className="flex flex-wrap items-center gap-2 text-xs">
          <Button type="button" size="sm" variant="outline" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous page</Button>
          <span>Page {page} of {end}</span>
          <Button type="button" size="sm" variant="outline" disabled={page >= end} onClick={() => setPage(page + 1)}>Next page</Button>
        </nav>
      </>)}
  </>
}
