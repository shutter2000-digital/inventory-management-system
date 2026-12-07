import { queryOptions } from "@tanstack/react-query"
import { apiRequest, pathSegment } from "@/lib/api/client"
import type { BusinessCommand } from "@/lib/api/business-operations"
import type {
  AdjustmentDto, ApproveStockAdjustmentData, ListStockAdjustmentsData, ListStockCountsData,
  RecordStockCountData, RequestStockAdjustmentData, StockCountDto,
} from "@/lib/api/generated/types.gen"
import {
  zApproveStockAdjustmentResponse, zGetStockAdjustmentResponse, zGetStockCountResponse, zListStockAdjustmentsResponse,
  zListStockCountsResponse, zRecordStockCountResponse, zRejectStockAdjustmentResponse, zRequestStockAdjustmentResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

const counts = "/api/v1/stock/counts"
const adjustments = "/api/v1/stock/adjustments"

export const reconciliationActions = {
  record: "RecordStockCount", request: "RequestStockAdjustment", approve: "ApproveStockAdjustment", reject: "RejectStockAdjustment",
} as const

export function countsQuery(scope: IdentityScope, query: NonNullable<ListStockCountsData["query"]>) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "counts", "list", query),
    queryFn: ({ signal }) => apiRequest(counts, zListStockCountsResponse, { query, signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function countQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "counts", "detail", id),
    queryFn: ({ signal }) => apiRequest(`${counts}/${pathSegment(id)}`, zGetStockCountResponse,
      { signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function adjustmentsQuery(scope: IdentityScope, query: NonNullable<ListStockAdjustmentsData["query"]>) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "adjustments", "list", query),
    queryFn: ({ signal }) => apiRequest(adjustments, zListStockAdjustmentsResponse, { query, signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function adjustmentQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "adjustments", "detail", id),
    queryFn: ({ signal }) => apiRequest(`${adjustments}/${pathSegment(id)}`, zGetStockAdjustmentResponse,
      { signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function recordCount(body: RecordStockCountData["body"]): BusinessCommand<StockCountDto> {
  return {
    path: counts, method: "POST", action: reconciliationActions.record, referenceType: "stock_count",
    status: 201, body, response: zRecordStockCountResponse, retainResult: true,
  }
}

export function requestAdjustment(body: RequestStockAdjustmentData["body"]): BusinessCommand<AdjustmentDto> {
  return {
    path: adjustments, method: "POST", action: reconciliationActions.request, referenceType: "adjustment_request",
    status: 201, body, response: zRequestStockAdjustmentResponse, retainResult: true,
  }
}

export function decideAdjustment(
  id: string, action: "approve" | "reject", body: ApproveStockAdjustmentData["body"],
): BusinessCommand<AdjustmentDto> {
  return {
    path: `${adjustments}/${pathSegment(id)}/${action}`, method: "POST", action: reconciliationActions[action],
    referenceType: "adjustment_request", status: 200, body, retainResult: true,
    response: action === "approve" ? zApproveStockAdjustmentResponse : zRejectStockAdjustmentResponse,
  }
}
