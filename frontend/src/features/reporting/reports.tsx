import { useQuery, type UseQueryResult } from "@tanstack/react-query"
import { useId, type ReactNode } from "react"
import { Link, useSearchParams } from "react-router"
import { z } from "zod"
import { FieldControl, TextField } from "@/components/inventory/field-control"
import { InventoryTable, ListFilter, type InventoryColumn } from "@/components/inventory/list-table"
import { RecordLink } from "@/components/inventory/record-links"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"
import { OptionPicker } from "@/features/catalogue/option-picker"
import { JobPicker } from "@/features/jobs/job-picker"
import { AdjustmentStatus, MaterialLabel, useMaterialIdentity } from "@/features/reconciliation/evidence"
import { MovementKind, movementLabels, SignedQuantity } from "@/features/stock/movement-values"
import type { AdjustmentDto, JobUsageDto, ReportBalanceRow, StockCountDto, StockMovementDto } from "@/lib/api/generated/types.gen"
import { zReportJobUsageResponse, zReportStockBalancesResponse, zReportStockCountsResponse,
  zReportStockDiscrepanciesResponse, zReportStockMovementsResponse } from "@/lib/api/generated/zod.gen"
import { hasPermission, hasStandardMaterialScope, meetsRequirement, permissions as p } from "@/lib/auth/permissions"
import { reportingAccess, type ReportView } from "@/lib/auth/reporting-access"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { balancePath, movementPath } from "@/lib/navigation/inventory-paths"
import { jobPath } from "@/lib/navigation/job-paths"
import { adjustmentPath, countPath } from "@/lib/navigation/reconciliation-paths"
import { reportQuery } from "./api"
import { BalanceStatus, ColomboTime, Quantity } from "./values"

const tabs = [
  ["balances", "Current stock"], ["movements", "Stock movements"], ["jobs", "Job usage and shortages"],
  ["counts", "Physical counts"], ["adjustments", "Adjustments"],
] as const satisfies readonly (readonly [ReportView, string])[]

export function ReportsPage() {
  const { account } = useVerifiedStaff()
  const [params] = useSearchParams()
  const permitted = tabs.filter(([key]) => meetsRequirement(account, reportingAccess[key]))
  const requested = params.get("view")
  const view = requested ?? permitted[0]?.[0]
  const current = tabs.find(([key]) => key === view)
  const allowed = permitted.some(([key]) => key === view)
  return <>
    <PageHeader title="Inventory reports" description="Review current stock and recorded activity. Historical as-of balances are unavailable." />
    <nav aria-label="Report views" className="flex flex-wrap gap-2 print:hidden">
      {permitted.map(([key, label]) => <Link key={key} to={key === "balances" ? "/app/reports" : "/app/reports?view=" + key}
        aria-current={view === key ? "page" : undefined}
        className="border px-3 py-2 text-sm hover:bg-muted aria-[current=page]:border-primary aria-[current=page]:bg-muted aria-[current=page]:font-semibold">
        {label}
      </Link>)}
    </nav>
    {!current ? <ErrorState title="Report unavailable" description="Choose a report from the list." /> :
      !allowed ? <ErrorState title="Access denied" description="Your current account cannot access this report." /> :
        view === "balances" ? <BalancesReport /> : view === "movements" ? <MovementsReport /> :
          view === "jobs" ? <JobsReport /> : view === "counts" ? <CountsReport /> : <AdjustmentsReport />}
  </>
}

type Filters = Pick<ReturnType<typeof usePagedList>,
  "params" | "query" | "setFilter" | "clear" | "input" | "waiting" | "filtered" | "updateInput" | "setPage" | "setSort">
type Page<Row> = { items: Row[]; page: number; totalCount: number }

