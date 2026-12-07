import type { QueryClient, QueryKey } from "@tanstack/react-query"
import { createAuthClient } from "@/lib/api/auth-client"
import { ApiError } from "@/lib/api/client"
import type { ChangePasswordRequest, CompleteRecoveryRequest, LoginRequest, SessionDto } from "@/lib/api/generated/types.gen"

type AuthClient = ReturnType<typeof createAuthClient>
type CredentialOperation = "sign-in" | "sign-out" | "password-change"
type Notice = { tone: "success" | "warning"; message: string }
type Status = "checking" | "anonymous" | "authenticated" | "password-required" | "unavailable" | "invalidated"

export interface IdentityScope {
  userId: string
  generation: number
  signal: AbortSignal
}

export type SessionState = ({ status: Exclude<Status, "authenticated" | "password-required"> }
  | { status: "authenticated" | "password-required"; account: SessionDto; scope: IdentityScope }) & {
  pending: CredentialOperation | null
  notice: Notice | null
  denied: boolean
}

const sessionKey = ["auth", "session"] as const
const protectedKey = ["protected"] as const
const focusInterval = 30_000
const sessionTimeout = 10_000

export function protectedQueryKey(scope: IdentityScope, ...parts: readonly unknown[]) {
  return [...protectedKey, scope.userId, scope.generation, ...parts] as const
}

function authority(account: SessionDto) {
  return JSON.stringify([account.userId, account.mustChangePassword,
    [...account.roles].sort(), [...account.permissions].sort()])
}

function sessionMissing(error: unknown) {
  return error instanceof ApiError && error.status === 401 && error.code === "auth.required"
}

function needsConfirmation(error: unknown) {
  if (!(error instanceof ApiError) || error.status === undefined || error.status >= 500) return true
  return sessionMissing(error) || error.status === 403 || error.code === "client.invalidResponse"
}

const uncertainty: Record<CredentialOperation, Notice> = {
  "sign-in": { tone: "warning", message: "Sign-in could not be confirmed. Check your session before trying again." },
  "sign-out": { tone: "warning", message: "Sign-out could not be confirmed. Check your session before leaving this device." },
  "password-change": { tone: "warning", message: "The password change could not be confirmed. Check your session before trying again." },
}

