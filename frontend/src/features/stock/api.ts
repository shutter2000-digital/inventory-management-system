import { queryOptions } from "@tanstack/react-query"
import { apiRequest, pathSegment } from "@/lib/api/client"
import type { BusinessCommand } from "@/lib/api/business-operations"
import type {
  GetIssueDispositionsData, ListStockBalancesData, ListStockMovementsData, OperationResultDto,
  PostStockIssueData, PostStockReceiptData, PostStockReturnData, StockIssueResultDto, StockReturnResultDto,
} from "@/lib/api/generated/types.gen"
import {
  zGetStockBalanceResponse, zGetStockMovementResponse, zGetStockPostingResponse, zListStockBalancesResponse,
  zGetIssueDispositionsResponse, zListStockMovementsResponse, zLookupStockAvailabilityResponse,
  zPostStockIssueResponse, zPostStockReceiptResponse, zPostStockReturnResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

export type BalanceFilters = NonNullable<ListStockBalancesData["query"]>
export type MovementFilters = NonNullable<ListStockMovementsData["query"]>
export const receiptAction = "PostStockReceipt"
export const issueAction = "PostStockIssue"
export const returnAction = "PostStockReturn"

export function balancesQuery(scope: IdentityScope, query: BalanceFilters) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "balances", query),
    queryFn: ({ signal }) => apiRequest("/api/v1/stock/balances", zListStockBalancesResponse, {
      query, signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function balanceQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "balance", id),
    queryFn: ({ signal }) => apiRequest(`/api/v1/stock/balances/${pathSegment(id)}`, zGetStockBalanceResponse, {
      signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function availabilityQuery(scope: IdentityScope, code: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "availability", code),
    queryFn: ({ signal }) => apiRequest("/api/v1/stock/lookup", zLookupStockAvailabilityResponse, {
      query: { code }, signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function movementsQuery(scope: IdentityScope, query: MovementFilters) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "movements", query),
    queryFn: ({ signal }) => apiRequest("/api/v1/stock/movements", zListStockMovementsResponse, {
      query, signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function movementQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "movement", id),
    queryFn: ({ signal }) => apiRequest(`/api/v1/stock/movements/${pathSegment(id)}`, zGetStockMovementResponse, {
      signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function postingQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "posting", id),
    queryFn: ({ signal }) => apiRequest(`/api/v1/stock/postings/${pathSegment(id)}`, zGetStockPostingResponse, {
      signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function dispositionsQuery(scope: IdentityScope, id: string, query: NonNullable<GetIssueDispositionsData["query"]> = {}) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "dispositions", id, query),
    queryFn: ({ signal }) => apiRequest(`/api/v1/stock/issues/${pathSegment(id)}/dispositions`, zGetIssueDispositionsResponse, {
      query, signal: AbortSignal.any([scope.signal, signal]),
    }),
  })
}

export function receiptCommand(body: PostStockReceiptData["body"]): BusinessCommand<OperationResultDto> {
  return { path: "/api/v1/stock/receipts", method: "POST", action: receiptAction,
    status: 201, body, response: zPostStockReceiptResponse, retainResult: true }
}

export function issueCommand(body: PostStockIssueData["body"]): BusinessCommand<StockIssueResultDto> {
  return { path: "/api/v1/stock/issues", method: "POST", action: issueAction,
    status: 201, body, response: zPostStockIssueResponse, retainResult: true }
}

export function returnCommand(body: PostStockReturnData["body"]): BusinessCommand<StockReturnResultDto> {
  return { path: "/api/v1/stock/returns", method: "POST", action: returnAction,
    status: 201, body, response: zPostStockReturnResponse, retainResult: true }
}
