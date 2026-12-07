import { useMutation, useQueryClient } from "@tanstack/react-query"
import { apiRequest, ApiError, pathSegment, type ApiPath } from "@/lib/api/client"
import type {
  PasswordResetRequest, PasswordResetResponse, UserCreateRequest, UserDto, UserEmailRequest, UserRolesRequest, UserStatusRequest,
} from "@/lib/api/generated/types.gen"
import {
  zCreateStaffAccountResponse, zSendStaffPasswordLinkResponse, zSetStaffAccountEmailResponse, zSetStaffAccountRolesResponse,
  zSetStaffAccountStatusResponse,
} from "@/lib/api/generated/zod.gen"
import { protectedQueryKey } from "@/lib/auth/session"
import { useAuthSession, useVerifiedStaff } from "@/lib/auth/use-session"
import { userDetail } from "./api"

export type AccountWrite =
  | { kind: "create"; body: UserCreateRequest }
  | { kind: "status"; id: string; body: UserStatusRequest }
  | { kind: "roles"; id: string; body: UserRolesRequest }
  | { kind: "email"; id: string; body: UserEmailRequest }

function request(write: AccountWrite): { path: ApiPath; method: "POST" | "PUT"; status: 200 | 201 } {
  switch (write.kind) {
    case "create": return { path: "/api/v1/users", method: "POST", status: 201 }
    case "status": return { path: `/api/v1/users/${pathSegment(write.id)}/set-status`, method: "POST", status: 200 }
    case "roles": return { path: `/api/v1/users/${pathSegment(write.id)}/roles`, method: "PUT", status: 200 }
    case "email": return { path: `/api/v1/users/${pathSegment(write.id)}/email`, method: "PUT", status: 200 }
  }
}

const responses = {
  create: zCreateStaffAccountResponse,
  status: zSetStaffAccountStatusResponse,
  roles: zSetStaffAccountRolesResponse,
  email: zSetStaffAccountEmailResponse,
} as const

/** Lost access is a session matter. A refused account change is a 403 the form explains. */
function lostAccess(error: unknown) {
  return error instanceof ApiError && (error.status === 401
    || (error.status === 403 && error.code !== "users.privilegeChangeDenied"))
}

/**
 * Account writes are not replayed: the expected version (or, for creation, the unique username) stops a retried request
 * from applying twice, so an uncertain result is resolved by reloading the account (ADR 027).
 */
export function useAccountWrite() {
  const { auth } = useAuthSession()
  const { scope } = useVerifiedStaff()
  const queries = useQueryClient()
  return useMutation({
    mutationFn: async (write: AccountWrite): Promise<UserDto> => {
      const { path, method, status } = request(write)
      const signal = AbortSignal.any([scope.signal, AbortSignal.timeout(15_000)])
      const send = async () => apiRequest(path, responses[write.kind], {
        method, json: write.body, expectedStatus: status, signal,
        csrfToken: (await auth.getCsrf(signal)).requestToken,
      })
      try {
        return await send()
      } catch (error) {
        // The antiforgery check runs before the handler, so a rejected token changed nothing and one retry is safe.
        if (!(error instanceof ApiError) || error.code !== "csrf.invalid") throw error
        auth.invalidateCsrf()
        return await send()
      }
    },
    onSuccess: (user) => {
      queries.setQueryData(userDetail(scope, user.id).queryKey, user)
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "users", "list") })
    },
    onError: (error, write) => {
      if (lostAccess(error)) auth.handleProtectedError(error, protectedQueryKey(scope, "users"))
      else if (write.kind !== "create" && isStale(error)) void queries.invalidateQueries({ queryKey: userDetail(scope, write.id).queryKey })
    },
  })
}

/**
 * Emails a one-time password link. Not replayed after an uncertain result: a second request would withdraw the first link
 * and send another, so the administrator decides whether to try again.
 */
export function usePasswordLink() {
  const { auth } = useAuthSession()
  const { scope } = useVerifiedStaff()
  return useMutation({
    mutationFn: async ({ id, body }: { id: string; body: PasswordResetRequest }): Promise<PasswordResetResponse> => {
      const signal = AbortSignal.any([scope.signal, AbortSignal.timeout(30_000)])
      const send = async () => apiRequest(`/api/v1/users/${pathSegment(id)}/password-reset`, zSendStaffPasswordLinkResponse, {
        method: "POST", json: body, expectedStatus: 202, signal,
        csrfToken: (await auth.getCsrf(signal)).requestToken,
      })
      try {
        return await send()
      } catch (error) {
        if (!(error instanceof ApiError) || error.code !== "csrf.invalid") throw error
        auth.invalidateCsrf()
        return await send()
      }
    },
    onError: (error) => {
      if (lostAccess(error)) auth.handleProtectedError(error, protectedQueryKey(scope, "users"))
    },
  })
}

export function isStale(error: unknown) {
  return error instanceof ApiError && error.code === "resource.staleVersion"
}

export function fieldError(error: unknown, path: string) {
  return error instanceof ApiError ? error.problem?.errors?.find((item) => item.path === path)?.message : undefined
}

export function accountWriteError(error: unknown) {
  if (!(error instanceof ApiError)) return "The change could not be saved. Try again."
  switch (error.code) {
    case "resource.staleVersion":
      return "This account changed after you opened it. The current values are shown. Review them and try again."
    case "users.privilegeChangeDenied":
      return error.problem?.detail ?? "This account change is not allowed."
    case "users.usernameTaken":
      return "That username is already in use. If you just created this account, find it in the account list."
    case "request.invalid":
      return "Check the highlighted fields."
    case "recovery.accountInactive":
      return "Activate the account before sending a password link."
    case "recovery.emailMissing":
      return "Add a recovery email before sending a password link."
    case "recovery.unavailable":
      return "Email password links are not set up on this system. Ask the system operator."
    case "recovery.deliveryFailed":
      return "The email could not be sent, so no link was left open. Try again later."
    case "client.networkError":
      return "The result could not be confirmed. Refresh the account to see whether the change was applied before trying again."
    default:
      return "The change could not be saved. Try again."
  }
}
