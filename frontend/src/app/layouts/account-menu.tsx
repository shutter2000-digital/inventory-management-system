import { ChevronDown, KeyRound, LogOut, UserRound } from "lucide-react"
import { Link } from "react-router"
import { Avatar, AvatarFallback } from "@/components/ui/avatar"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuLabel, DropdownMenuSeparator, DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import type { SessionDto } from "@/lib/api/generated/types.gen"
import { roleLabels } from "@/lib/auth/permissions"

export function initials(displayName: string, username: string) {
  const words = (displayName.trim() || username).split(/\s+/u)
  return words.slice(0, 2).map((word) => Array.from(word)[0] ?? "").join("").toLocaleUpperCase().slice(0, 3)
}

export function AccountMenu({ account, pending, signOut }: {
  account: SessionDto; pending: boolean; signOut: () => void
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button type="button" variant="ghost" className="h-10 max-w-48 gap-2 px-2"
          aria-label="Account menu" aria-busy={pending} disabled={pending}>
          <Avatar size="sm" aria-hidden="true"><AvatarFallback>{initials(account.displayName, account.username)}</AvatarFallback></Avatar>
          <span className="hidden truncate text-sm sm:block">{account.displayName}</span>
          <ChevronDown className="size-3 text-muted-foreground" aria-hidden="true" />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-60">
        <DropdownMenuLabel className="space-y-1 p-2">
          <p className="break-words font-semibold">{account.displayName}</p>
          <p className="break-all text-xs text-muted-foreground">{account.username}</p>
          <p className="text-xs text-muted-foreground">{account.roles.map((role) => roleLabels[role]).join(" · ")}</p>
        </DropdownMenuLabel>
        <DropdownMenuSeparator />
        <DropdownMenuItem asChild><Link to="/app/account"><UserRound aria-hidden="true" />Account summary</Link></DropdownMenuItem>
        <DropdownMenuItem asChild><Link to="/app/change-password"><KeyRound aria-hidden="true" />Change password</Link></DropdownMenuItem>
        <DropdownMenuSeparator />
        <DropdownMenuItem onSelect={signOut}><LogOut aria-hidden="true" />Sign out</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
