import { z } from "zod"
import { jobExceptionRequestTypes } from "@/lib/navigation/job-paths"
import type { IdentityScope } from "@/lib/auth/session"
import { apiRequest, apiRequestWithResponse, ApiError, pathSegment, type ApiPath } from "./client"
import type { OperationReference } from "./generated/types.gen"
import { zGetOperationStatusResponse, zOperationReference } from "./generated/zod.gen"
import { createOperationKey, wasIdempotencyReplayed } from "./operation-keys"

const legacyMarkerKey = "ims-pending-business-operation"
const markerKey = (userId: string) => `${legacyMarkerKey}:${userId}`
const markerSchema = z.object({ id: z.uuid(), userId: z.uuid(), action: z.string().min(1).max(100) })
type Marker = z.infer<typeof markerSchema>

export interface BusinessCommand<T> {
  path: ApiPath
  method: "POST" | "PUT"
  action: string
  referenceType?: string
  status: 200 | 201
  body: unknown
  response: z.ZodType<T>
  retainResult?: boolean
}

type Envelope<T> = Omit<BusinessCommand<T>, "body"> & { wireBody: string; marker: Marker }

export type BusinessOutcome<T> =
  | { status: "committed" | "replayed"; data: T }
  | { status: "rejected"; error: unknown }
  | { status: "unresolved"; id: string }
  | { status: "locked" }

type OperationState = { phase: "idle" } | {
  phase: "submitting" | "unknown" | "checking" | "committed" | "replayed" | "recovered"
  id: string
  action: string
  canRetry: boolean
  retryAt?: number
  message?: string
  references?: OperationReference[]
  result?: unknown
}

export interface BusinessServices {
  isCurrent: () => boolean
  csrf: (signal: AbortSignal) => Promise<string>
  invalidateCsrf: () => void
  handleProtectedError: (error: unknown) => void
  refresh: (references: OperationReference[]) => void
}

function readMarker(key: string) {
  try {
    const value = sessionStorage.getItem(key)
    return value ? markerSchema.safeParse(JSON.parse(value)).data : undefined
  } catch {
    return undefined
  }
}

function saveMarker(marker: Marker) {
  try { sessionStorage.setItem(markerKey(marker.userId), JSON.stringify(marker)) } catch { /* Recovery still works in memory. */ }
}

function clearMarker(marker: Marker) {
  try {
    for (const key of [markerKey(marker.userId), legacyMarkerKey]) {
      const saved = readMarker(key)
      if (saved?.id === marker.id && saved.userId === marker.userId) sessionStorage.removeItem(key)
    }
  } catch { /* Storage can be disabled. */ }
}

export function isBusinessLocked(state: OperationState) {
  return state.phase === "submitting" || state.phase === "unknown" || state.phase === "checking"
}

function definitiveRejection(error: unknown) {
  return error instanceof ApiError && !!error.problem &&
    error.problem.status >= 400 && error.problem.status < 500
}

const unknownMessage = "The result could not be confirmed. Check its status before starting another change."
const idle: OperationState = { phase: "idle" }

