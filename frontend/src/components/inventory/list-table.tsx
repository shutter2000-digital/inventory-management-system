import { useId, type ReactNode, type Ref } from "react"
import {
  rowPaginationFeature, rowSortingFeature, tableFeatures, useTable, type ColumnDef, type RowData,
} from "@tanstack/react-table"
import { ArrowDown, ArrowUp, ArrowUpDown, ChevronLeft, ChevronRight, RefreshCw, Search } from "lucide-react"
import { EmptyState, ErrorState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card } from "@/components/ui/card"
import { Field, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Pagination, PaginationContent, PaginationItem } from "@/components/ui/pagination"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { ApiError } from "@/lib/api/client"
import { maximumPage, type ListFilters } from "./use-list-filters"

const features = tableFeatures({ rowPaginationFeature, rowSortingFeature })
export type InventoryColumn<Row extends RowData> = ColumnDef<typeof features, Row>
type Page<Row> = { items: Row[]; page: number; totalCount: number }

export function ListFilter({ label, value, onChange, choices, disabled, error, inputRef }: {
  label: string; value: string; onChange: (value: string) => void; choices: readonly (readonly [string, string])[]
  disabled?: boolean; error?: string; inputRef?: Ref<HTMLButtonElement>
}) {
  const id = useId()
  return (
    <Field className="min-w-28 sm:w-auto" data-invalid={!!error}>
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <Select value={value} onValueChange={onChange} disabled={disabled}>
        <SelectTrigger ref={inputRef} id={id} aria-invalid={!!error} aria-describedby={error ? `${id}-error` : undefined}
          className="h-9 w-full text-sm"><SelectValue /></SelectTrigger>
        <SelectContent position="popper">
          {choices.map(([key, caption]) => <SelectItem key={key} value={key}>{caption}</SelectItem>)}
        </SelectContent>
      </Select>
      {error && <FieldError id={`${id}-error`}>{error}</FieldError>}
    </Field>
  )
}

const lifecycleChoices = [["all", "All statuses"], ["true", "Active"], ["false", "Archived"]] as const
export function LifecycleFilter({ filters }: { filters: ListFilters }) {
  return <ListFilter label="Status" value={filters.query.active === undefined ? "all" : String(filters.query.active)}
    choices={lifecycleChoices} onChange={filters.setActive} />
}

