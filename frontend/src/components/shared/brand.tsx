import { Warehouse } from "lucide-react"
import { cn } from "cn"

export const applicationName = "Inventory Management System"

export function Brand({ compact = false }: { compact?: boolean }) {
  return (
    <div className={cn("flex min-w-0 items-center gap-3", compact && "gap-2")}>
      <span className={cn("grid size-9 shrink-0 place-items-center bg-primary text-primary-foreground", compact && "size-8")}>
        <Warehouse aria-hidden="true" className="size-5" />
      </span>
      <div className={cn("min-w-0", compact && "group-data-[collapsible=icon]:sr-only")}>
        <span className="block truncate text-sm font-semibold">Shutter 2000 Plus</span>
        <span className="block truncate text-xs text-muted-foreground">{applicationName}</span>
      </div>
    </div>
  )
}