export function createAuthSession(queries: QueryClient, client: AuthClient = createAuthClient()) {
  const observers = new Set<() => void>()
  let state: SessionState = { status: "checking", pending: null, notice: null, denied: false }
  let current: { scope: IdentityScope; signature: string; controller: AbortController } | undefined
  let generation = 0
  let checkId = 0
  let check: Promise<void> | undefined
  let hadSession = false
  let lastCheck = -Infinity
  let externalChange = false
  let channel: BroadcastChannel | undefined

  function publish(next: SessionState) {
    state = next
    for (const notify of observers) notify()
  }

  function clearProtected() {
    current?.controller.abort()
    current = undefined
    void queries.cancelQueries({ queryKey: protectedKey })
    queries.removeQueries({ queryKey: protectedKey })
    const mutations = queries.getMutationCache()
    for (const mutation of mutations.findAll({ mutationKey: protectedKey })) mutations.remove(mutation)
  }

  function cancelCheck() {
    checkId++
    check = undefined
    void queries.cancelQueries({ queryKey: sessionKey })
  }

  function confirmAccount(account: SessionDto) {
    const signature = authority(account)
    if (current?.signature !== signature) {
      if (current) client.invalidateCsrf()
      clearProtected()
      const controller = new AbortController()
      current = {
        signature, controller,
        scope: { userId: account.userId, generation: ++generation, signal: controller.signal },
      }
    }
    hadSession = true
    publish({
      ...state, account, scope: current.scope,
      status: account.mustChangePassword ? "password-required" : "authenticated",
    })
  }

  function confirmAnonymous(invalidated: boolean, notice: Notice | null) {
    clearProtected()
    hadSession = false
    publish({ status: invalidated ? "invalidated" : "anonymous", pending: state.pending, notice, denied: false })
  }

  function verify() {
    if (check) return check
    const id = ++checkId
    const key = [...sessionKey, id]
    lastCheck = Date.now()
    publish({ status: "checking", pending: state.pending, notice: state.notice, denied: state.denied })
    check = queries.fetchQuery({
      queryKey: key,
      queryFn: ({ signal }) => client.getCurrentSession(AbortSignal.any([signal, AbortSignal.timeout(sessionTimeout)])),
      networkMode: "always",
      retry: false,
    }).then((session) => {
      if (id === checkId) confirmAccount(session)
    }).catch((error: unknown) => {
      if (id !== checkId) return
      client.invalidateCsrf()
      if (sessionMissing(error)) {
        confirmAnonymous(hadSession, state.notice ?? (hadSession
          ? { tone: "warning", message: "Your session ended. Sign in to continue." } : null))
        return
      }
      clearProtected()
      publish({ status: "unavailable", pending: state.pending, notice: state.notice, denied: false })
    }).finally(() => {
      queries.removeQueries({ queryKey: key, exact: true })
      if (id === checkId) check = undefined
    })
    return check
  }

  function externalInvalidation() {
    if (state.pending) {
      externalChange = true
      return
    }
    cancelCheck()
    clearProtected()
    client.invalidateCsrf()
    publish({ status: "checking", pending: null, notice: null, denied: false })
    void verify()
  }

  async function run(operation: CredentialOperation, send: () => Promise<unknown>) {
    if (state.pending) throw new ApiError("An authentication change is in progress.", "client.authTransition")
    const canSignIn = state.status === "anonymous" || state.status === "invalidated"
    const canManage = state.status === "authenticated" || state.status === "password-required"
    if (!(operation === "sign-in" ? canSignIn : canManage)) {
      throw new ApiError("Verify your session first.", "client.invalidResponse")
    }
    cancelCheck()
    publish({ ...state, pending: operation, notice: null })
    try {
      try {
        await send()
      } catch (error) {
        if (!needsConfirmation(error)) throw error
        clearProtected()
        publish({ status: "checking", pending: operation, notice: uncertainty[operation], denied: false })
        await verify()
        if ((operation === "sign-in" && (state.status === "authenticated" || state.status === "password-required"))
          || (operation === "sign-out" && (state.status === "anonymous" || state.status === "invalidated"))) {
          publish({ ...state, notice: null })
        }
        channel?.postMessage("session-changed")
        return
      }

      clearProtected()
      if (operation === "sign-in") {
        publish({ status: "checking", pending: operation, notice: null, denied: false })
        await verify()
      } else {
        confirmAnonymous(false, operation === "password-change"
          ? { tone: "success", message: "Password changed. Sign in with your new password." } : null)
      }
      channel?.postMessage("session-changed")
    } finally {
      publish({ ...state, pending: null })
      if (externalChange) {
        externalChange = false
        externalInvalidation()
      }
    }
  }

  function handleProtectedError(error: unknown, key: QueryKey | undefined) {
    if (!(error instanceof ApiError) || (error.status !== 401 && error.status !== 403)
      || !current || key?.[0] !== protectedKey[0]
      || key[1] !== current.scope.userId || key[2] !== current.scope.generation) return

    if (state.pending) {
      externalChange = true
      return
    }
    cancelCheck()
    clearProtected()
    client.invalidateCsrf()
    publish({
      status: "checking", pending: null, notice: null,
      denied: error.status === 403 && error.code !== "auth.passwordChangeRequired",
    })
    void verify()
  }

  function watch() {
    function recheckOnFocus() {
      if (document.visibilityState === "visible" && !state.pending && Date.now() - lastCheck >= focusInterval) {
        void verify()
      }
    }
    function recheckFromHistory(event: PageTransitionEvent) {
      if (event.persisted) externalInvalidation()
    }
    function acceptSignal(event: MessageEvent<unknown>) {
      if (event.data === "session-changed") externalInvalidation()
    }
    if (typeof BroadcastChannel !== "undefined") {
      channel = new BroadcastChannel("ims-auth-invalidation")
      channel.addEventListener("message", acceptSignal)
    }
    window.addEventListener("focus", recheckOnFocus)
    window.addEventListener("pageshow", recheckFromHistory)
    document.addEventListener("visibilitychange", recheckOnFocus)
    void verify()
    return () => {
      channel?.close()
      channel = undefined
      window.removeEventListener("focus", recheckOnFocus)
      window.removeEventListener("pageshow", recheckFromHistory)
      document.removeEventListener("visibilitychange", recheckOnFocus)
    }
  }

  return {
    subscribe(notify: () => void) {
      observers.add(notify)
      return () => { observers.delete(notify) }
    },
    getSnapshot: () => state,
    watch,
    refresh: () => state.pending ? undefined : verify(),
    getCsrf: (signal?: AbortSignal) => client.getCsrf(signal),
    refreshCsrf: (signal?: AbortSignal) => client.refreshCsrf(signal),
    invalidateCsrf: () => client.invalidateCsrf(),
    clearDenial: () => { if (state.denied) publish({ ...state, denied: false }) },
    handleProtectedError,
    signIn: (body: LoginRequest) => run("sign-in", () => client.login(body)),
    signOut: () => run("sign-out", () => client.logout()),
    changePassword: (body: ChangePasswordRequest) => run("password-change", async () => {
      const result = await client.changePassword(body)
      if (!result.requiresSignIn) throw new ApiError("Unexpected password change result.", "client.invalidResponse")
    }),
    /** Redeems an emailed password link. The server signs this browser out, so the session is checked again. */
    completeRecovery: async (body: CompleteRecoveryRequest) => {
      if (state.pending) throw new ApiError("An authentication change is in progress.", "client.authTransition")
      const result = await client.completeRecovery(body)
      if (!result.requiresSignIn) throw new ApiError("Unexpected password link result.", "client.invalidResponse")
      clearProtected()
      channel?.postMessage("session-changed")
      void verify()
    },
  }
}

export type AuthSession = ReturnType<typeof createAuthSession>
