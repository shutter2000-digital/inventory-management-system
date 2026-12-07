import type { ReactNode } from "react"
import { Timestamp } from "@/components/inventory/read-feedback"
import { Fact } from "@/features/catalogue/record-page"
import { Button } from "@/components/ui/button"
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet"
import type { AuditEvent } from "./api"
import type {
  AccountAuthorizationDto, AuditRedactionDto, BusinessAuditEventDto, SecurityAuditEventDto,
} from "@/lib/api/generated/types.gen"


const reasons: Record<AuditRedactionDto["reason"], string> = {
  sensitive: "Sensitive value withheld",
  unrecognized: "Unreviewed field withheld",
  unreadable: "Unreadable data withheld",
}

export function isSecurityEvent(event: AuditEvent): event is SecurityAuditEventDto {
  return "approvalReference" in event
}

export function actorName(event: AuditEvent) {
  return event.actor?.displayName ?? "No staff actor"
}

/** Read-only presentation of one event exactly as the API returned it, after server-side redaction. */
export function AuditDetail({ event, missing, onClose, onFilter }: {
  event?: AuditEvent
  missing: boolean
  onClose: () => void
  onFilter: (key: "actor" | "target", event: AuditEvent) => void
}) {
  const security = event && isSecurityEvent(event)
  return <Sheet open={!!event || missing} onOpenChange={(open) => { if (!open) onClose() }}>
    <SheetContent className="w-full overflow-y-auto sm:max-w-xl">
      <SheetHeader>
        <SheetTitle>{event ? event.action : "Event unavailable"}</SheetTitle>
        <SheetDescription>{event ? "Read-only audit record. History cannot be changed here."
          : "This event is not on the current page. Return to the list and choose it again."}</SheetDescription>
      </SheetHeader>
      {event && <div className="space-y-6 px-4 pb-6 text-sm">
        <dl className="grid gap-x-6 gap-y-4 sm:grid-cols-2">
          <Fact label="Recorded"><Timestamp value={event.recordedAt} /></Fact>
          <Fact label="Action"><code className="font-mono text-xs wrap-anywhere">{event.action}</code></Fact>
          <Fact label="Target type">{event.targetType}</Fact>
          <Fact label="Target ID"><span className="font-mono text-xs wrap-anywhere">{event.targetId ?? "None"}</span></Fact>
          <Fact label="Actor">{event.actor ? <>
            {event.actor.displayName}
            {"username" in event.actor && <span className="block text-xs text-muted-foreground">{event.actor.username}</span>}
          </> : "No staff actor"}</Fact>
          <Fact label="Reason">{event.reason ?? "None recorded"}</Fact>
          <Fact label="Event ID"><span className="font-mono text-xs wrap-anywhere">{event.id}</span></Fact>
          <Fact label="Correlation ID"><span className="font-mono text-xs wrap-anywhere">{event.correlationId ?? "None"}</span></Fact>
        </dl>
        <div className="flex flex-wrap gap-2">
          {event.actor && <Button variant="outline" size="sm" onClick={() => onFilter("actor", event)}>Show this actor's events</Button>}
          {event.targetId && <Button variant="outline" size="sm" onClick={() => onFilter("target", event)}>Show this target's events</Button>}
        </div>
        {security ? <SecurityChange event={event} /> : <BusinessChange event={event as BusinessAuditEventDto} />}
        <Redactions items={event.redactions} />
      </div>}
    </SheetContent>
  </Sheet>
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return <section className="space-y-2"><h3 className="text-sm font-semibold">{title}</h3>{children}</section>
}

function BusinessChange({ event }: { event: BusinessAuditEventDto }) {
  return <>
    <Section title="Before"><Snapshot value={event.before} /></Section>
    <Section title="After"><Snapshot value={event.after} /></Section>
    <Section title="Related records">
      {event.relatedReferences.length ? <ul className="space-y-1">
        {event.relatedReferences.map((item) => <li key={`${item.type}:${item.id}`} className="flex flex-wrap gap-x-2">
          <span>{item.type}</span><span className="font-mono text-xs wrap-anywhere text-muted-foreground">{item.id}</span>
        </li>)}
      </ul> : <p className="text-muted-foreground">None recorded</p>}
    </Section>
  </>
}

function Snapshot({ value }: { value: unknown }) {
  if (value === null || value === undefined) return <p className="text-muted-foreground">Not recorded</p>
  return <pre tabIndex={0} aria-label="Recorded values" className="max-h-72 overflow-auto rounded-md border bg-muted/40 p-3 font-mono text-xs
    whitespace-pre-wrap wrap-anywhere focus-visible:outline focus-visible:outline-ring">{JSON.stringify(value, null, 2)}</pre>
}

function SecurityChange({ event }: { event: SecurityAuditEventDto }) {
  return <>
    <Section title="Account access before"><Account value={event.before} /></Section>
    <Section title="Account access after"><Account value={event.after} /></Section>
    <Section title="Approval reference"><p>{event.approvalReference ?? "None recorded"}</p></Section>
  </>
}

function Account({ value }: { value: AccountAuthorizationDto | null }) {
  if (!value) return <p className="text-muted-foreground">Not recorded</p>
  return <dl className="grid gap-x-6 gap-y-2 sm:grid-cols-2">
    <Fact label="Account status">{value.isActive ? "Active" : "Inactive"}</Fact>
    <Fact label="Roles">{value.roleCodes.length ? value.roleCodes.join(", ") : "No roles"}</Fact>
  </dl>
}

function Redactions({ items }: { items: AuditRedactionDto[] }) {
  return <Section title="Withheld values">
    {items.length ? <>
      <p className="text-muted-foreground">These values are kept in the audit record but are not shown to any reader.</p>
      <ul className="space-y-1">
        {items.map((item, index) => <li key={`${index}:${item.path}`} className="flex flex-wrap gap-x-2">
          <span className="font-mono text-xs wrap-anywhere">{item.path}</span>
          <span className="text-muted-foreground">{reasons[item.reason]}</span>
        </li>)}
      </ul>
    </> : <p className="text-muted-foreground">Nothing was withheld from this event.</p>}
  </Section>
}
