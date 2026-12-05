import { queryOptions } from "@tanstack/react-query"
import { z } from "zod"
import { apiRequest, pathSegment } from "@/lib/api/client"
import type { BusinessCommand } from "@/lib/api/business-operations"
import type {
  ListOpeningBatchesData, OpeningApproveRequest, OpeningBatchDto, OpeningCreateRequest, OpeningDecisionDto,
  OpeningRejectRequest, OpeningReplaceRequest, OpeningSubmitRequest,
} from "@/lib/api/generated/types.gen"
import {
  zOpeningBalanceDto, zOpeningBatchDto, zOpeningBatchSummaryDto, zOpeningDecisionDto, zOpeningPostingDto,
  zPageResponseOfOpeningBatchSummaryDto,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey, type IdentityScope } from "@/lib/auth/session"

const path = "/api/v1/opening/batches"
const batchEndpoint = (id: string) => `${path}/${pathSegment(id)}` as const
const recordedTime = z.iso.datetime({ offset: true })
const times = { preparedAt: recordedTime, submittedAt: recordedTime.nullable(), decidedAt: recordedTime.nullable() }
export const batchSchema = zOpeningBatchDto.extend(times)
const batchesSchema = zPageResponseOfOpeningBatchSummaryDto.extend({ items: z.array(zOpeningBatchSummaryDto.extend(times)) })
export const openingDecisionSchema = zOpeningDecisionDto.extend({
  batch: batchSchema,
  result: zOpeningPostingDto.extend({
    committedAt: recordedTime,
    balances: z.array(zOpeningBalanceDto.extend({
      asOf: recordedTime, lowStockStatus: z.enum(["low", "normal", "unconfigured", "uninitialized"]),
    })),
  }).nullable(),
})

export const openingActions = {
  create: "CreateOpeningBatch", replace: "ReplaceOpeningBatch", submit: "SubmitOpeningBatch",
  approve: "ApproveOpeningBatch", reject: "RejectOpeningBatch",
} as const

export function batchesQuery(scope: IdentityScope, query: NonNullable<ListOpeningBatchesData["query"]>) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "opening", "list", query),
    queryFn: ({ signal }) => apiRequest(path, batchesSchema, { query, signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function batchQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "opening", "detail", id),
    queryFn: ({ signal }) => apiRequest(batchEndpoint(id), batchSchema, { signal: AbortSignal.any([scope.signal, signal]) }),
  })
}

export function createBatchCommand(body: OpeningCreateRequest): BusinessCommand<OpeningBatchDto> {
  return { path, method: "POST", action: openingActions.create, referenceType: "opening_batch", status: 201, body, response: batchSchema }
}

export function replaceBatchCommand(id: string, body: OpeningReplaceRequest): BusinessCommand<OpeningBatchDto> {
  return { path: batchEndpoint(id), method: "PUT", action: openingActions.replace,
    referenceType: "opening_batch", status: 200, body, response: batchSchema }
}

export function submitBatchCommand(id: string, body: OpeningSubmitRequest): BusinessCommand<OpeningBatchDto> {
  return { path: `${batchEndpoint(id)}/submit`, method: "POST", action: openingActions.submit,
    referenceType: "opening_batch", status: 200, body, response: batchSchema, retainResult: true }
}

export function decideBatchCommand(id: string, decision: "approve" | "reject",
  body: OpeningApproveRequest | OpeningRejectRequest): BusinessCommand<OpeningDecisionDto> {
  return { path: `${batchEndpoint(id)}/${decision}`, method: "POST", action: openingActions[decision],
    referenceType: "opening_batch", status: 200, body, response: openingDecisionSchema, retainResult: true }
}
