import { useState, type ComponentProps } from "react"
import { Eye, EyeOff } from "lucide-react"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

export function PasswordInput({ id, label, ...props }: ComponentProps<typeof Input> & { id: string; label: string }) {
  const [visible, setVisible] = useState(false)

  return (
    <div className="relative">
      <Input {...props} id={id} type={visible ? "text" : "password"} className="h-10 pr-11 text-base! md:text-sm!" />
      <Button
        type="button"
        variant="ghost"
        size="icon"
        className="absolute top-0 right-0 size-10"
        aria-controls={id}
        aria-label={(visible ? "Hide " : "Show ") + label.toLowerCase()}
        onClick={() => setVisible((value) => !value)}
      >
        {visible ? <EyeOff aria-hidden="true" /> : <Eye aria-hidden="true" />}
      </Button>
    </div>
  )
}