function ReportTable<Row extends object>({ title, columns, id, result, filters, controls, valid = true,
  search = false, sortable = [], clearKeys = [], filtered = false, alignEnd = [],
}: {
  title: string; columns: InventoryColumn<Row>[]; id: (row: Row) => string; result: UseQueryResult<Page<Row>>
  filters: Filters; controls?: ReactNode; valid?: boolean; search?: false | { label: string; placeholder?: string }
  sortable?: readonly string[]; clearKeys?: readonly string[]; filtered?: boolean; alignEnd?: readonly string[]
}) {
  const clear = () => filters.clear(Object.fromEntries(clearKeys.map((key) => [key, undefined])))
  return <>
    {controls && <Card className="print:hidden"><CardContent className="flex flex-wrap items-end gap-3">
      {controls}
      {!valid && <Button variant="outline" onClick={clear}>Clear filters</Button>}
    </CardContent></Card>}
    {valid && <InventoryTable caption={title} columns={columns} rowKey={id} filters={filters}
      result={result.data} loading={result.isPending} refreshing={result.isFetching} error={result.error}
      refresh={() => void result.refetch()} search={search} sortable={sortable}
      filtered={filtered || filters.filtered} alignEnd={alignEnd} clearFilters={clear}
      emptyDescription="There are no records in this report." />}
  </>
}

function DateFilters({ filters, dates }: { filters: Filters; dates: ReturnType<typeof readDates> }) {
  const id = useId()
  return <>
    <TextField id={id + "-from"} label="From date (Colombo)" type="date" value={dates.fromText}
      error={dates.fromError} onChange={(e) => filters.setFilter("from", e.target.value)} />
    <TextField id={id + "-to"} label="To date (Colombo)" type="date" value={dates.toText}
      error={dates.toError} onChange={(e) => filters.setFilter("to", e.target.value)} />
  </>
}

function readDates(params: URLSearchParams) {
  const fromText = params.get("from") ?? ""
  const toText = params.get("to") ?? ""
  const from = z.iso.date().safeParse(fromText).data
  const to = z.iso.date().safeParse(toText).data
  const fromError = fromText && !from ? "Enter a valid date." : undefined
  const toError = toText && !to ? "Enter a valid date." : from && to && from > to ? "Use a date on or after the from date." : undefined
  return { fromText, toText, from, to, fromError, toError, valid: !fromError && !toError }
}

function MaterialFilter({ value, set }: { value?: string; set: (value: string) => void }) {
  const { account } = useVerifiedStaff()
  const id = useId()
  const material = useMaterialIdentity(value)
  if (!hasStandardMaterialScope(account)) return null
  return <div className="w-full min-w-0 sm:w-52">
    <FieldControl label="Material" id={id}>
      <OptionPicker kind="materials" id={id} label="Filter by material" value={value ?? ""}
        selectedLabel={material ? material.code + " · " + material.name : value ? "Selected material" : undefined}
        includeArchived allowClear="All materials" onSelect={(item) => set(item?.id ?? "")} />
    </FieldControl>
  </div>
}

const balanceSort = ["name", "code", "available"] as const
const balanceValues = [["onHand", "On hand"], ["reserved", "Reserved"], ["available", "Available"], ["lowStockThreshold", "Threshold"]] as const
const balanceColumns: InventoryColumn<ReportBalanceRow>[] = [
  { accessorKey: "code", header: "Code", cell: ({ row }) => <RecordLink to={balancePath(row.original.materialId)}>{row.original.code}</RecordLink> },
  { accessorKey: "name", header: "Material" },
  ...balanceValues.map(([key, header]): InventoryColumn<ReportBalanceRow> => ({
    accessorKey: key, header, cell: ({ row }) => key === "lowStockThreshold" && row.original[key] === null ? "Not configured" :
      <Quantity value={row.original[key]} unit={row.original.unit.symbol} />,
  })),
  { id: "stockStatus", header: "Status", cell: ({ row }) => <BalanceStatus status={row.original.lowStockStatus} active={row.original.active} /> },
]
const lowStatuses = z.enum(["low", "normal", "unconfigured", "uninitialized"])
const lowChoices = [["all", "All stock levels"], ["low", "Low stock"], ["normal", "Above threshold"],
  ["unconfigured", "No threshold"], ["uninitialized", "Pending opening"]] as const

