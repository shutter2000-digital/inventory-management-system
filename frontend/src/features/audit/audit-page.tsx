import { useState, type FormEvent } from "react"
import { useQuery } from "@tanstack/react-query"
import { TextField } from "@/components/inventory/field-control"
import { InventoryTable, type InventoryColumn } from "@/components/inventory/list-table"
import { Timestamp } from "@/components/inventory/read-feedback"
import { usePagedList } from "@/components/inventory/use-list-filters"
import { PageHeader } from "@/components/shared/page-header"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { useVerifiedStaff } from "@/lib/auth/use-session"
import { auditQuery, type AuditEvent, type AuditKind } from "./api"
import { AuditDetail, actorName } from "./audit-detail"
import { filterKeys, readFilters, toApiFilters, validateFilters, type FilterKey, type FilterValues } from "./filters"

const sortKeys = ["recordedAt"] as const
const cleared = Object.fromEntries([...filterKeys, "event"].map((key) => [key, undefined]))
const copy = {
  business: {
    title: "Business audit",
    description: "Review recorded inventory and job decisions. Records are read-only and sensitive values are withheld.",
    empty: "Business events appear when staff commit inventory or job operations.",
  },
  security: {
    title: "Security audit",
    description: "Review sign-in, session, access denial and account authorization events. Records are read-only and sensitive values are withheld.",
    empty: "Security events appear when staff sign in, are denied access or have account access changed.",
  },
} as const

const columns: InventoryColumn<AuditEvent>[] = [
  { id: "recordedAt", header: "Recorded", cell: ({ row }) => <Timestamp value={row.original.recordedAt} /> },
  { id: "action", header: "Action", cell: ({ row }) => <code className="block max-w-56 min-w-32 font-mono text-xs whitespace-normal wrap-anywhere">
    {row.original.action}</code> },
  { id: "target", header: "Target", cell: ({ row }) => <div className="max-w-56 min-w-28 whitespace-normal">
    <p>{row.original.targetType}</p>
    {row.original.targetId && <p className="font-mono text-xs wrap-anywhere text-muted-foreground">{row.original.targetId}</p>}
  </div> },
  { id: "actor", header: "Actor", cell: ({ row }) => <div className="min-w-28 whitespace-normal">
    <p>{actorName(row.original)}</p>
    {row.original.actor && "username" in row.original.actor
      && <p className="text-xs text-muted-foreground">{row.original.actor.username}</p>}
  </div> },
  { id: "withheld", header: "Withheld", cell: ({ row }) => row.original.redactions.length
    ? <Badge variant="outline">{row.original.redactions.length} withheld</Badge>
    : <span className="text-muted-foreground">None</span> },
]

export function BusinessAuditPage() {
  return <AuditPage kind="business" />
}

export function SecurityAuditPage() {
  return <AuditPage kind="security" />
}

function AuditPage({ kind }: { kind: AuditKind }) {
  const { scope } = useVerifiedStaff()
  const list = usePagedList(sortKeys, "desc")
  const applied = readFilters(list.params)
  const filters = toApiFilters(applied)
  const invalid = !filters
  const { page, pageSize, sort, direction } = list.query
  const result = useQuery({
    ...auditQuery(scope, kind, { page, pageSize, sort, direction, ...filters }),
    enabled: !invalid,
  })
  const selected = list.params.get("event")
  const items: AuditEvent[] = result.data?.items ?? []
  const event = selected ? items.find((item) => item.id === selected) : undefined
  const text = copy[kind]
  const view: InventoryColumn<AuditEvent> = {
    id: "details", header: "Details", cell: ({ row }) => <Button variant="link" size="sm" className="h-auto px-0"
      onClick={() => list.write({ event: row.original.id })}
      aria-label={`View ${row.original.action} event details`}>View</Button>,
  }

  function apply(values: FilterValues) {
    list.write({ ...Object.fromEntries(filterKeys.map((key) => [key, values[key] || undefined])), page: undefined, event: undefined })
  }

  return <>
    <PageHeader title={text.title} description={text.description} />
    <InventoryTable caption={`${text.title} events`} columns={[...columns, view]} rowKey={(row) => row.id}
      minimumWidth="min-w-200" result={invalid ? undefined : result.data} loading={!invalid && result.isPending}
      refreshing={result.isFetching} error={invalid ? undefined : result.error} filters={list} sortable={sortKeys}
      search={false} refresh={invalid ? undefined : () => void result.refetch()}
      filtered={filterKeys.some((key) => applied[key])} clearFilters={() => list.write({ ...cleared, page: undefined })}
      additionalFilters={<AuditFilterForm key={filterKeys.map((key) => applied[key]).join("|")} kind={kind} applied={applied} onApply={apply} />}
      emptyDescription={invalid ? "Correct the highlighted filters." : text.empty} />
    <AuditDetail event={event} missing={!!selected && !event && !!result.data} onClose={() => list.write({ event: undefined })}
      onFilter={(key, item) => apply(key === "actor"
        ? { ...applied, actor: item.actor?.id ?? "" }
        : { ...applied, targetType: item.targetType, targetId: item.targetId ?? "" })} />
  </>
}

const labels: Record<FilterKey, string> = {
  action: "Action", actor: "Actor account ID", targetType: "Target type", targetId: "Target ID",
  from: "From date (UTC)", to: "To date (UTC)",
}

function AuditFilterForm({ kind, applied, onApply }: { kind: AuditKind; applied: FilterValues; onApply: (values: FilterValues) => void }) {
  const [values, setValues] = useState(applied)
  const [errors, setErrors] = useState(() => validateFilters(applied))

  function submit(event: FormEvent) {
    event.preventDefault()
    const trimmed = Object.fromEntries(filterKeys.map((key) => [key, values[key].trim()])) as FilterValues
    const found = validateFilters(trimmed)
    setErrors(found)
    if (!Object.keys(found).length) onApply(trimmed)
  }

  return <form onSubmit={submit} noValidate aria-label="Audit filters" className="flex w-full flex-wrap items-start gap-3">
    {filterKeys.map((key) => <div key={key} className={key === "from" || key === "to" ? "w-full sm:w-40" : "w-full sm:w-52"}>
      <TextField id={`${kind}-audit-${key}`} label={labels[key]} value={values[key]} error={errors[key]}
        type={key === "from" || key === "to" ? "date" : "text"} maxLength={key === "actor" ? 36 : 128}
        placeholder={key === "action" ? kind === "business" ? "PostStockReceipt" : "auth.signIn.succeeded" : undefined}
        autoComplete="off" spellCheck={false}
        onChange={(change) => setValues((current) => ({ ...current, [key]: change.target.value }))} />
    </div>)}
    <Button type="submit" className="h-9 w-full sm:w-auto sm:self-end">Apply filters</Button>
  </form>
}
