import { z } from "zod"

type ApiPath = `/api/${string}` | "/health/live"
type ApiRequestOptions = RequestInit & { csrfToken?: string }

const problemDetailsSchema = z.object({
  type: z.string().optional(),
  title: z.string().optional(),
  status: z.number().int().optional(),
  detail: z.string().optional(),
  code: z.string().optional(),
  traceId: z.string().optional(),
  errors: z.array(z.object({ path: z.string(), code: z.string(), message: z.string() })).optional(),
})

export type ProblemDetails = z.infer<typeof problemDetailsSchema>

export class ApiError extends Error {
  constructor(
    message: string,
    readonly code: string,
    readonly status?: number,
    readonly problem?: ProblemDetails,
  ) {
    super(message)
    this.name = "ApiError"
  }
}

export async function apiRequest<T>(path: ApiPath, schema: z.ZodType<T>, options: ApiRequestOptions = {}): Promise<T> {
  options.signal?.throwIfAborted()
  const url = new URL(path, window.location.origin)
  if (url.origin !== window.location.origin) throw new TypeError("API requests must use the same origin.")

  const { csrfToken, ...request } = options
  const headers = new Headers(request.headers)
  headers.set("Accept", "application/json, application/problem+json")
  if (csrfToken !== undefined) headers.set("X-CSRF-Token", csrfToken)

  let response: Response
  try {
    response = await fetch(url.pathname + url.search, {
      ...request,
      headers,
      credentials: "same-origin",
      redirect: "error",
    })
  } catch {
    options.signal?.throwIfAborted()
    throw new ApiError("The API could not be reached.", "client.networkError")
  }

  const contentType = response.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase()
  const isJson = contentType === "application/json" || contentType === "application/problem+json"
  const payload: unknown = response.status !== 204 && isJson ? await response.json().catch(() => undefined) : undefined
  options.signal?.throwIfAborted()

  if (!response.ok) {
    const problem = contentType === "application/problem+json"
      ? problemDetailsSchema.safeParse(payload).data
      : undefined
    throw new ApiError("The API request failed.", problem?.code ?? "request.failed", response.status, problem)
  }

  const result = schema.safeParse(payload)
  if (!result.success) {
    throw new ApiError("The API returned an unexpected response.", "client.invalidResponse", response.status)
  }
  return result.data
}
