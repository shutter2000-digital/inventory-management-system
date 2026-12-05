import { useId, useState, type ReactNode, type Ref } from "react"
import { useQuery } from "@tanstack/react-query"
import { Check, ChevronsUpDown } from "lucide-react"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Field, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover"
import { useDebouncedSearch } from "@/components/inventory/use-list-filters"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { catalogueList, type CatalogueKind, type CatalogueRecordFor, type ListQuery } from "./api"

export function OptionPicker<K extends CatalogueKind>({ kind, id, label, value, selectedLabel, allowClear,
  onSelect, disabled, invalid, describedBy, inputRef, openingStatus, includeArchived, renderRecord }: {
  kind: K
  id: string
  label: string
  value: string
  selectedLabel?: string
  allowClear?: boolean | string
  onSelect: (row: CatalogueRecordFor<K> | null) => void
  disabled?: boolean
  invalid?: boolean
  describedBy?: string
  inputRef?: Ref<HTMLButtonElement>
  openingStatus?: ListQuery["openingStatus"]
  includeArchived?: boolean
  renderRecord?: (row: CatalogueRecordFor<K>) => ReactNode
}) {
  const { scope } = useVerifiedStaff()
  const [open, setOpen] = useState(false)
  const [input, setInput] = useState("")
  const [page, setPage] = useState(1)
  const searchId = useId()
  const selectionId = useId()
  const { search, waiting } = useDebouncedSearch(input)
  const results = useQuery({ ...catalogueList(scope, kind, {
    active: includeArchived ? undefined : true, openingStatus, search, page, pageSize: 20, sort: "name",
  }),
    enabled: open && !waiting })
  const end = Math.min(5001, Math.ceil((results.data?.totalCount ?? 0) / 20))
  const searchLabel = `Search ${kind}`
  const clearLabel = typeof allowClear === "string" ? allowClear : "All categories"

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <Button ref={inputRef} id={id} variant="outline" type="button" disabled={disabled} aria-label={label}
          aria-invalid={invalid} aria-describedby={[describedBy, selectedLabel && selectionId].filter(Boolean).join(" ") || undefined}
          className="h-auto min-h-9 w-full min-w-0 justify-between py-2 text-left font-normal">
          <span id={selectionId} className="min-w-0 whitespace-normal wrap-break-word">{selectedLabel ?? (value ? "Loading selection…" : allowClear ? clearLabel : `Choose ${label.toLowerCase()}`)}</span>
          <ChevronsUpDown aria-hidden="true" className="text-muted-foreground" />
        </Button>
      </PopoverTrigger>
      <PopoverContent align="start" aria-label={`Choose ${label.toLowerCase()}`}
        className="w-[min(21rem,calc(100vw-2rem))] max-h-(--radix-popover-content-available-height) overflow-y-auto">
        <Field>
          <FieldLabel htmlFor={searchId}>{searchLabel}</FieldLabel>
          <Input id={searchId} type="search" value={input} maxLength={128} autoComplete="off"
            onChange={(event) => { setInput(event.target.value); setPage(1) }} />
        </Field>
        {allowClear && <Button type="button" variant="ghost" className="justify-start" onClick={() => { onSelect(null); setOpen(false) }}>
          {clearLabel}
        </Button>}
        {results.isPending || waiting ? <LoadingState label={`Loading ${kind}…`} /> : results.isError ? (
          <div className="space-y-2">
            <p role="alert" className="text-sm">Could not load {kind}.</p>
            <Button type="button" variant="outline" size="sm" onClick={() => void results.refetch()}>Try again</Button>
          </div>
        ) : (
          <>
            {!results.data?.items.length && <p role="status" className="text-sm text-muted-foreground">
              {includeArchived ? "No matching records." : "No matching active records."}
            </p>}
            <ul className="max-h-52 space-y-0.5 overflow-y-auto" aria-label="Available options">
              {results.data?.items.map((record) => (
                <li key={record.id}>
                  <Button variant="ghost" type="button" className="h-auto min-h-8 w-full justify-between px-2 text-left whitespace-normal"
                    onClick={() => { onSelect(record); setOpen(false) }}>
                    <span className="min-w-0 wrap-break-word">
                      {renderRecord ? renderRecord(record) : <>{record.name} <span className="text-muted-foreground">· {record.code}</span></>}
                    </span>
                    {record.id === value && <Check aria-hidden="true" />}
                  </Button>
                </li>
              ))}
            </ul>
            {(end > 1 || page > 1) && <div className="flex items-center justify-between gap-2">
              <Button type="button" size="sm" variant="outline" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button>
              <span className="text-xs tabular-nums">Page {page}</span>
              <Button type="button" size="sm" variant="outline" disabled={page >= end} onClick={() => setPage(page + 1)}>Next</Button>
            </div>}
          </>
        )}
      </PopoverContent>
    </Popover>
  )
}
