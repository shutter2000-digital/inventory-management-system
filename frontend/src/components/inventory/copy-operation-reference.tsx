import { useState } from "react"
import { Copy } from "lucide-react"
import { Button } from "@/components/ui/button"

export function CopyOperationReference({ operationId }: { operationId: string }) {
  const [message, setMessage] = useState("")
  async function copy() {
    try {
      await navigator.clipboard.writeText(operationId)
      setMessage("Operation reference copied.")
    } catch {
      setMessage("The clipboard is unavailable.")
    }
  }
  return <div className="flex min-w-0 flex-wrap items-center gap-2">
    <Button type="button" size="sm" variant="outline" onClick={() => void copy()}>
      <Copy aria-hidden="true" />Copy operation reference
    </Button>
    {message && <span role="status" className="text-xs">{message}</span>}
  </div>
}
