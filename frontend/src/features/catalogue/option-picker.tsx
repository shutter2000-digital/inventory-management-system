import { useId, useState, type Ref } from "react"
import { useQuery } from "@tanstack/react-query"
import { Check, ChevronsUpDown } from "lucide-react"
import { LoadingState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Field, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover"
import { useDebouncedSearch } from "@/components/inventory/use-list-filters"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { catalogueList, type CatalogueRecordFor } from "./api"

export function OptionPicker<K extends "categories" | "units">({ kind, id, label, value, selectedLabel, allowClear,
  onSelect, disabled, invalid, describedBy, inputRef }: {
  kind: K
  id: string
  label: string
  value: string
  selectedLabel?: string
  allowClear?: boolean
  onSelect: (row: CatalogueRecordFor<K> | null) => void
  disabled?: boolean
  invalid?: boolean
  describedBy?: string
  inputRef?: Ref<HTMLButtonElement>
}) {
  const { scope } = useVerifiedStaff()
  const [open, setOpen] = useState(false)
  const [input, setInput] = useState("")
  const [page, setPage] = useState(1)
  const searchId = useId()
  const { search, waiting } = useDebouncedSearch(input)
  const results = useQuery({ ...catalogueList(scope, kind, { active: true, search, page, pageSize: 20, sort: "name" }),
    enabled: open && !waiting })
  const end = Math.min(5001, Math.ceil((results.data?.totalCount ?? 0) / 20))
  const searchLabel = `Search ${kind}`

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger asChild>
        <Button ref={inputRef} id={id} variant="outline" type="button" disabled={disabled} aria-label={label}
          aria-invalid={invalid} aria-describedby={describedBy} className="h-9 w-full justify-between font-normal">
          <span className="truncate">{selectedLabel ?? (value ? "Loading selection…" : allowClear ? "All categories" : `Choose ${label.toLowerCase()}`)}</span>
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
          All categories
        </Button>}
        {results.isPending || waiting ? <LoadingState label={`Loading ${kind}…`} /> : results.isError ? (
          <div className="space-y-2">
            <p role="alert" className="text-sm">Could not load {kind}.</p>
            <Button type="button" variant="outline" size="sm" onClick={() => void results.refetch()}>Try again</Button>
          </div>
        ) : (
          <>
            {!results.data?.items.length && <p role="status" className="text-sm text-muted-foreground">No matching active records.</p>}
            <ul className="max-h-52 space-y-0.5 overflow-y-auto" aria-label="Available options">
              {results.data?.items.map((record) => (
                <li key={record.id}>
                  <Button variant="ghost" type="button" className="h-auto min-h-8 w-full justify-between px-2 text-left whitespace-normal"
                    onClick={() => { onSelect(record); setOpen(false) }}>
                    <span className="min-w-0 wrap-break-word">{record.name} <span className="text-muted-foreground">· {record.code}</span></span>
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
