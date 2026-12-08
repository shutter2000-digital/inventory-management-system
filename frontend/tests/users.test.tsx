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
}
const manager: UserDto = {
  id: "33000000-0000-4000-8000-000000000002", username: "synthetic-manager", displayName: "Synthetic Manager",
  isActive: false, mustChangePassword: true, roleCodes: ["FACTORY_MANAGER"], createdAt: at, updatedAt: at, version: "4",
}
const roles: RoleDto[] = [
  { code: "SYSTEM_ADMIN", displayName: "System Administrator", permissions: ["users.read", "users.roles.assign"] },
  { code: "FACTORY_MANAGER", displayName: "Factory Manager", permissions: ["materials.read"] },
]
const roleOnly: SessionDto = { ...administrator, permissions: ["users.roles.assign"] }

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

it("creates an inactive account through the shared CSRF and operation key flow", async () => {
  let request: RequestInit | undefined
  const { user, router } = renderUsers(usersPath, administrator, (url, init) => {
    if (url.pathname !== "/api/v1/users" || init.method !== "POST") return
    request = init
    return Response.json(manager, { status: 201 })
  })
  await user.click(await screen.findByRole("button", { name: "Create account" }, first))
  const dialog = screen.getByRole("dialog", { name: "Create account" })
  await user.type(within(dialog).getByRole("textbox", { name: "Username" }), manager.username)
  await user.type(within(dialog).getByRole("textbox", { name: "Display name" }), manager.displayName)
  await user.type(within(dialog).getByRole("textbox", { name: "Reason" }), "Approved staff record")
  await user.click(within(dialog).getByRole("button", { name: "Confirm create account" }))
  await waitFor(() => expect(router.state.location.pathname).toBe(userPath(manager.id)))
  const headers = new Headers(request?.headers)
  expect(headers.get("X-CSRF-Token")).toBe("synthetic-csrf")
  expect(headers.get("Idempotency-Key")).toMatch(/^[0-9a-f-]{36}$/i)
  expect(JSON.parse(String(request?.body))).toEqual({ username: manager.username, displayName: manager.displayName, reason: "Approved staff record" })
}, 15_000)

it("submits the reviewed version and requires a fresh review after a stale result", async () => {
  const attempts: unknown[] = []
  const { user } = renderUsers(userPath(manager.id), administrator, (url, init) => {
    if (url.pathname !== "/api/v1/users/" + manager.id + "/set-status" || init.method !== "POST") return
    attempts.push(JSON.parse(String(init.body)))
    return problem(409, "resource.staleVersion")
  })
  await user.click(await screen.findByRole("button", { name: "Activate account" }, first))
  const dialog = screen.getByRole("dialog", { name: "Activate account" })
  await user.type(within(dialog).getByRole("textbox", { name: "Reason" }), "Staff returned")
  await user.click(within(dialog).getByRole("button", { name: "Confirm activate account" }))
  expect(await within(dialog).findByText(/review the refreshed account/)).toBeVisible()
  expect(within(dialog).getByRole("button", { name: "Confirm activate account" })).toBeDisabled()
  expect(attempts).toEqual([{ isActive: true, expectedVersion: manager.version, reason: "Staff returned" }])
}, 15_000)

// Route modules load lazily; allow the first query in each test time to settle when the suite runs in parallel.
const first = { timeout: 5000 }

describe("user administration", () => {
  it("lists accounts with role names, status and password flags, and offers no account changes", async () => {
    renderUsers(usersPath, { ...administrator, permissions: ["users.read"] })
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
    expect(screen.queryByRole("button", { name: /change roles|reset password/i })).not.toBeInTheDocument()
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
