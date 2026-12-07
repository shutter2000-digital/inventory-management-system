import { apiRequest, ApiError } from "./client"
import type {
  ChangeStaffPasswordData, ChangeStaffPasswordResponse, CompleteStaffRecoveryData, CompleteStaffRecoveryResponse,
  GetAuthCsrfData, GetAuthCsrfResponse, GetStaffSessionData, GetStaffSessionResponse,
  StaffLoginData, StaffLoginResponse, StaffLogoutData, StaffLogoutResponse,
} from "./generated/types.gen"
import {
  zChangeStaffPasswordResponse, zCompleteStaffRecoveryResponse, zGetAuthCsrfResponse, zGetStaffSessionResponse,
  zStaffLoginResponse, zStaffLogoutResponse,
} from "./generated/zod.gen"

const paths = {
  csrf: "/api/v1/auth/csrf",
  login: "/api/v1/auth/login",
  me: "/api/v1/auth/me",
  logout: "/api/v1/auth/logout",
  changePassword: "/api/v1/auth/change-password",
  completeRecovery: "/api/v1/auth/complete-recovery",
} as const satisfies {
  csrf: GetAuthCsrfData["url"]
  login: StaffLoginData["url"]
  me: GetStaffSessionData["url"]
  logout: StaffLogoutData["url"]
  changePassword: ChangeStaffPasswordData["url"]
  completeRecovery: CompleteStaffRecoveryData["url"]
}

function obsoleteToken() {
  return new ApiError("The authentication state changed. Obtain a fresh request token.", "client.csrfStale")
}

// Cancel the caller's wait without cancelling a bootstrap shared by other callers.
function withSignal<T>(promise: Promise<T>, signal?: AbortSignal): Promise<T> {
  if (!signal) return promise
  if (signal.aborted) return Promise.reject(signal.reason)
  return new Promise((resolve, reject) => {
    const abort = () => reject(signal.reason)
    signal.addEventListener("abort", abort, { once: true })
    void promise.then(resolve, reject).finally(() => signal.removeEventListener("abort", abort))
  })
}

export function createAuthClient() {
  let token: GetAuthCsrfResponse | undefined
  let pending: { controller: AbortController; promise: Promise<GetAuthCsrfResponse> } | undefined
  let generation = 0
  let transition = false

  function invalidateCsrf() {
    generation++
    token = undefined
    const old = pending
    pending = undefined
    old?.controller.abort(obsoleteToken())
  }

  function bootstrap(): Promise<GetAuthCsrfResponse> {
    if (token) return Promise.resolve(token)
    if (pending) return pending.promise

    const version = generation
    const controller = new AbortController()
    const promise = apiRequest<GetAuthCsrfResponse>(paths.csrf, zGetAuthCsrfResponse, {
      signal: controller.signal, expectedStatus: 200,
    }).then((response) => {
      if (version !== generation) throw obsoleteToken()
      token = response
      return response
    }).finally(() => {
      if (pending?.promise === promise) pending = undefined
    })
    pending = { controller, promise }
    return promise
  }

  function ensureIdle() {
    if (transition) throw new ApiError("An authentication change is in progress.", "client.authTransition")
  }

  async function getCsrf(signal?: AbortSignal): Promise<GetAuthCsrfResponse> {
    ensureIdle()
    signal?.throwIfAborted()
    return withSignal(bootstrap(), signal)
  }

  async function refreshCsrf(signal?: AbortSignal): Promise<GetAuthCsrfResponse> {
    ensureIdle()
    signal?.throwIfAborted()
    invalidateCsrf()
    return getCsrf(signal)
  }

  async function changeIdentity<T>(perform: (csrfToken: string) => Promise<T>, signal?: AbortSignal): Promise<T> {
    ensureIdle()
    signal?.throwIfAborted()
    transition = true
    try {
      const { requestToken } = await withSignal(bootstrap(), signal)
      const result = await perform(requestToken)
      invalidateCsrf()
      // Keep the credential result successful even if this new bootstrap fails.
      // The next explicit token request will obtain or refresh it without replaying the credential request.
      void bootstrap().catch(() => undefined)
      return result
    } catch (error) {
      invalidateCsrf()
      throw error
    } finally {
      transition = false
    }
  }

  return {
    getCsrf,
    refreshCsrf,
    invalidateCsrf,
    login(body: StaffLoginData["body"], signal?: AbortSignal): Promise<StaffLoginResponse> {
      return changeIdentity((csrfToken) => apiRequest(paths.login, zStaffLoginResponse,
        { method: "POST", json: body, csrfToken, expectedStatus: 200, signal }), signal)
    },
    getCurrentSession(signal?: AbortSignal): Promise<GetStaffSessionResponse> {
      return apiRequest(paths.me, zGetStaffSessionResponse, { expectedStatus: 200, signal })
    },
    logout(signal?: AbortSignal): Promise<StaffLogoutResponse> {
      return changeIdentity((csrfToken) => apiRequest(paths.logout, zStaffLogoutResponse,
        { method: "POST", csrfToken, expectedStatus: 204, signal }), signal)
    },
    changePassword(body: ChangeStaffPasswordData["body"], signal?: AbortSignal): Promise<ChangeStaffPasswordResponse> {
      return changeIdentity((csrfToken) => apiRequest(paths.changePassword, zChangeStaffPasswordResponse,
        { method: "POST", json: body, csrfToken, expectedStatus: 200, signal }), signal)
    },
    completeRecovery(body: CompleteStaffRecoveryData["body"], signal?: AbortSignal): Promise<CompleteStaffRecoveryResponse> {
      return changeIdentity((csrfToken) => apiRequest(paths.completeRecovery, zCompleteStaffRecoveryResponse,
        { method: "POST", json: body, csrfToken, expectedStatus: 200, signal }), signal)
    },
  }
}
