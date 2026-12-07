import { queryOptions } from "@tanstack/react-query"
import { apiRequest } from "@/lib/api/client"
import type { BusinessAuditEventDto, ListBusinessAuditEventsData, SecurityAuditEventDto } from "@/lib/api/generated/types.gen"
import { zListBusinessAuditEventsResponse, zListSecurityAuditEventsResponse } from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

export type AuditKind = "business" | "security"
export type AuditFilters = NonNullable<ListBusinessAuditEventsData["query"]>
export type AuditEvent = BusinessAuditEventDto | SecurityAuditEventDto
export type AuditPage = { items: AuditEvent[]; page: number; pageSize: number; totalCount: number }

// Audit pages are dropped from memory soon after they leave the screen. Protected query keys are also bound to the
// signed-in identity and removed on sign-out. The browser HTTP cache never stores the responses.
const retainedFor = 30_000

export function auditQuery(scope: IdentityScope, kind: AuditKind, query: AuditFilters) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "audit", kind, query),
    queryFn: ({ signal }): Promise<AuditPage> => kind === "business"
      ? apiRequest("/api/v1/audit/business", zListBusinessAuditEventsResponse, request(scope, signal, query))
      : apiRequest("/api/v1/audit/security", zListSecurityAuditEventsResponse, request(scope, signal, query)),
    gcTime: retainedFor,
  })
}

function request(scope: IdentityScope, signal: AbortSignal, query: AuditFilters) {
  return { query, cache: "no-store" as const, signal: AbortSignal.any([scope.signal, signal]) }
}