function BalancesReport() {
  const { scope } = useVerifiedStaff()
  const filters = usePagedList(balanceSort)
  const lowStock = lowStatuses.safeParse(filters.params.get("lowStock")).data
  const lifecycle = filters.params.get("active")
  const active = lifecycle === "true" ? true : lifecycle === "false" ? false : undefined
  const query = useQuery(reportQuery(scope, "/api/v1/reports/stock-balances", zReportStockBalancesResponse, { ...filters.query, lowStock, active }))
  const report = query.isSuccess && !filters.waiting ? query.data : undefined
  return <>
    <p className="text-sm text-muted-foreground">Current balance{report && <> · <ColomboTime value={report.asOf} /></>}. Pending opening quantities are unavailable.</p>
    <ReportTable title="Current stock balances" columns={balanceColumns} id={(row) => row.materialId} result={query} filters={filters}
      search={{ label: "Search materials", placeholder: "Name or code" }} sortable={balanceSort}
      filtered={!!lowStock || active !== undefined} clearKeys={["lowStock", "active"]} alignEnd={balanceValues.map(([key]) => key)}
      controls={<>
        <ListFilter label="Material status" value={active === undefined ? "all" : String(active)}
          choices={[["all", "All statuses"], ["true", "Active"], ["false", "Archived"]]}
          onChange={(value) => filters.setFilter("active", value)} />
        <ListFilter label="Stock level" value={lowStock ?? "all"} choices={lowChoices} onChange={(value) => filters.setFilter("lowStock", value)} />
      </>} />
    {report && report.unitTotals.length > 0 && <Card className="min-w-0">
      <CardHeader>
        <h2 className="text-base font-semibold">Totals by unit</h2>
        <p className="text-sm text-muted-foreground">All matching materials with verified opening, across all pages.</p>
      </CardHeader>
      <CardContent><Table aria-label="Totals by unit" containerProps={{ tabIndex: 0, role: "region", "aria-label": "Unit totals scroll area" }}>
        <TableHeader><TableRow><TableHead scope="col">Unit</TableHead>
          {balanceValues.slice(0, 3).map(([key, label]) => <TableHead scope="col" key={key} className="text-right">{label}</TableHead>)}
        </TableRow></TableHeader>
        <TableBody>{report.unitTotals.map((row) => <TableRow key={row.baseUnitId}>
          <TableHead scope="row">{row.unit}{report.unitTotals.some((other) => other.unit === row.unit && other.baseUnitId !== row.baseUnitId)
            && <span className="ml-1 text-muted-foreground">({row.baseUnitId.slice(0, 8)})</span>}</TableHead>
          {[row.onHand, row.reserved, row.available].map((value, index) => <TableCell className="text-right tabular-nums" key={index}>{value}</TableCell>)}
        </TableRow>)}</TableBody>
      </Table></CardContent>
    </Card>}
  </>
}

const movementKinds = z.enum(["opening", "receipt", "issue", "in_stock_waste", "reusable_return", "adjustment"])
const movementChoices = [["all", "All movement types"], ...Object.entries(movementLabels)] as const
const movementColumns: InventoryColumn<StockMovementDto>[] = [
  { accessorKey: "effectiveDate", header: "Effective date", cell: ({ row }) => <RecordLink to={movementPath(row.original.id)}>{row.original.effectiveDate}</RecordLink> },
  { accessorKey: "materialCode", header: "Material", cell: ({ row }) => row.original.materialCode + " · " + row.original.materialName },
  { accessorKey: "kind", header: "Movement", cell: ({ row }) => <MovementKind kind={row.original.kind} /> },
  { accessorKey: "quantityDelta", header: "Change", cell: ({ row }) => <SignedQuantity value={row.original.quantityDelta} unit={row.original.unit} /> },
  { accessorKey: "recordedAt", header: "Recorded", cell: ({ row }) => <ColomboTime value={row.original.recordedAt} /> },
]