export function InventoryTable<Row extends RowData>({ caption, columns, result, loading, refreshing, error,
  filters, additionalFilters, filtered, clearFilters, refresh, rowKey, emptyDescription, minimumWidth = "min-w-120",
  search = { label: `Search ${caption.toLowerCase()}`, placeholder: "Name or code" }, sortable = ["name", "code"], alignEnd = [],
}: {
  caption: string
  columns: InventoryColumn<Row>[]
  result?: Page<Row>
  loading: boolean
  refreshing: boolean
  error: unknown
  filters: Pick<ListFilters, "input" | "waiting" | "filtered" | "updateInput" | "clear" | "setPage" | "setSort"> & {
    query: { page: number; pageSize: number; sort: string; direction: "asc" | "desc" }
  }
  additionalFilters?: ReactNode
  filtered?: boolean
  clearFilters?: () => void
  refresh?: () => void
  rowKey: (row: Row) => string
  emptyDescription: string
  minimumWidth?: string
  search?: false | { label: string; placeholder?: string }
  sortable?: readonly string[]
  alignEnd?: readonly string[]
}) {
  const searchId = useId()
  const { page, pageSize, sort, direction } = filters.query
  const hasFilters = filtered ?? filters.filtered
  const pending = loading || filters.waiting
  const maxPage = Math.min(maximumPage, Math.max(1, Math.ceil((result?.totalCount ?? 0) / pageSize)))
  const table = useTable({
    features,
    data: result?.items ?? [],
    columns,
    getRowId: rowKey,
    rowCount: result?.totalCount ?? 0,
    manualPagination: true,
    manualSorting: true,
    state: { pagination: { pageIndex: page - 1, pageSize }, sorting: [{ id: sort, desc: direction === "desc" }] },
    onPaginationChange: (next) => {
      const current = { pageIndex: page - 1, pageSize }
      const requested = (typeof next === "function" ? next(current) : next).pageIndex + 1
      if (requested <= maxPage) filters.setPage(requested)
    },
  })
  const clear = clearFilters ?? filters.clear
  const unusable = error instanceof ApiError && (error.status === 401 || error.status === 403)
  const showTable = !pending && !unusable && (result?.items.length ?? 0) > 0
  const showEmpty = !pending && !error && (result?.items.length ?? 0) === 0
  const first = result?.items.length ? (page - 1) * pageSize + 1 : 0
  const last = first ? first + result!.items.length - 1 : 0

  return (
    <Card className="min-w-0 gap-0 py-0">
      <div className="flex flex-wrap items-end gap-3 border-b px-4 py-4 print:hidden">
        {search && <Field className="min-w-40 flex-1 basis-full sm:basis-44">
          <FieldLabel htmlFor={searchId}>{search.label}</FieldLabel>
          <div className="relative">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden="true" />
            <Input id={searchId} type="search" placeholder={search.placeholder} maxLength={128} value={filters.input}
              onChange={(event) => filters.updateInput(event.target.value)} className="h-9 pl-8 text-sm" />
          </div>
        </Field>}
        {additionalFilters}
        <div className="ml-auto flex flex-wrap gap-2">
          {hasFilters && <Button variant="ghost" className="h-9" onClick={clear}>Clear filters</Button>}
          <Button variant="outline" className="h-9" onClick={refresh} disabled={!refresh || refreshing || pending}>
            <RefreshCw className={refreshing ? "motion-safe:animate-spin" : undefined} aria-hidden="true" />
            Refresh
          </Button>
        </div>
      </div>

      {pending && (
        <div role="status" aria-label={`Loading ${caption.toLowerCase()}`} className="space-y-3 px-4 py-5">
          <span className="sr-only">Loading {caption.toLowerCase()}…</span>
          {Array.from({ length: 4 }, (_, index) => <Skeleton key={index} className="h-9 w-full" />)}
        </div>
      )}
      {!pending && !!error && <div className="px-4 py-4"><ErrorState title={unusable ? "Access denied" : "Could not load records"}
        description={unusable ? "Your current account cannot access these records."
          : "Try refreshing. Any rows still shown are from the last successful request."} /></div>}
      {showEmpty && (
        <div className="px-4 py-5">
          <EmptyState title={hasFilters ? "No matching records" : page > 1 ? "No records on this page" : `No ${caption.toLowerCase()} yet`}
            description={hasFilters ? "Change or clear the filters to see more results." : emptyDescription}>
            {page > 1 && <Button variant="outline" onClick={() => filters.setPage(1)}>Go to first page</Button>}
          </EmptyState>
        </div>
      )}
      {showTable && (
          <Table className={`text-sm [&_td]:h-12 [&_td]:px-3 [&_th]:px-3 ${minimumWidth}`} aria-label={caption}
            containerProps={{ className: "min-w-0 focus-visible:outline focus-visible:outline-ring",
              tabIndex: 0, role: "region", "aria-label": `${caption} table scroll area` }}>
            <TableHeader className="bg-muted/50">
              {table.getHeaderGroups().map((group) => <TableRow key={group.id}>
                {group.headers.map((column) => {
                  const id = column.column.id
                  const canSort = sortable.includes(id)
                  const Icon = id === sort ? direction === "asc" ? ArrowUp : ArrowDown : ArrowUpDown
                  return <TableHead key={column.id} scope="col" className={alignEnd.includes(id) ? "text-right" : undefined} aria-sort={id === sort ?
                    direction === "asc" ? "ascending" : "descending" : undefined}>
                    {canSort ? <Button variant="ghost" size="sm" className="h-8 px-0 text-xs hover:bg-transparent"
                      onClick={() => filters.setSort(id)} aria-label={`Sort by ${id}`}>
                      <table.FlexRender header={column} /><Icon aria-hidden="true" />
                    </Button> : <table.FlexRender header={column} />}
                  </TableHead>
                })}
              </TableRow>)}
            </TableHeader>
            <TableBody>
              {table.getRowModel().rows.map((row) => <TableRow key={row.id}>
                {row.getAllCells().map((cell) => <TableCell key={cell.id} className={alignEnd.includes(cell.column.id) ? "text-right" : undefined}>
                  <table.FlexRender cell={cell} />
                </TableCell>)}
              </TableRow>)}
            </TableBody>
          </Table>
      )}
      {showTable && result && (
        <div className="flex flex-wrap items-center justify-between gap-3 border-t px-4 py-3">
          <span role="status" className="text-xs text-muted-foreground tabular-nums">
            {refreshing ? "Refreshing records…" : `${first}–${last} of ${result.totalCount} records`}
          </span>
          <Pagination aria-label={`${caption} pages`} className="mx-0 w-auto">
            <PaginationContent>
              <PaginationItem><Button size="sm" variant="outline" onClick={() => table.previousPage()}
                disabled={page <= 1} aria-label="Previous page"><ChevronLeft aria-hidden="true" /></Button></PaginationItem>
              <PaginationItem><span className="px-2 text-xs tabular-nums">Page {page} of {maxPage}</span></PaginationItem>
              <PaginationItem><Button size="sm" variant="outline" onClick={() => table.nextPage()}
                disabled={page >= maxPage} aria-label="Next page"><ChevronRight aria-hidden="true" /></Button></PaginationItem>
            </PaginationContent>
          </Pagination>
        </div>
      )}
    </Card>
  )
}
