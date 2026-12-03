import { useState, type ReactNode } from "react"
import { Brand } from "@/components/shared/brand"
import { Card, CardContent } from "@/components/ui/card"
import warehouse from "./assets/warehouse.jpg"

export function AuthLayout({ children }: { children: ReactNode }) {
  const [imageUnavailable, setImageUnavailable] = useState(false)

  return (
    <main className="grid min-h-dvh place-items-center bg-muted px-4 py-8 sm:px-6">
      <div className="flex w-full max-w-sm flex-col gap-5 md:max-w-3xl">
        <Brand />
        <Card className="overflow-hidden p-0">
          <CardContent className="grid p-0 md:grid-cols-2">
            {children}
            <div className="relative hidden bg-secondary md:block" aria-hidden="true">
              {!imageUnavailable && (
                <picture>
                  <source media="(min-width: 768px)" srcSet={warehouse} />
                  <img
                    alt=""
                    width={800}
                    height={1067}
                    decoding="async"
                    className="absolute inset-0 size-full object-cover"
                    onError={() => setImageUnavailable(true)}
                  />
                </picture>
              )}
            </div>
          </CardContent>
        </Card>
      </div>
    </main>
  )
}

export function AuthHeading({ title, description }: { title: string; description: string }) {
  return (
    <div className="flex flex-col items-center gap-2 text-center">
      <h1 className="text-2xl font-bold tracking-tight">{title}</h1>
      <p className="text-sm text-balance text-muted-foreground">{description}</p>
    </div>
  )
}
