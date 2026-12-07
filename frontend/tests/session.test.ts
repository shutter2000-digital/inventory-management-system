import { QueryClient } from "@tanstack/react-query"
import { describe, expect, it, vi } from "vitest"
import { ApiError } from "@/lib/api/client"
import { createAuthSession, protectedQueryKey } from "@/lib/auth/session"
import { administrator, deferred, operationalViewer } from "./fixtures/staff"

function setup() {
  const queries = new QueryClient()
  const api = {
    getCsrf: vi.fn(),
    refreshCsrf: vi.fn(),
    invalidateCsrf: vi.fn(),
    getCurrentSession: vi.fn(async () => administrator),
    login: vi.fn(async () => administrator),
    logout: vi.fn(async () => undefined),
    changePassword: vi.fn(async () => ({ requiresSignIn: true })),
    completeRecovery: vi.fn(async () => ({ requiresSignIn: true })),
  }
  const auth = createAuthSession(queries, api)
  return { auth, queries, api }
}

function identity(auth: ReturnType<typeof createAuthSession>) {
  const state = auth.getSnapshot()
  if (state.status !== "authenticated") throw new Error("Expected a confirmed staff session.")
  return state
}

describe("identity scoped state", () => {
  it("cancels obsolete protected reads and clears protected queries and mutations on confirmed logout", async () => {
    const { auth, queries, api } = setup()
    await auth.refresh()
    const { scope } = identity(auth)
    const cacheKey = protectedQueryKey(scope, "records")
    const late = deferred<string>()
    const captured = vi.fn()
    const request = queries.fetchQuery({
      queryKey: cacheKey,
      queryFn: ({ signal }) => {
        captured(signal)
        return late.promise
      },
    }).catch(() => undefined)
    const failedMutation = queries.getMutationCache().build(queries, { mutationKey: protectedQueryKey(scope, "update") })
    queries.setQueryData(["public", "unrelated"], "available")
    await auth.signOut()
    late.resolve("sensitive late result")
    await request
    expect(scope.signal.aborted).toBe(true)
    expect(captured.mock.calls[0][0].aborted).toBe(true)
    expect(queries.getQueryData(cacheKey)).toBeUndefined()
    expect(queries.getMutationCache().getAll()).not.toContain(failedMutation)
    expect(queries.getQueryData(["public", "unrelated"])).toBe("available")
    expect(auth.getSnapshot().status).toBe("anonymous")
    expect(api.logout).toHaveBeenCalledTimes(1)
  })

  it("changes the scope for permission loss and discards earlier identity errors", async () => {
    const { auth, queries, api } = setup()
    await auth.refresh()
    const before = identity(auth)
    const key = protectedQueryKey(before.scope, "secret")
    queries.setQueryData(key, ["synthetic"])
    api.getCurrentSession.mockResolvedValueOnce({ ...administrator, permissions: ["users.read"] })
    await auth.refresh()
    const after = identity(auth)
    expect(after.scope.generation).not.toBe(before.scope.generation)
    expect(queries.getQueryData(key)).toBeUndefined()
    expect(api.invalidateCsrf).toHaveBeenCalled()
    auth.handleProtectedError(new ApiError("old", "auth.required", 401), key)
    expect(auth.getSnapshot().status).toBe("authenticated")
  })

  it("purges protected state on forbidden data and distinguishes revocation from a network failure", async () => {
    const { auth, queries, api } = setup()
    await auth.refresh()
    const first = identity(auth)
    const forbiddenKey = protectedQueryKey(first.scope, "allowed-until-forbidden")
    queries.setQueryData(forbiddenKey, "synthetic")
    auth.handleProtectedError(new ApiError("forbidden", "auth.forbidden", 403), forbiddenKey)
    expect(auth.getSnapshot().status).toBe("checking")
    expect(queries.getQueryData(forbiddenKey)).toBeUndefined()
    await auth.refresh()
    expect(identity(auth).denied).toBe(true)
    auth.clearDenial()
    api.getCurrentSession.mockRejectedValueOnce(new ApiError("missing", "auth.required", 401))
    auth.handleProtectedError(new ApiError("missing", "auth.required", 401), protectedQueryKey(identity(auth).scope, "current"))
    await auth.refresh()
    expect(auth.getSnapshot().status).toBe("invalidated")
    api.getCurrentSession.mockRejectedValueOnce(new ApiError("offline", "client.networkError"))
    await auth.refresh()
    expect(auth.getSnapshot().status).toBe("unavailable")
  })

  it("ignores a superseded account read after a cross-tab invalidation", async () => {
    const { auth, api } = setup()
    const late = deferred<typeof administrator>()
    api.getCurrentSession.mockResolvedValueOnce(administrator).mockImplementationOnce(() => late.promise)
      .mockResolvedValueOnce(operationalViewer)
    await auth.refresh()
    const close = auth.watch()
    const sender = new BroadcastChannel("ims-auth-invalidation")
    try {
      expect(auth.getSnapshot().status).toBe("checking")
      sender.postMessage("session-changed")
      await vi.waitFor(() => expect(identity(auth).account.userId).toBe(operationalViewer.userId))
      late.resolve(administrator)
      await late.promise
      expect(identity(auth).account.userId).toBe(operationalViewer.userId)
      expect(api.invalidateCsrf).toHaveBeenCalled()
    } finally {
      sender.close()
      close()
    }
  })

  it("only accepts a confirmed logout when the logout response is lost", async () => {
    const { auth, api } = setup()
    await auth.refresh()
    api.logout.mockRejectedValueOnce(new ApiError("offline", "client.networkError"))
    api.getCurrentSession.mockRejectedValueOnce(new ApiError("missing", "auth.required", 401))
    await auth.signOut()
    expect(auth.getSnapshot()).toMatchObject({ status: "invalidated", notice: null })
    expect(api.logout).toHaveBeenCalledTimes(1)
  })
})
