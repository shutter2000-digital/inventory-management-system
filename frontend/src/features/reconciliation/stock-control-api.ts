import { queryOptions } from "@tanstack/react-query"
import { apiRequest, ApiError, pathSegment } from "@/lib/api/client"
import type { BusinessCommand } from "@/lib/api/business-operations"
import type {
  ApproveStockControlRequest, CreatePostIssueWasteRequest, CreateWriteOffRequest,
  GetInStockWriteOffRequestResponse, GetPostIssueWasteRequestResponse,
  ListInStockWriteOffRequestsData, RejectStockControlRequest,
} from "@/lib/api/generated/types.gen"
import {
  zApproveInStockWriteOffRequestResponse, zCreateInStockWriteOffRequestResponse,
  zGetInStockWriteOffRequestResponse, zListInStockWriteOffRequestsResponse, zRejectInStockWriteOffRequestResponse,
  zApprovePostIssueWasteRequestResponse, zCreatePostIssueWasteRequestResponse, zGetPostIssueWasteRequestResponse,
  zGetPostIssueWasteSourceContextResponse, zListPostIssueWasteRequestsResponse, zRejectPostIssueWasteRequestResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

const endpoint = "/api/v1/stock/write-off-requests"
const referenceType = "write_off_request"
const wasteEndpoint = "/api/v1/stock/post-issue-waste-requests"
const wasteReference = "post_issue_waste_request"
export type StockControlFamily = "writeOff" | "postIssueWaste"
export type PostIssueWaste = GetPostIssueWasteRequestResponse
export type WriteOff = GetInStockWriteOffRequestResponse
export type StockControlChoice = { kind: "approve"; body: ApproveStockControlRequest } | { kind: "reject"; body: RejectStockControlRequest }

export function stockControlListQuery(scope: IdentityScope, family: StockControlFamily, query: NonNullable<ListInStockWriteOffRequestsData["query"]>) {
  const waste = family === "postIssueWaste"
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", family, "list", query),
    queryFn: ({ signal }) => apiRequest(waste ? wasteEndpoint : endpoint,
      waste ? zListPostIssueWasteRequestsResponse : zListInStockWriteOffRequestsResponse,
      { query, signal: AbortSignal.any([scope.signal, signal]), cache: "no-store" }),
  })
}

export function writeOffQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "write-offs", "detail", id),
    queryFn: ({ signal }) => apiRequest(`${endpoint}/${pathSegment(id)}`, zGetInStockWriteOffRequestResponse,
      { signal: AbortSignal.any([scope.signal, signal]), cache: "no-store" }),
  })
}

export function requestWriteOff(body: CreateWriteOffRequest): BusinessCommand<WriteOff> {
  return { path: endpoint, method: "POST", action: "CreateInStockWriteOffRequest", referenceType,
    status: 201, body, response: zCreateInStockWriteOffRequestResponse, retainResult: false }
}

export function decideWriteOff(id: string, decision: StockControlChoice): BusinessCommand<WriteOff> {
  const approval = decision.kind === "approve"
  return {
    path: `${endpoint}/${pathSegment(id)}/${decision.kind}`, method: "POST",
    action: approval ? "ApproveInStockWriteOffRequest" : "RejectInStockWriteOffRequest", referenceType,
    status: 200, body: decision.body,
    response: approval ? zApproveInStockWriteOffRequestResponse : zRejectInStockWriteOffRequestResponse, retainResult: false,
  }
}

export function wasteRequestQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "postIssueWaste", "detail", id),
    queryFn: ({ signal }) => apiRequest(`${wasteEndpoint}/${pathSegment(id)}`, zGetPostIssueWasteRequestResponse,
      { signal: AbortSignal.any([scope.signal, signal]), cache: "no-store" }),
  })
}

export function wasteSourceQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "stock", "postIssueWaste", "source", id),
    queryFn: ({ signal }) => apiRequest(`${wasteEndpoint}/contexts/${pathSegment(id)}`, zGetPostIssueWasteSourceContextResponse,
      { signal: AbortSignal.any([scope.signal, signal]), cache: "no-store" }),
  })
}

export function requestWaste(body: CreatePostIssueWasteRequest): BusinessCommand<PostIssueWaste> {
  return { path: wasteEndpoint, method: "POST", action: "CreatePostIssueWasteRequest", referenceType: wasteReference,
    status: 201, body, response: zCreatePostIssueWasteRequestResponse, retainResult: false }
}

export function decideWaste(id: string, decision: StockControlChoice): BusinessCommand<PostIssueWaste> {
  const approval = decision.kind === "approve"
  return {
    path: `${wasteEndpoint}/${pathSegment(id)}/${decision.kind}`, method: "POST",
    action: approval ? "ApprovePostIssueWasteRequest" : "RejectPostIssueWasteRequest", referenceType: wasteReference,
    status: 200, body: decision.body,
    response: approval ? zApprovePostIssueWasteRequestResponse : zRejectPostIssueWasteRequestResponse, retainResult: false,
  }
}

export function wasteProblem(code: string) {
  switch (code) {
    case "control.staleReview": return "The issue dispositions or job revision changed. Verify the source again."
    case "stock.dispositionCapacity": return "The quantity exceeds the remaining capacity on the original issue."
    case "control.variantUnavailable": return "Waste can only be recorded against an eligible original issue on an active job."
    default: return "The server could not verify this waste request."
  }
}

export function wasteError(error: unknown) {
  if (error instanceof ApiError && ["control.staleReview", "stock.dispositionCapacity", "control.variantUnavailable"].includes(error.code)) {
    return wasteProblem(error.code)
  }
  return error instanceof ApiError ? error.problem?.title ?? "The request could not be completed." : "The request could not be completed."
}

export function writeOffProblem(code: string) {
  switch (code) {
    case "control.staleReview": return "The stock position changed. Request a fresh inspection before approving."
    case "stock.insufficientAvailable": return "Available stock is below the requested quantity. Review the current reservations."
    case "control.variantUnavailable": return "The material must be active with verified opening stock."
    default: return "The server could not verify this write-off."
  }
}

export function writeOffError(error: unknown) {
  if (!(error instanceof ApiError)) return "The request could not be completed."
  if (["control.staleReview", "stock.insufficientAvailable", "control.variantUnavailable"].includes(error.code)) {
    return writeOffProblem(error.code)
  }
  return error.problem?.title ?? "The request could not be completed."
}
