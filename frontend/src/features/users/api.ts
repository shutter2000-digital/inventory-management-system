import { queryOptions } from "@tanstack/react-query"
import { apiRequest, pathSegment } from "@/lib/api/client"
import type { ListStaffAccountsData } from "@/lib/api/generated/types.gen"
import { zGetStaffAccountResponse, zListStaffAccountsResponse, zListStaffRolesResponse } from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

export type UserListQuery = NonNullable<ListStaffAccountsData["query"]>

const users = "/api/v1/users"

// Responses are parsed with the generated schemas, which drop any field outside the
// reviewed account projection before it reaches the query cache.
export function usersList(scope: IdentityScope, query: UserListQuery) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "users", "list", query),
    queryFn: ({ signal }) => apiRequest(users, zListStaffAccountsResponse, {
      query, signal: AbortSignal.any([scope.signal, signal]),
    }),
    staleTime: 30_000,
  })
}

export function userDetail(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "users", "detail", id),
    queryFn: ({ signal }) => apiRequest(`${users}/${pathSegment(id)}`, zGetStaffAccountResponse, {
      signal: AbortSignal.any([scope.signal, signal]),
    }),
    staleTime: 30_000,
  })
}

export function roleCatalogue(scope: IdentityScope) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "users", "roles"),
    queryFn: ({ signal }) => apiRequest("/api/v1/roles", zListStaffRolesResponse, {
      signal: AbortSignal.any([scope.signal, signal]),
    }),
    staleTime: 5 * 60_000,
  })
}
