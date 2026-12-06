import { useId, useState, type Ref } from "react"
import { useQuery } from "@tanstack/react-query"
import { ChevronsUpDown } from "lucide-react"
import { FieldControl, TextField, fieldDescription } from "@/components/inventory/field-control"
import { ReadFailure } from "@/components/inventory/read-feedback"
import { useDebouncedSearch } from "@/components/inventory/use-list-filters"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover"
import type { JobSummaryDto } from "@/lib/api/generated/types.gen"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { jobsList } from "./api"

export function JobPicker({ label, value, selectedLabel, onSelect, activeOnly, excludeId, allowClear, disabled, error, inputRef }: {
  label: string; value?: string; selectedLabel?: string; onSelect: (job: JobSummaryDto | null) => void
  activeOnly?: boolean; excludeId?: string; allowClear?: boolean; disabled?: boolean; error?: string; inputRef?: Ref<HTMLButtonElement>
}) {
  const { scope } = useVerifiedStaff()
  const id = useId()
  const searchId = useId()
  const selectionId = useId()
  const [open, setOpen] = useState(false)
  const [input, setInput] = useState("")
  const [page, setPage] = useState(1)
  const { search, waiting } = useDebouncedSearch(input)
  const jobs = useQuery({ ...jobsList(scope, {
    status: activeOnly ? "active" : undefined, page, pageSize: 20, search, sort: "jobCardReference", direction: "asc",
  }), enabled: open && !disabled && !waiting })
  const candidates = jobs.data?.items.filter((item) => item.id !== excludeId) ?? []
  const end = Math.min(5001, Math.max(1, Math.ceil((jobs.data?.totalCount ?? 0) / 20)))
  const pickerLabel = `Choose ${label.toLowerCase()}`
  return <FieldControl id={id} label={label} error={error} required={!allowClear}>
    <Popover open={open && !disabled} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <Button id={id} ref={inputRef} type="button" variant="outline" disabled={disabled} aria-label={label}
          aria-invalid={!!error} aria-describedby={[selectionId, fieldDescription(id, undefined, error)].filter(Boolean).join(" ")}
          className="h-auto min-h-9 w-full min-w-0 justify-between py-2 text-left font-normal whitespace-normal">
          <span id={selectionId} className="min-w-0 wrap-break-word">{selectedLabel ?? (value ? "Selected job" : allowClear ? "All jobs" : "Choose an active job")}</span>
          <ChevronsUpDown aria-hidden="true" />
        </Button>
      </PopoverTrigger>
      <PopoverContent aria-label={pickerLabel} align="start"
        className="w-[min(23rem,calc(100vw-2rem))] max-h-(--radix-popover-content-available-height) space-y-2 overflow-y-auto">
        <TextField id={searchId} type="search" label={activeOnly ? "Search active jobs" : "Search jobs"} value={input} maxLength={128}
          onChange={(event) => { setInput(event.target.value); setPage(1) }} />
        {allowClear && <Button type="button" variant="ghost" onClick={() => { onSelect(null); setOpen(false) }}>All jobs</Button>}
        {waiting || jobs.isPending ? <LoadingState label="Loading jobs…" /> : jobs.isError
          ? <ReadFailure error={jobs.error} retry={() => void jobs.refetch()} /> : <>
            {candidates.length === 0 && <p className="text-sm text-muted-foreground">No matching jobs on this page.</p>}
            <ul aria-label="Available jobs" className="max-h-52 overflow-y-auto">
              {candidates.map((job) => <li key={job.id}><Button type="button" variant="ghost"
                className="h-auto min-h-8 w-full justify-start py-2 text-left whitespace-normal"
                onClick={() => { onSelect(job); setOpen(false) }}>
                <span className="min-w-0 wrap-break-word">{job.jobCardReference} · {job.title}</span>
              </Button></li>)}
            </ul>
            {(page > 1 || end > 1) && <div className="flex flex-wrap items-center justify-between gap-2">
              <Button size="sm" type="button" variant="outline" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous jobs</Button>
              <span className="text-xs">Page {page} of {end}</span>
              <Button size="sm" type="button" variant="outline" disabled={page >= end} onClick={() => setPage(page + 1)}>Next jobs</Button>
            </div>}
          </>}
      </PopoverContent>
    </Popover>
  </FieldControl>
}