function MovementsReport() {
  const { scope, account } = useVerifiedStaff()
  const filters = usePagedList(["effectiveDate"], "desc")
  const dates = readDates(filters.params)
  const type = movementKinds.safeParse(filters.params.get("type")).data
  const materialId = z.uuid().safeParse(filters.params.get("materialId")).data
  const supplierScope = hasPermission(account, p.suppliersRead)
  const query = useQuery({ ...reportQuery(scope, "/api/v1/reports/movements", zReportStockMovementsResponse,
    { ...filters.query, search: supplierScope ? filters.query.search : undefined, type, materialId, from: dates.from, to: dates.to }),
    enabled: dates.valid })
  return <>
    <p className="text-sm text-muted-foreground">Recorded activity by inclusive Colombo effective date. This range does not show a historical stock balance.</p>
    <ReportTable title="Movement report" columns={movementColumns} id={(row) => row.id} result={query} filters={filters}
      valid={dates.valid} search={supplierScope ? { label: "Search delivery reference" } : false} sortable={["effectiveDate"]}
      alignEnd={["quantityDelta"]} filtered={!!(dates.from || dates.to || type || materialId)} clearKeys={["type", "materialId", "from", "to"]}
      controls={<>
        <ListFilter label="Movement type" value={type ?? "all"} choices={movementChoices} onChange={(value) => filters.setFilter("type", value)} />
        <MaterialFilter value={materialId} set={(value) => filters.setFilter("materialId", value)} />
        <DateFilters filters={filters} dates={dates} />
      </>} />
  </>
}

const usageValues = [["originalApproved", "Original approved"], ["currentApproved", "Current approved"],
  ["grossIssued", "Gross issued"], ["reusableReturned", "Reusable returns"], ["netIssued", "Net issued"],
  ["reserved", "Reserved"], ["shortage", "Active shortage"]] as const
const jobColumns: InventoryColumn<JobUsageDto>[] = [
  { accessorKey: "jobId", header: "Job", cell: ({ row }) => <RecordLink to={jobPath(row.original.jobId)}>Job {row.original.jobId.slice(0, 8)}</RecordLink> },
  { accessorKey: "jobStatus", header: "Status", cell: ({ row }) => <span className="capitalize">{row.original.jobStatus}</span> },
  { accessorKey: "materialCode", header: "Material code" },
  ...usageValues.map(([key, header]): InventoryColumn<JobUsageDto> => ({
    accessorKey: key, header, cell: ({ row }) => key === "shortage" && row.original.jobStatus !== "active" ? "Not applicable" :
      <Quantity value={row.original[key]} unit={row.original.unit} />,
  })),
]

function JobsReport() {
  const { scope } = useVerifiedStaff()
  const filters = usePagedList(["jobId"])
  const jobId = z.uuid().safeParse(filters.params.get("jobId")).data
  const materialId = z.uuid().safeParse(filters.params.get("materialId")).data
  const shortagesOnly = filters.params.get("shortagesOnly") === "true"
  const { page, pageSize } = filters.query
  const query = useQuery(reportQuery(scope, "/api/v1/reports/job-usage", zReportJobUsageResponse, { page, pageSize, jobId, materialId, shortagesOnly }))
  return <>
    <p className="text-sm text-muted-foreground">Current approved job requirements and committed usage. Shortage is approved demand not covered by net issues or reservations on active jobs.</p>
    <ReportTable title="Job material usage" columns={jobColumns} id={(row) => row.jobId + row.materialId} result={query} filters={filters}
      alignEnd={usageValues.map(([key]) => key)} filtered={!!(jobId || materialId || shortagesOnly)}
      clearKeys={["jobId", "materialId", "shortagesOnly"]} controls={<>
        <div className="w-full sm:w-56"><JobPicker label="Filter by job" value={jobId ?? ""} selectedLabel={jobId ? "Job " + jobId.slice(0, 8) : undefined}
          allowClear onSelect={(job) => filters.setFilter("jobId", job?.id ?? "")} /></div>
        <MaterialFilter value={materialId} set={(value) => filters.setFilter("materialId", value)} />
        <ListFilter label="Demand coverage" value={shortagesOnly ? "true" : "all"} choices={[["all", "All job materials"], ["true", "Active shortages only"]]}
          onChange={(value) => filters.setFilter("shortagesOnly", value)} />
      </>} />
  </>
}

