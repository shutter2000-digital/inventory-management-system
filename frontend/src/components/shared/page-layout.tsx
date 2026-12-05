import type { ReactNode } from "react"
import { cn } from "cn"

export function PageContainer({ children, className }: { children: ReactNode; className?: string }) {
  return <div className={cn("flex w-full min-w-0 flex-col gap-6 px-4 py-6 sm:px-6 lg:px-8", className)}>{children}</div>
}

export function SectionHeader({ title, description }: { title: string; description?: string }) {
  return (
    <div className="space-y-1">
      <h2 className="text-base font-semibold">{title}</h2>
      {description && <p className="text-sm text-muted-foreground">{description}</p>}
    </div>
  )
}
