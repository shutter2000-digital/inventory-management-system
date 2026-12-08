import { queryOptions } from "@tanstack/react-query"
import type { BusinessCommand } from "@/lib/api/business-operations"
import { apiRequest, ApiError, pathSegment } from "@/lib/api/client"
import type { ListCorrectionRequestsData, ReceiptCorrectionCreateDto, ReceiptCorrectionDto } from "@/lib/api/generated/types.gen"
import {
  zApproveCorrectionRequestResponse, zCreateCorrectionRequestResponse, zGetCorrectionRequestResponse,
  zGetReceiptCorrectionTargetResponse, zListCorrectionRequestsResponse, zRejectCorrectionRequestResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"
import type { StockControlChoice } from "./stock-control-api"

const endpoint = "/api/v1/stock/corrections"
const referenceType = "correction_request"

export function receiptCorrectionListQuery(scope: IdentityScope, query: NonNullable<ListCorrectionRequestsData["query"]>) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "corrections", "list", query),
    queryFn: ({ signal }) => apiRequest(endpoint, zListCorrectionRequestsResponse,
      { query, signal: AbortSignal.any([scope.signal, signal]), cache: "no-store" }),
  })
}

export function receiptCorrectionQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "corrections", "detail", id),
    queryFn: ({ signal }) => apiRequest(`${endpoint}/${pathSegment(id)}`, zGetCorrectionRequestResponse,
      { signal: AbortSignal.any([scope.signal, signal]), cache: "no-store" }),
  })
}

export function receiptCorrectionTargetQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "corrections", "target", id),
    queryFn: ({ signal }) => apiRequest(`${endpoint}/targets/movements/${pathSegment(id)}`, zGetReceiptCorrectionTargetResponse,
      { signal: AbortSignal.any([scope.signal, signal]), cache: "no-store" }),
  })
}

export function requestReceiptCorrection(body: ReceiptCorrectionCreateDto): BusinessCommand<ReceiptCorrectionDto> {
  return { path: endpoint, method: "POST", action: "CreateCorrectionRequest", referenceType, status: 201, body,
    response: zCreateCorrectionRequestResponse, retainResult: false }
}

export function decideReceiptCorrection(id: string, choice: StockControlChoice): BusinessCommand<ReceiptCorrectionDto> {
  const approval = choice.kind === "approve"
  return { path: `${endpoint}/${pathSegment(id)}/${choice.kind}`, method: "POST",
    action: approval ? "ApproveCorrectionRequest" : "RejectCorrectionRequest", referenceType, status: 200, body: choice.body,
    response: approval ? zApproveCorrectionRequestResponse : zRejectCorrectionRequestResponse, retainResult: false }
}

export function receiptCorrectionProblem(code: string) {
  switch (code) {
    case "control.staleReview": return "The receipt or stock basis changed. Verify the delivery and reconciliation evidence again."
    case "correction.laterDeduction": return "A later stock deduction prevents this correction from being safely attributed to the receipt."
    case "correction.sourceCapacity": return "The correction exceeds the remaining uncorrected receipt quantity."
    case "stock.insufficientAvailable": return "The correction exceeds available stock."
    case "control.variantUnavailable": return "This receipt is ineligible for correction."
    default: return "The server could not verify this receipt correction."
  }
}

export function receiptCorrectionError(error: unknown) {
  if (error instanceof ApiError && ["control.staleReview", "correction.laterDeduction", "correction.sourceCapacity",
    "stock.insufficientAvailable", "control.variantUnavailable"].includes(error.code)) return receiptCorrectionProblem(error.code)
  return error instanceof ApiError ? error.problem?.title ?? "The request could not be completed." : "The request could not be completed."
}
