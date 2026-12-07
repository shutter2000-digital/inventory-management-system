import { useVerifiedStaff } from "@/lib/auth/use-session"

export function StaffReference({ id }: { id: string }) {
  const { account } = useVerifiedStaff()
  return <span>{id === account.userId ? `${account.displayName} (you)` : "Staff member"}</span>
}
