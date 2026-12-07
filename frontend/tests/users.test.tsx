import { act, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, describe, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import { usersList } from "@/features/users/api"
import type { RoleDto, SessionDto, UserDto } from "@/lib/api/generated/types.gen"
import { userPath, usersPath } from "@/lib/navigation/user-paths"
import { administrator, deferred, operationalViewer, problem } from "./fixtures/staff"

const at = "2026-12-06T05:30:00+00:00"
const admin: UserDto = {
  id: administrator.userId, username: administrator.username, displayName: administrator.displayName,
  isActive: true, mustChangePassword: false, roleCodes: ["SYSTEM_ADMIN"], createdAt: at, updatedAt: at, version: "1",
  enrollmentPending: false, recoveryEmailHint: null,
}
const manager: UserDto = {
  id: "33000000-0000-4000-8000-000000000002", username: "synthetic-manager", displayName: "Synthetic Manager",
  isActive: false, mustChangePassword: true, roleCodes: ["FACTORY_MANAGER"], createdAt: at, updatedAt: at, version: "4",
  enrollmentPending: false, recoveryEmailHint: null,
}
const viewer: UserDto = {
  id: "33000000-0000-4000-8000-000000000003", username: "synthetic-viewer", displayName: "Synthetic Viewer",
  isActive: true, mustChangePassword: false, roleCodes: ["STAFF_VIEWER"], createdAt: at, updatedAt: at, version: "2",
  enrollmentPending: false, recoveryEmailHint: "s•••@example.invalid",
}
const roles: RoleDto[] = [
  { code: "SYSTEM_ADMIN", displayName: "System Administrator", permissions: ["users.read", "users.roles.assign"] },
  { code: "FACTORY_MANAGER", displayName: "Factory Manager", permissions: ["materials.read"] },
]
const roleOnly: SessionDto = { ...administrator, permissions: ["users.roles.assign"] }
const reader: SessionDto = { ...administrator, permissions: ["users.read"] }

type Handler = (url: URL, request: RequestInit) => Response | Promise<Response> | undefined
const page = (items: unknown[], totalCount = items.length, current = 1) => Response.json({ items, page: current, pageSize: 25, totalCount })

function renderUsers(path: string, account: SessionDto = administrator, handle?: Handler) {
  const fetch = vi.fn(async (path: string, init: RequestInit = {}) => {
    const url = new URL(path, window.location.origin)
    const reply = handle?.(url, init)
    if (reply) return reply
    if (init.method && init.method !== "GET") throw new Error("Unexpected test mutation.")
    switch (url.pathname) {
      case "/api/v1/auth/me": return Response.json(account)
      case "/api/v1/auth/csrf": return Response.json({ requestToken: "synthetic-csrf" })
      case "/api/v1/users": return page([admin, manager])
      case `/api/v1/users/${admin.id}`: return Response.json(admin)
      case `/api/v1/users/${manager.id}`: return Response.json(manager)
      case `/api/v1/users/${viewer.id}`: return Response.json(viewer)
      case "/api/v1/roles": return Response.json(roles)
      default: throw new Error(`Unexpected fixture path ${url.pathname}`)
    }
  })
  vi.stubGlobal("fetch", fetch)
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return { fetch, router, user: userEvent.setup() }
}

const calls = (fetch: ReturnType<typeof vi.fn>, prefix: string) =>
  fetch.mock.calls.map(([path]) => String(path)).filter((path) => path.startsWith(prefix))

beforeEach(() => sessionStorage.clear())

// Route modules load lazily; allow the first query in each test time to settle when the suite runs in parallel.
const first = { timeout: 5000 }

describe("user administration reads", () => {
  it("lists accounts with role names, status and password flags, and offers a reader no account changes", async () => {
    renderUsers(usersPath, reader)
    expect(await screen.findByRole("link", { name: manager.username }, first)).toHaveAttribute("href", userPath(manager.id))
    const nav = screen.getByRole("navigation", { name: "Primary navigation" })
    expect(within(nav).getByRole("link", { name: "Users and roles" })).toBeVisible()
    const row = screen.getByRole("link", { name: manager.username }).closest("tr")!
    expect(await within(row).findByText("Factory Manager")).toBeVisible()
    expect(within(row).getByText("Inactive")).toBeVisible()
    expect(within(row).getByText("Password change required")).toBeVisible()
    const adminRow = screen.getByRole("link", { name: admin.username }).closest("tr")!
    expect(within(adminRow).getByText("Active")).toBeVisible()
    expect(within(adminRow).queryByText("Password change required")).toBeNull()
    for (const action of [/add|create|new/i, /deactivate|activate|disable/i, /reset/i, /assign|remove/i, /edit/i]) {
      expect(screen.queryByRole("button", { name: action })).toBeNull()
      expect(screen.queryByRole("link", { name: action })).toBeNull()
    }
  })

  it("sends bounded server paging, sorting, status filters and search without putting search in the URL", async () => {
    const { fetch, router, user } = renderUsers(`${usersPath}?active=false`, administrator, (url) => {
      if (url.pathname !== "/api/v1/users") return
      const current = Number(url.searchParams.get("page"))
      return page([current === 2 ? admin : manager], 26, current)
    })
    expect(await screen.findByRole("link", { name: manager.username }, first)).toBeVisible()
    expect(calls(fetch, "/api/v1/users?")[0]).toContain("active=false")
    await user.click(screen.getByRole("button", { name: "Next page" }))
    expect(await screen.findByRole("link", { name: admin.username })).toBeVisible()
    expect(router.state.location.search).toContain("page=2")
    await user.click(screen.getByRole("button", { name: "Sort by displayName" }))
    await waitFor(() => expect(calls(fetch, "/api/v1/users?").some((path) => path.includes("sort=displayName"))).toBe(true))
    await user.type(screen.getByRole("searchbox", { name: "Search accounts" }), "manager")
    await waitFor(() => expect(calls(fetch, "/api/v1/users?").some((path) =>
      path.includes("search=manager") && path.includes("page=1") && path.includes("active=false"))).toBe(true))
    expect(router.state.location.search).not.toContain("manager")
    await user.click(screen.getByRole("button", { name: "Clear filters" }))
    expect(router.state.location.search).toBe("")
  })

  it("moves from loading to a retryable error, then to a distinct empty state", async () => {
    const pending = deferred<Response>()
    let attempts = 0
    const { user } = renderUsers(usersPath, administrator, (url) => {
      if (url.pathname !== "/api/v1/users") return
      attempts += 1
      return attempts === 1 ? pending.promise : page([])
    })
    expect(await screen.findByRole("status", { name: /Loading staff accounts/i }, first)).toBeVisible()
    expect(screen.queryByRole("heading", { name: "No staff accounts yet" })).toBeNull()
    pending.resolve(problem(500, "server.unexpected"))
    expect(await screen.findByText("Could not load records")).toBeVisible()
    await user.click(screen.getByRole("button", { name: "Refresh" }))
    expect(await screen.findByRole("heading", { name: "No staff accounts yet" })).toBeVisible()
  })

  it("denies the page and its navigation entry without users.read, and never requests accounts", async () => {
    const { fetch } = renderUsers(usersPath, operationalViewer)
    expect(await screen.findByRole("heading", { name: "Access denied" }, first)).toBeVisible()
    const nav = screen.getByRole("navigation", { name: "Primary navigation" })
    expect(within(nav).queryByRole("link", { name: "Users and roles" })).toBeNull()
    expect(calls(fetch, "/api/v1/users")).toHaveLength(0)
  })

  it("denies an account that can only assign roles, because the account pages require users.read", async () => {
    const { fetch } = renderUsers(userPath(manager.id), roleOnly)
    expect(await screen.findByRole("heading", { name: "Access denied" }, first)).toBeVisible()
    expect(calls(fetch, "/api/v1/users")).toHaveLength(0)
  })

  it("clears account rows and shows access denied when the server revokes access mid-session", async () => {
    let revoked = false
    const { user } = renderUsers(usersPath, administrator, (url) => {
      if (url.pathname === "/api/v1/auth/me" && revoked) return Response.json(operationalViewer)
      if (url.pathname === "/api/v1/users" && revoked) return problem(403, "auth.forbidden")
    })
    expect(await screen.findByRole("link", { name: manager.username }, first)).toBeVisible()
    revoked = true
    await user.click(screen.getByRole("button", { name: "Refresh" }))
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
    expect(screen.queryByRole("link", { name: manager.username })).toBeNull()
    expect(screen.queryByRole("link", { name: "Users and roles" })).toBeNull()
  })

  it("retries a failed role catalogue, then lists role bundles and their permissions", async () => {
    let fail = true
    const { user, router } = renderUsers(`${usersPath}?view=roles`, administrator, (url) => {
      if (url.pathname === "/api/v1/roles" && fail) return problem(500, "server.unexpected")
    })
    expect(await screen.findByText("Could not load this record", undefined, first)).toBeVisible()
    fail = false
    await user.click(screen.getByRole("button", { name: "Try again" }))
    const bundles = await screen.findByRole("list", { name: "Role bundles" })
    expect(within(bundles).getByRole("heading", { name: "System Administrator" })).toBeVisible()
    const permissions = within(bundles).getByRole("list", { name: "System Administrator permissions" })
    expect(within(permissions).getByText("users.roles.assign")).toBeVisible()
    expect(within(bundles).getByText("1 permission")).toBeVisible()
    await user.click(screen.getByRole("tab", { name: "Accounts" }))
    expect(router.state.location.search).toBe("")
    expect(await screen.findByRole("link", { name: manager.username })).toBeVisible()
  })

  it("shows account details, marking only the signed-in administrator's own account", async () => {
    const { router } = renderUsers(userPath(admin.id))
    expect(await screen.findByRole("heading", { name: admin.displayName }, first)).toBeVisible()
    expect(screen.getByText("Your account")).toBeVisible()
    expect(await screen.findByText("System Administrator", { selector: "[data-slot=badge]" })).toBeVisible()
    expect(screen.getByText("No change required")).toBeVisible()
    await act(() => router.navigate(userPath(manager.id)))
    expect(await screen.findByRole("heading", { name: manager.displayName })).toBeVisible()
    expect(screen.queryByText("Your account")).toBeNull()
    expect(screen.getByText("Inactive")).toBeVisible()
    expect(screen.getByText("Password change required")).toBeVisible()
    expect(screen.getByRole("link", { name: "Back to users" })).toHaveAttribute("href", usersPath)
  })

  it("treats malformed and missing account references as unavailable", async () => {
    const missing = "33000000-0000-4000-8000-000000000099"
    const { fetch, router } = renderUsers(`${usersPath}/not-a-uuid`, administrator, (url) =>
      url.pathname === `/api/v1/users/${missing}` ? problem(404, "users.notFound") : undefined)
    expect(await screen.findByRole("heading", { name: "Page unavailable" }, first)).toBeVisible()
    expect(calls(fetch, "/api/v1/users/")).toHaveLength(0)
    await act(() => router.navigate(userPath(missing)))
    expect(await screen.findByRole("heading", { name: "Page unavailable" })).toBeVisible()
    expect(calls(fetch, "/api/v1/users/")).toEqual([`/api/v1/users/${missing}`])
  })
})

describe("account response handling", () => {
  it("drops fields outside the reviewed account projection before caching", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => Response.json({
      items: [{ ...manager, passwordHash: "synthetic-hash", securityStamp: "synthetic-stamp", email: "person@example.test" }],
      page: 1, pageSize: 25, totalCount: 1,
    })))
    const options = usersList({ userId: administrator.userId, generation: 1, signal: new AbortController().signal },
      { page: 1, pageSize: 25 })
    const result = await options.queryFn!({ signal: new AbortController().signal } as never)
    expect(Object.keys(result.items[0]).sort()).toEqual(Object.keys(manager).sort())
    expect(JSON.stringify(result)).not.toMatch(/synthetic-hash|synthetic-stamp|example\.test/)
  })
})