export function createBusinessOperations(scope: IdentityScope) {
  const listeners = new Set<() => void>()
  let state: OperationState = idle
  let marker: Marker | undefined
  let envelope: Envelope<unknown> | undefined
  let retryAt: number | undefined
  let activated = false

  function publish(next: OperationState) {
    state = next
    for (const listener of listeners) listener()
  }

  function discard() {
    envelope = undefined
    marker = undefined
    retryAt = undefined
    publish(idle)
  }

  function restore() {
    if (activated || scope.signal.aborted) return
    activated = true
    scope.signal.addEventListener("abort", discard, { once: true })
    const saved = readMarker(markerKey(scope.userId)) ?? readMarker(legacyMarkerKey)
    if (!saved || saved.userId !== scope.userId || marker) return
    marker = saved
    publish({
      phase: "unknown", id: saved.id, action: saved.action, canRetry: false,
      message: "An earlier change still needs review. Check its status using the original operation ID.",
    })
  }

  function markUnknown(operation: Marker, message = unknownMessage) {
    if (!scope.signal.aborted) {
      publish({ phase: "unknown", id: operation.id, action: operation.action, canRetry: !!envelope, retryAt, message })
    }
  }

  async function attempt<T>(operation: Envelope<T>, services: BusinessServices, retry: boolean): Promise<BusinessOutcome<T>> {
    const { marker: operationMarker } = operation
    publish({ phase: "submitting", id: operationMarker.id, action: operationMarker.action, canRetry: false })
    const signal = AbortSignal.any([scope.signal, AbortSignal.timeout(15_000)])
    let sent = false
    let reply
    try {
      const token = await services.csrf(signal)
      if (!services.isCurrent()) throw new ApiError("Verify the current session before making changes.", "client.authTransition")
      signal.throwIfAborted()
      saveMarker(operationMarker)
      sent = true
      reply = await apiRequestWithResponse(operation.path, operation.response, {
        method: operation.method, body: operation.wireBody, headers: { "Content-Type": "application/json" },
        csrfToken: token, idempotencyKey: operationMarker.id, expectedStatus: operation.status, signal,
      })
    } catch (error) {
      if (scope.signal.aborted) return { status: "locked" }
      if (error instanceof ApiError && error.code === "csrf.invalid") services.invalidateCsrf()
      const limited = sent && error instanceof ApiError && error.status === 429
      if (limited) retryAt = Date.now() + (error.retryAfterSeconds ?? 0) * 1000
      if (retry || limited || (sent && !definitiveRejection(error))) {
        markUnknown(operationMarker, limited
          ? "The service is limiting requests. Keep this operation and retry the same request when available."
          : undefined)
        services.handleProtectedError(error)
        return { status: "unresolved", id: operationMarker.id }
      }
      clearMarker(operationMarker)
      discard()
      services.handleProtectedError(error)
      return { status: "rejected", error }
    }
    if (scope.signal.aborted) return { status: "locked" }
    const status = wasIdempotencyReplayed(reply.headers) ? "replayed" : "committed"
    const reference = z.object({ id: z.uuid() }).safeParse(reply.data).data
      ?? z.object({ batch: z.object({ id: z.uuid() }) }).safeParse(reply.data).data?.batch
      ?? z.object({ job: z.object({ id: z.uuid() }) }).safeParse(reply.data).data?.job
    const relatedJob = operation.referenceType && jobExceptionRequestTypes.includes(operation.referenceType)
      ? z.object({ jobId: z.uuid() }).safeParse(reply.data).data?.jobId : undefined
    const references = z.object({ resultReferences: z.array(zOperationReference) }).safeParse(reply.data).data?.resultReferences
      ?? (reference && operation.referenceType ? [
        { type: operation.referenceType, id: reference.id },
        ...(relatedJob ? [{ type: "job", id: relatedJob }] : []),
      ] : [])
    clearMarker(operationMarker)
    envelope = undefined
    marker = undefined
    retryAt = undefined
    publish({ phase: status, id: operationMarker.id, action: operationMarker.action, canRetry: false,
      references, result: operation.retainResult ? reply.data : undefined })
    services.refresh(retry ? references : [])
    return { status, data: reply.data }
  }

  return {
    subscribe(listener: () => void) {
      listeners.add(listener)
      return () => { listeners.delete(listener) }
    },
    snapshot: () => state,
    restore,

    submit<T>(command: BusinessCommand<T>, services: BusinessServices): Promise<BusinessOutcome<T>> {
      restore()
      if (!services.isCurrent() || isBusinessLocked(state)) return Promise.resolve({ status: "locked" })
      const { body, ...request } = command
      const operationMarker = { id: createOperationKey(), userId: scope.userId, action: command.action }
      const operation: Envelope<T> = { ...request, wireBody: JSON.stringify(body), marker: operationMarker }
      marker = operationMarker
      envelope = operation
      return attempt(operation, services, false)
    },

    retry(services: BusinessServices) {
      if (state.phase !== "unknown" || !envelope || !services.isCurrent()) return undefined
      if (retryAt !== undefined && Date.now() < retryAt) return undefined
      return attempt(envelope, services, true)
    },

    async check(services: BusinessServices) {
      if (state.phase !== "unknown" || !marker || !services.isCurrent()) return
      const operation = marker
      publish({ phase: "checking", id: operation.id, action: operation.action, canRetry: false })
      try {
        const status = await apiRequest(`/api/v1/operations/${pathSegment(operation.id)}`, zGetOperationStatusResponse, {
          signal: AbortSignal.any([scope.signal, AbortSignal.timeout(10_000)]),
        })
        if (scope.signal.aborted) return
        if (status.operationId !== operation.id || status.operation !== operation.action) {
          markUnknown(operation, "The operation status did not match this change. The result is still unresolved.")
          return
        }
        clearMarker(operation)
        envelope = undefined
        marker = undefined
        retryAt = undefined
        publish({ phase: "recovered", id: operation.id, action: operation.action, canRetry: false,
          references: status.resultReferences })
        services.refresh(status.resultReferences)
      } catch (error) {
        markUnknown(operation, error instanceof ApiError && error.status === 404
          ? "The operation has no visible committed result yet. Its outcome is still unknown."
          : "The status check could not be completed. The outcome is still unknown.")
        services.handleProtectedError(error)
      }
    },

    dismiss() {
      if (!isBusinessLocked(state)) discard()
    },

    clearReviewedReminder() {
      if (state.phase !== "unknown" || envelope || !marker) return
      clearMarker(marker)
      discard()
    },
  }
}

const stores = new WeakMap<IdentityScope, ReturnType<typeof createBusinessOperations>>()

export function businessOperations(scope: IdentityScope) {
  const existing = stores.get(scope)
  if (existing) return existing
  const store = createBusinessOperations(scope)
  stores.set(scope, store)
  return store
}
