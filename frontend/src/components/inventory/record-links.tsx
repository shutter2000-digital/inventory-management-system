import type { ReactNode } from "react"
import { Link } from "react-router"
import { Ellipsis, Plus } from "lucide-react"
import { Button } from "@/components/ui/button"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"

export function AddRecord({ to, children }: { to: string; children: ReactNode }) {
  return <Button asChild><Link to={to}><Plus aria-hidden="true" />{children}</Link></Button>
}

export function RecordLink({ to, children }: { to: string; children: ReactNode }) {
  return <Button asChild variant="link" className="h-auto min-h-7 max-w-64 justify-start whitespace-normal px-0 text-left font-medium">
    <Link to={to} className="wrap-break-word">{children}</Link>
  </Button>
}

export function RecordActions({ to, label, edit, archive }: { to: string; label: string; edit?: boolean; archive?: boolean }) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="ghost" size="icon-sm" aria-label={`Actions for ${label}`}><Ellipsis aria-hidden="true" /></Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end">
        <DropdownMenuItem asChild><Link to={to}>View details</Link></DropdownMenuItem>
        {edit && <DropdownMenuItem asChild><Link to={`${to}/edit`}>Edit</Link></DropdownMenuItem>}
        {archive && <DropdownMenuItem variant="destructive" asChild><Link to={to} state={{ archive: true }}>Archive</Link></DropdownMenuItem>}
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