function denial(status: number, code: string, detail?: string, errors?: { path: string; code: string; message: string }[]) {
  return Response.json({ type: "about:blank", title: "Synthetic", status, code, traceId: "synthetic-trace", detail, errors },
    { status, headers: { "Content-Type": "application/problem+json" } })
}

const body = (init: RequestInit) => JSON.parse(String(init.body)) as Record<string, unknown>

describe("account changes", () => {
  it("creates an inactive account without a password and opens it, validating fields before sending", async () => {
    const created: UserDto = { ...viewer, id: "33000000-0000-4000-8000-000000000010", username: "synthetic.new",
      displayName: "Synthetic New", isActive: false, mustChangePassword: true, roleCodes: [], version: "1", enrollmentPending: true }
    const sent: RequestInit[] = []
    const { user, router } = renderUsers(usersPath, administrator, (url, init) => {
      if (url.pathname === "/api/v1/users" && init.method === "POST") {
        sent.push(init)
        return Response.json(created, { status: 201 })
      }
      if (url.pathname === `/api/v1/users/${created.id}`) return Response.json(created)
    })
    await user.click(await screen.findByRole("button", { name: "Create account" }, first))
    const dialog = await screen.findByRole("dialog", { name: "Create account" })
    await user.type(within(dialog).getByRole("textbox", { name: /Username/ }), "person@example.invalid")
    await user.click(within(dialog).getByRole("button", { name: "Create account" }))
    expect(within(dialog).getByText(/starting with a letter or digit/)).toBeVisible()
    expect(within(dialog).getByText("Enter a display name of up to 200 characters.")).toBeVisible()
    expect(sent).toHaveLength(0)

    await user.clear(within(dialog).getByRole("textbox", { name: /Username/ }))
    await user.type(within(dialog).getByRole("textbox", { name: /Username/ }), "synthetic.new")
    await user.type(within(dialog).getByRole("textbox", { name: /Display name/ }), "  Synthetic New ")
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic onboarding")
    await user.click(within(dialog).getByRole("button", { name: "Create account" }))
    expect(await screen.findByRole("heading", { name: "Synthetic New" })).toBeVisible()
    expect(router.state.location.pathname).toBe(userPath(created.id))
    expect(screen.getByText("Awaiting enrollment")).toBeVisible()
    expect(body(sent[0])).toEqual({ username: "synthetic.new", displayName: "Synthetic New", reason: "Synthetic onboarding", email: null })
    expect(new Headers(sent[0].headers).get("X-CSRF-Token")).toBe("synthetic-csrf")
    expect(new Headers(sent[0].headers).has("Idempotency-Key")).toBe(false)
  })

  it("explains a taken username on its field", async () => {
    const { user } = renderUsers(usersPath, administrator, (url, init) => url.pathname === "/api/v1/users" && init.method === "POST"
      ? denial(409, "users.usernameTaken", undefined, [{ path: "username", code: "users.usernameTaken", message: "Choose a different username." }])
      : undefined)
    await user.click(await screen.findByRole("button", { name: "Create account" }, first))
    const dialog = await screen.findByRole("dialog", { name: "Create account" })
    await user.type(within(dialog).getByRole("textbox", { name: /Username/ }), "synthetic-manager")
    await user.type(within(dialog).getByRole("textbox", { name: /Display name/ }), "Synthetic")
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic")
    await user.click(within(dialog).getByRole("button", { name: "Create account" }))
    expect(await within(dialog).findByText("Choose a different username.")).toBeVisible()
  })

  it("deactivates another account at the version it showed, requiring a reason", async () => {
    let current = viewer
    const sent: RequestInit[] = []
    const { user } = renderUsers(userPath(viewer.id), administrator, (url, init) => {
      if (url.pathname === `/api/v1/users/${viewer.id}/set-status`) {
        sent.push(init)
        current = { ...viewer, isActive: false, version: "3" }
        return Response.json(current)
      }
      if (url.pathname === `/api/v1/users/${viewer.id}`) return Response.json(current)
    })
    await user.click(await screen.findByRole("button", { name: "Deactivate account" }, first))
    const dialog = await screen.findByRole("alertdialog", { name: "Deactivate account?" })
    expect(within(dialog).getByText(/signed out everywhere/)).toBeVisible()
    await user.click(within(dialog).getByRole("button", { name: "Deactivate account" }))
    expect(within(dialog).getByText("Enter a reason of up to 500 characters.")).toBeVisible()
    expect(sent).toHaveLength(0)
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic leaver")
    await user.click(within(dialog).getByRole("button", { name: "Deactivate account" }))
    expect(await screen.findByRole("button", { name: "Activate account" })).toBeVisible()
    expect(screen.getByText("Inactive")).toBeVisible()
    expect(body(sent[0])).toEqual({ isActive: false, reason: "Synthetic leaver", expectedVersion: "2" })
    expect(sent[0].method).toBe("POST")
  })

  it("reports a stale account and reloads it instead of retrying", async () => {
    let posts = 0
    const { fetch, user } = renderUsers(userPath(viewer.id), administrator, (url) => {
      if (url.pathname === `/api/v1/users/${viewer.id}/set-status`) {
        posts += 1
        return denial(409, "resource.staleVersion")
      }
    })
    await user.click(await screen.findByRole("button", { name: "Deactivate account" }, first))
    const dialog = await screen.findByRole("alertdialog")
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic")
    const reads = calls(fetch, `/api/v1/users/${viewer.id}`).length
    await user.click(within(dialog).getByRole("button", { name: "Deactivate account" }))
    expect(await screen.findByText(/changed after you opened it/)).toBeVisible()
    await waitFor(() => expect(calls(fetch, `/api/v1/users/${viewer.id}`).length).toBeGreaterThan(reads))
    expect(posts).toBe(1)
  })

  it("shows why a role change was refused without treating it as lost access", async () => {
    const sent: RequestInit[] = []
    const { user } = renderUsers(userPath(viewer.id), administrator, (url, init) => {
      if (url.pathname === `/api/v1/users/${viewer.id}/roles`) {
        sent.push(init)
        return denial(403, "users.privilegeChangeDenied",
          "Granting a business role needs verified approval evidence, which is not configured.")
      }
    })
    await user.click(await screen.findByRole("button", { name: "Change roles" }, first))
    const dialog = await screen.findByRole("dialog", { name: "Change roles" })
    const save = within(dialog).getByRole("button", { name: "Save roles" })
    expect(save).toBeDisabled()
    await user.click(await within(dialog).findByRole("checkbox", { name: /Factory Manager/ }))
    await user.type(within(dialog).getByRole("textbox", { name: /Approval reference/ }), "SYNTHETIC-7")
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic promotion")
    await user.click(save)
    expect(await screen.findByText(/needs verified approval evidence/)).toBeVisible()
    expect(screen.getByRole("heading", { name: viewer.displayName })).toBeVisible()
    expect(screen.queryByRole("heading", { name: "Access denied" })).toBeNull()
    expect(sent[0].method).toBe("PUT")
    expect(body(sent[0])).toEqual({ roleCodes: ["FACTORY_MANAGER", "STAFF_VIEWER"], reason: "Synthetic promotion",
      expectedVersion: "2", authorizationReference: "SYNTHETIC-7" })
  })

  it("offers no changes on the administrator's own account or to a reader without write grants", async () => {
    const { router } = renderUsers(userPath(admin.id))
    expect(await screen.findByRole("heading", { name: admin.displayName }, first)).toBeVisible()
    expect(screen.getByText(/cannot change your own roles, status or recovery email/)).toBeVisible()
    for (const name of ["Deactivate account", "Activate account", "Change roles", "Recovery email", "Send reset link", "Send setup link"])
      expect(screen.queryByRole("button", { name })).toBeNull()
    await act(() => router.navigate(userPath(viewer.id)))
    expect(await screen.findByRole("button", { name: "Deactivate account" })).toBeVisible()
  })

  it("hides change controls from a reader", async () => {
    renderUsers(userPath(viewer.id), reader)
    expect(await screen.findByRole("heading", { name: viewer.displayName }, first)).toBeVisible()
    for (const name of ["Deactivate account", "Change roles", "Create account", "Recovery email", "Send reset link"])
      expect(screen.queryByRole("button", { name })).toBeNull()
  })
})

