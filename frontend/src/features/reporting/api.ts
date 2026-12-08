import { queryOptions } from "@tanstack/react-query"
import type { z } from "zod"
import { apiRequest, type ApiPath } from "@/lib/api/client"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

export function reportQuery<T>(scope: IdentityScope, path: ApiPath, schema: z.ZodType<T>,
  query?: Record<string, string | number | boolean | undefined>) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "reporting", path, query),
    queryFn: ({ signal }) => apiRequest(path, schema, { query, signal: AbortSignal.any([signal, scope.signal]) }),
  })
}
