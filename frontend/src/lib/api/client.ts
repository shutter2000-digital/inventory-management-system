import type { z } from "zod"
import type { ApiProblemDetails } from "./generated/types.gen"
import { zApiProblemDetails } from "./generated/zod.gen"

export type ApiPath = `/api/${string}` | "/health/live"
export type ProblemDetails = ApiProblemDetails

type QueryValue = string | number | boolean | null | undefined
type ApiRequestOptions = RequestInit & {
  csrfToken?: string
  json?: unknown
  query?: Readonly<Record<string, QueryValue>>
  expectedStatus?: number
  idempotencyKey?: string
}

export class ApiError extends Error {
  constructor(
    message: string,
    readonly code: string,
    readonly status?: number,
    readonly problem?: ProblemDetails,
    readonly retryAfter?: string,
  ) {
    super(message)
    this.name = "ApiError"
  }

  get retryAfterSeconds(): number | undefined {
    if (!this.retryAfter) return undefined
    if (/^\d+$/.test(this.retryAfter)) {
      const seconds = Number(this.retryAfter)
      return Number.isSafeInteger(seconds) ? seconds : undefined
    }
    const date = Date.parse(this.retryAfter)
    return Number.isFinite(date) ? Math.max(0, Math.ceil((date - Date.now()) / 1000)) : undefined
  }
}

export interface ApiResponse<T> {
  data: T
  status: number
  headers: Headers
}

export function pathSegment(value: string): string {
  if (!value || value === "." || value === "..") throw new TypeError("Invalid API path segment.")
  return encodeURIComponent(value)
}

export async function apiRequest<T>(path: ApiPath, schema: z.ZodType<T>, options: ApiRequestOptions = {}): Promise<T> {
  return (await apiRequestWithResponse(path, schema, options)).data
}

export async function apiRequestWithResponse<T>(
  path: ApiPath, schema: z.ZodType<T>, options: ApiRequestOptions = {},
): Promise<ApiResponse<T>> {
  options.signal?.throwIfAborted()
  const origin = window.location.origin
  const url = new URL(path, origin)
  if (url.origin !== origin || url.username || url.password || url.hash ||
      (!url.pathname.startsWith("/api/") && url.pathname !== "/health/live")) {
    throw new TypeError("API requests must use a same-origin API URL.")
  }

  const { csrfToken, json, query, expectedStatus, idempotencyKey, ...request } = options
  for (const [key, value] of Object.entries(query ?? {})) {
    if (value !== null && value !== undefined) url.searchParams.set(key, String(value))
  }

  const headers = new Headers(request.headers)
  headers.set("Accept", "application/json, application/problem+json")
  if (csrfToken !== undefined) headers.set("X-CSRF-Token", csrfToken)
  if (idempotencyKey !== undefined) headers.set("Idempotency-Key", idempotencyKey)
  if (json !== undefined) {
    if (request.body != null) throw new TypeError("Supply either json or a request body.")
    headers.set("Content-Type", "application/json")
    request.body = JSON.stringify(json)
  }

  let response: Response
  try {
    response = await fetch(url.pathname + url.search, {
      ...request,
      headers,
      credentials: "same-origin",
      redirect: "error",
    })
  } catch (error) {
    options.signal?.throwIfAborted()
    if (error instanceof DOMException && error.name === "AbortError") throw error
    throw new ApiError("The API could not be reached.", "client.networkError")
  }

  options.signal?.throwIfAborted()
  if (response.redirected || (response.status >= 300 && response.status < 400)) {
    throw new ApiError("The API returned an unexpected redirect.", "client.invalidResponse", response.status)
  }

  const contentType = response.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase()
  const isJson = contentType === "application/json" || contentType === "application/problem+json"
  let payload: unknown
  if (response.status !== 204 && isJson) {
    try {
      payload = await response.json()
    } catch {
      options.signal?.throwIfAborted()
    }
  }
  options.signal?.throwIfAborted()

  if (!response.ok) {
    const parsed = contentType === "application/problem+json" ? zApiProblemDetails.safeParse(payload).data : undefined
    const problem = parsed?.status === response.status ? parsed : undefined
    throw new ApiError("The API request failed.", problem?.code ?? "request.failed", response.status, problem,
      response.headers.get("Retry-After") ?? undefined)
  }

  if ((expectedStatus !== undefined && response.status !== expectedStatus)
    || (response.status !== 204 && contentType !== "application/json")) {
    throw new ApiError("The API returned an unexpected response.", "client.invalidResponse", response.status)
  }
  const result = schema.safeParse(payload)
  if (!result.success) {
    throw new ApiError("The API returned an unexpected response.", "client.invalidResponse", response.status)
  }
  return { data: result.data, status: response.status, headers: response.headers }
}
