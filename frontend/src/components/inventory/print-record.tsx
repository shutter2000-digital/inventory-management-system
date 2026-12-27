import { useState, type ReactNode } from "react"
import { createPortal, flushSync } from "react-dom"
import { Printer } from "lucide-react"
import { Button } from "@/components/ui/button"
import { hasPermission, meetsRequirement, permissions } from "@/lib/auth/permissions"
import { hasReportingRole, reportingAccess } from "@/lib/auth/reporting-access"
import { useVerifiedStaff } from "@/lib/auth/use-session"

// Render just the authorized snapshot during the browser print dialog. This keeps navigation,
// pending operations, private notes and unrelated forms off the paper copy.
export function PrintRecord({ title, report, children }: {
  title: string; report: "jobs" | "movements"; children: ReactNode
}) {
  const { account } = useVerifiedStaff()
  const [printedAt, setPrintedAt] = useState<Date>()
  if (!hasReportingRole(account) || !meetsRequirement(account, reportingAccess[report])
    || !hasPermission(account, permissions.reportsExport)) return null

  function print() {
    flushSync(() => setPrintedAt(new Date()))
    try { window.print() } finally { setPrintedAt(undefined) }
  }

  return <>
    <Button variant="outline" size="sm" className="print:hidden" onClick={print}>
      <Printer aria-hidden="true" />Print {title.toLowerCase()}
    </Button>
    {printedAt && createPortal(<article className="hidden text-sm text-black print:block" data-ims-print="">
      <header className="mb-4 border-b border-black pb-2">
        <p>Shutter 2000 Plus · Inventory · Internal use</p>
        <h1 className="text-2xl font-bold">{title}</h1>
        <p>Printed {printedAt.toLocaleString("en-GB", { timeZone: "Asia/Colombo" })} (Colombo)</p>
      </header>
      {children}
    </article>, document.body)}
  </>
}
