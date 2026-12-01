import type { ReactNode } from "react"
import { CircleAlert } from "lucide-react"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Skeleton } from "@/components/ui/skeleton"

type StateProps = { title: string; description: string }

export function LoadingState({ label }: { label: string }) {
  return (
    <div role="status" className="flex items-center gap-3">
      <Skeleton aria-hidden="true" className="size-4" />
      <span className="text-sm text-muted-foreground">{label}</span>
    </div>
  )
}

export function ErrorState({ title, description }: StateProps) {
  return (
    <Alert variant="destructive">
      <CircleAlert aria-hidden="true" />
      <AlertTitle>{title}</AlertTitle>
      <AlertDescription>{description}</AlertDescription>
    </Alert>
  )
}

export function EmptyState({ title, description, children }: StateProps & { children?: ReactNode }) {
  return (
    <section className="space-y-4 rounded-lg border bg-card p-6">
      <h1 className="text-2xl font-semibold tracking-tight">{title}</h1>
      <p className="text-sm text-muted-foreground">{description}</p>
      {children}
    </section>
  )
}
