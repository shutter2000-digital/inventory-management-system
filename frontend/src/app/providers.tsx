import { useState, type ReactNode } from "react"
import { MutationCache, QueryCache, QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { Toaster } from "@/components/ui/sonner"
import { TooltipProvider } from "@/components/ui/tooltip"
import { createAuthSession } from "@/lib/auth/session"
import { AuthContext } from "@/lib/auth/use-session"

function createAppState() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
    queryCache: new QueryCache({
      onError: (error, query) => auth.handleProtectedError(error, query.queryKey),
    }),
    mutationCache: new MutationCache({
      onError: (error, _variables, _result, mutation) => auth.handleProtectedError(error, mutation.options.mutationKey),
    }),
  })
  const auth = createAuthSession(queryClient)
  return { queryClient, auth }
}

export function AppProviders({ children }: { children: ReactNode }) {
  const [{ queryClient, auth }] = useState(createAppState)

  return (
    <QueryClientProvider client={queryClient}>
      <AuthContext.Provider value={auth}>
        <TooltipProvider>{children}</TooltipProvider>
      </AuthContext.Provider>
      <Toaster />
    </QueryClientProvider>
  )
}