const countColumns: InventoryColumn<StockCountDto>[] = [
  { id: "material", header: "Material", cell: ({ row }) => <RecordLink to={countPath(row.original.id)}><MaterialLabel {...row.original} /></RecordLink> },
  { accessorKey: "expectedOnHand", header: "Expected on hand" },
  { accessorKey: "observedQuantity", header: "Observed" },
  { accessorKey: "difference", header: "Difference" },
  { accessorKey: "recordedAt", header: "Recorded", cell: ({ row }) => <ColomboTime value={row.original.recordedAt} /> },
]
const adjustmentColumns: InventoryColumn<AdjustmentDto>[] = [
  { id: "material", header: "Material", cell: ({ row }) => <RecordLink to={adjustmentPath(row.original.id)}><MaterialLabel {...row.original} /></RecordLink> },
  { accessorKey: "expectedOnHand", header: "Expected on hand" },
  { accessorKey: "observedQuantity", header: "Observed" },
  { accessorKey: "quantityDelta", header: "Adjustment" },
  { accessorKey: "status", header: "Decision status", cell: ({ row }) => <AdjustmentStatus status={row.original.status} /> },
  { accessorKey: "requestedAt", header: "Requested", cell: ({ row }) => <ColomboTime value={row.original.requestedAt} /> },
  { accessorKey: "decidedAt", header: "Decided", cell: ({ row }) => row.original.decidedAt ? <ColomboTime value={row.original.decidedAt} /> : "Pending" },
]

function useReconciliationFilters(sort: "recordedAt" | "requestedAt") {
  const filters = usePagedList([sort], "desc")
  const dates = readDates(filters.params)
  const materialId = z.uuid().safeParse(filters.params.get("materialId")).data
  const { page, pageSize, direction } = filters.query
  const params = { page, pageSize, sort, direction, materialId, from: dates.from, to: dates.to }
  return { filters, dates, params, filtered: !!(materialId || dates.from || dates.to),
    controls: <><MaterialFilter value={materialId} set={(value) => filters.setFilter("materialId", value)} /><DateFilters filters={filters} dates={dates} /></> }
}

function CountsReport() {
  const { scope } = useVerifiedStaff()
  const list = useReconciliationFilters("recordedAt")
  const query = useQuery({ ...reportQuery(scope, "/api/v1/reports/discrepancies/counts", zReportStockCountsResponse, list.params), enabled: list.dates.valid })
  return <>
    <p className="text-sm text-muted-foreground">Count evidence by Colombo recording date. A count observation does not change stock.</p>
    <ReportTable title="Physical count discrepancies" columns={countColumns} id={(row) => row.id} result={query}
      filters={list.filters} controls={list.controls} valid={list.dates.valid} filtered={list.filtered} sortable={["recordedAt"]}
      clearKeys={["materialId", "from", "to"]} alignEnd={["expectedOnHand", "observedQuantity", "difference"]} />
  </>
}

function AdjustmentsReport() {
  const { scope } = useVerifiedStaff()
  const list = useReconciliationFilters("requestedAt")
  const status = z.enum(["pending", "posted", "rejected"]).safeParse(list.filters.params.get("status")).data
  const query = useQuery({ ...reportQuery(scope, "/api/v1/reports/discrepancies", zReportStockDiscrepanciesResponse, { ...list.params, status }), enabled: list.dates.valid })
  return <>
    <p className="text-sm text-muted-foreground">Adjustment requests by Colombo request date. Only approved and posted adjustments change stock.</p>
    <ReportTable title="Adjustment report" columns={adjustmentColumns} id={(row) => row.id} result={query}
      filters={list.filters} valid={list.dates.valid} filtered={list.filtered || !!status} sortable={["requestedAt"]}
      clearKeys={["materialId", "from", "to", "status"]} alignEnd={["expectedOnHand", "observedQuantity", "quantityDelta"]}
      controls={<>{list.controls}<ListFilter label="Decision status" value={status ?? "all"}
        choices={[["all", "All statuses"], ["pending", "Awaiting approval"], ["posted", "Approved and posted"], ["rejected", "Rejected"]]}
        onChange={(value) => list.filters.setFilter("status", value)} /></>} />
  </>
}
