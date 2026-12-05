import { CircleCheck, CircleMinus, Hourglass } from "lucide-react"
import { Badge } from "@/components/ui/badge"

export function LifecycleBadge({ active }: { active: boolean }) {
  return active ? (
    <Badge variant="outline" className="border-success/30 bg-success/8 text-success">
      <CircleCheck aria-hidden="true" />Active
    </Badge>
  ) : <Badge variant="secondary"><CircleMinus aria-hidden="true" />Archived</Badge>
}

export function OpeningBadge({ established }: { established: boolean }) {
  return established ? <Badge variant="outline"><CircleCheck aria-hidden="true" />Established</Badge> : (
    <Badge variant="outline" className="border-warning/30 bg-warning/8 text-warning">
      <Hourglass aria-hidden="true" />Pending opening
    </Badge>
  )
}