describe("password links", () => {
  it("sends a reset link to the masked recovery email with a reason, without replaying it", async () => {
    const sent: RequestInit[] = []
    const { user } = renderUsers(userPath(viewer.id), administrator, (url, init) => {
      if (url.pathname === `/api/v1/users/${viewer.id}/password-reset`) {
        sent.push(init)
        return Response.json({ purpose: "reset", expiresAt: "2026-12-06T06:30:00+00:00" }, { status: 202 })
      }
    })
    expect(await screen.findByText("s•••@example.invalid", undefined, first)).toBeVisible()
    await user.click(await screen.findByRole("button", { name: "Send reset link" }))
    const dialog = await screen.findByRole("alertdialog", { name: "Send reset link?" })
    expect(within(dialog).getByText(/current password keeps working/)).toBeVisible()
    await user.click(within(dialog).getByRole("button", { name: "Send reset link" }))
    expect(sent).toHaveLength(0)
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic forgotten password")
    await user.click(within(dialog).getByRole("button", { name: "Send reset link" }))
    expect(await screen.findByText("Reset link sent")).toBeVisible()
    expect(sent).toHaveLength(1)
    expect(sent[0].method).toBe("POST")
    expect(body(sent[0])).toEqual({ reason: "Synthetic forgotten password" })
    expect(new Headers(sent[0].headers).get("X-CSRF-Token")).toBe("synthetic-csrf")
  })

  it("explains when email links are not configured", async () => {
    const { user } = renderUsers(userPath(viewer.id), administrator, (url) =>
      url.pathname === `/api/v1/users/${viewer.id}/password-reset` ? denial(503, "recovery.unavailable") : undefined)
    await user.click(await screen.findByRole("button", { name: "Send reset link" }, first))
    const dialog = await screen.findByRole("alertdialog")
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic")
    await user.click(within(dialog).getByRole("button", { name: "Send reset link" }))
    expect(await screen.findByText(/not set up on this system/)).toBeVisible()
    expect(screen.queryByRole("heading", { name: "Access denied" })).toBeNull()
  })

  it("offers no link without a recovery email, and sets one at the version shown", async () => {
    let current: UserDto = { ...viewer, recoveryEmailHint: null }
    const sent: RequestInit[] = []
    const { user } = renderUsers(userPath(viewer.id), administrator, (url, init) => {
      if (url.pathname === `/api/v1/users/${viewer.id}/email`) {
        sent.push(init)
        current = { ...viewer, recoveryEmailHint: "n•••@example.invalid", version: "3" }
        return Response.json(current)
      }
      if (url.pathname === `/api/v1/users/${viewer.id}`) return Response.json(current)
    })
    expect(await screen.findByText(/Add a recovery email to send/, undefined, first)).toBeVisible()
    expect(screen.queryByRole("button", { name: "Send reset link" })).toBeNull()
    await user.click(screen.getByRole("button", { name: "Recovery email" }))
    const dialog = await screen.findByRole("dialog", { name: "Recovery email" })
    await user.type(within(dialog).getByRole("textbox", { name: /New recovery email/ }), "Name <new@example.invalid>")
    await user.type(within(dialog).getByRole("textbox", { name: /Reason/ }), "Synthetic contact update")
    await user.click(within(dialog).getByRole("button", { name: "Save email" }))
    expect(within(dialog).getByText(/Enter one email address/)).toBeVisible()
    expect(sent).toHaveLength(0)
    await user.clear(within(dialog).getByRole("textbox", { name: /New recovery email/ }))
    await user.type(within(dialog).getByRole("textbox", { name: /New recovery email/ }), " new@example.invalid ")
    await user.click(within(dialog).getByRole("button", { name: "Save email" }))
    expect(await screen.findByRole("button", { name: "Send reset link" })).toBeVisible()
    expect(sent[0].method).toBe("PUT")
    expect(body(sent[0])).toEqual({ email: "new@example.invalid", reason: "Synthetic contact update", expectedVersion: "2" })
  })
})

