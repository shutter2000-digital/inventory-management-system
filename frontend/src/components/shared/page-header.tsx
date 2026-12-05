import { useEffect, useRef, type ReactNode } from "react"

export function PageHeader({ title, description, actions, scrollToHeading }: {
  title: string; description?: string; actions?: ReactNode; scrollToHeading?: boolean
}) {
  const heading = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    heading.current?.focus({ preventScroll: true })
    if (scrollToHeading) heading.current?.scrollIntoView?.({ block: "start" })
  }, [title, scrollToHeading])

  return (
    <header className="flex flex-wrap items-start justify-between gap-3">
      <div className="min-w-0 space-y-1">
        <h1 ref={heading} tabIndex={-1} className="scroll-mt-20 text-2xl font-semibold tracking-tight wrap-break-word">{title}</h1>
        {description && <p className="text-sm text-muted-foreground">{description}</p>}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-2">{actions}</div>}
    </header>
  )
}