describe("password link page", () => {
  const token = "A".repeat(43)

  it("removes the secret from the address, then sets the password once", async () => {
    const sent: RequestInit[] = []
    const { user, router } = renderUsers(`/recover#token=${token}`, administrator, (url, init) => {
      if (url.pathname === "/api/v1/auth/complete-recovery") {
        sent.push(init)
        return Response.json({ requiresSignIn: true })
      }
    })
    expect(await screen.findByRole("heading", { name: "Choose your password" }, first)).toBeVisible()
    await waitFor(() => expect(router.state.location.hash).toBe(""))
    await user.type(screen.getByLabelText("New password", { selector: "input" }), "short")
    await user.click(screen.getByRole("button", { name: "Save password" }))
    expect(screen.getByText("Check the password requirements.")).toBeVisible()
    expect(sent).toHaveLength(0)
    await user.clear(screen.getByLabelText("New password", { selector: "input" }))
    await user.type(screen.getByLabelText("New password", { selector: "input" }), "Synthetic-Passphrase-2026!")
    await user.type(screen.getByLabelText("Confirm new password", { selector: "input" }), "Synthetic-Passphrase-2026!")
    await user.click(screen.getByRole("button", { name: "Save password" }))
    expect(await screen.findByRole("heading", { name: "Password saved" })).toBeVisible()
    expect(body(sent[0])).toEqual({ token, newPassword: "Synthetic-Passphrase-2026!" })
    expect(new Headers(sent[0].headers).get("X-CSRF-Token")).toBe("synthetic-csrf")
  })

  it("explains an expired or used link", async () => {
    const { user } = renderUsers(`/recover#token=${token}`, administrator, (url) =>
      url.pathname === "/api/v1/auth/complete-recovery" ? denial(400, "recovery.invalidToken") : undefined)
    await user.type(await screen.findByLabelText("New password", { selector: "input" }, first), "Synthetic-Passphrase-2026!")
    await user.type(screen.getByLabelText("Confirm new password", { selector: "input" }), "Synthetic-Passphrase-2026!")
    await user.click(screen.getByRole("button", { name: "Save password" }))
    expect(await screen.findByText("This link has expired or was already used.")).toBeVisible()
  })

  it("refuses a missing or malformed link without a request", async () => {
    const { fetch } = renderUsers("/recover#token=not-a-token")
    expect(await screen.findByRole("heading", { name: "Link not recognised" }, first)).toBeVisible()
    expect(calls(fetch, "/api/v1/auth/complete-recovery")).toHaveLength(0)
  })
})
