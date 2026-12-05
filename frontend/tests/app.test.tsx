import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { describe, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import type { SessionDto } from "@/lib/api/generated/types.gen"
import { administrator, deferred, operationalViewer, problem } from "./fixtures/staff"

const temporary = "Synthetic!Temp123!"
const changed = "Synthetic!Changed123!"

function mockApi(account: SessionDto | null = null) {
  const api: {
    account: SessionDto | null
    session: () => Promise<Response>
    login: (request?: RequestInit) => Promise<Response>
    logout: () => Promise<Response>
    changePassword: (request?: RequestInit) => Promise<Response>
  } = {
    account,
    session: () => Promise.resolve(api.account ? Response.json(api.account) : problem(401, "auth.required")),
    login: async () => {
      api.account = administrator
      return Response.json(api.account)
    },
    logout: async (): Promise<Response> => {
      api.account = null
      return new Response(null, { status: 204 })
    },
    changePassword: async () => {
      api.account = null
      return Response.json({ requiresSignIn: true })
    },
  }
  const fetch = vi.fn(async (path: string, request?: RequestInit) => {
    switch (path) {
      case "/api/v1/auth/me": return api.session()
      case "/api/v1/auth/csrf": return Response.json({ requestToken: "synthetic-token" })
      case "/api/v1/auth/login": return api.login(request)
      case "/api/v1/auth/logout": return api.logout()
      case "/api/v1/auth/change-password": return api.changePassword(request)
      case "/health/live": return Response.json({ status: "Healthy" })
      default: throw new Error("Unexpected fixture route.")
    }
  })
  vi.stubGlobal("fetch", fetch)
  return { api, fetch, count: (name: string) => fetch.mock.calls.filter(([path]) => path === "/api/v1/auth/" + name).length }
}

function renderApp(path = "/") {
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return router
}

async function loginForm() {
  await screen.findByRole("heading", { name: "Staff sign in" })
  return {
    username: screen.getByRole("textbox", { name: "Username" }),
    password: screen.getByLabelText("Password", { selector: "input" }),
    submit: screen.getByRole("button", { name: /^Sign in$/ }),
  }
}

async function enterCredentials(password = temporary) {
  const user = userEvent.setup()
  const form = await loginForm()
  await user.type(form.username, "synthetic-admin")
  await user.type(form.password, password)
  return { user, form }
}

describe("staff authentication and protected navigation", () => {
  it("waits for session verification before showing login or protected content", async () => {
    const { api } = mockApi()
    const verify = deferred<Response>()
    api.session = () => verify.promise
    const router = renderApp("/app/account")
    expect(await screen.findByText("Verifying your session…")).toBeVisible()
    expect(screen.queryByRole("heading", { name: "My account" })).not.toBeInTheDocument()
    expect(screen.queryByRole("heading", { name: "Staff sign in" })).not.toBeInTheDocument()

    verify.resolve(problem(401, "auth.required"))
    await loginForm()
    expect(router.state.location.pathname).toBe("/login")
  })

  it("validates required username and password and provides an accessible visibility toggle", async () => {
    const { count } = mockApi()
    renderApp()
    const user = userEvent.setup()
    const form = await loginForm()
    await user.click(form.submit)
    expect(await screen.findByText("Enter your username.")).toBeVisible()
    expect(screen.getByText("Enter your password.")).toBeVisible()
    expect(form.username).toHaveFocus()
    expect(count("login")).toBe(0)
    expect(form.username).toHaveAttribute("autocomplete", "username")
    await user.click(screen.getByRole("button", { name: "Show password" }))
    expect(form.password).toHaveAttribute("type", "text")
    await user.click(screen.getByRole("button", { name: "Hide password" }))
    expect(form.password).toHaveAttribute("type", "password")
  })

  it("submits the generated username payload once and restores a permitted direct URL", async () => {
    const { api, count } = mockApi()
    const response = deferred<Response>()
    const send = vi.fn(() => response.promise)
    api.login = send
    const router = renderApp("/app/account")
    const { user, form } = await enterCredentials()
    await user.click(form.submit)
    const pending = await screen.findByRole("button", { name: "Signing in…" })
    expect(pending).toBeDisabled()
    fireEvent.submit(pending.closest("form")!)
    expect(count("login")).toBe(1)
    expect(send).toHaveBeenCalledWith(expect.objectContaining({ body: JSON.stringify({
      username: administrator.username, password: temporary,
    }) }))
    api.account = administrator
    response.resolve(Response.json(administrator))
    expect(await screen.findByRole("heading", { name: "My account" })).toBeVisible()
    expect(router.state.location.pathname).toBe("/app/account")
    expect(count("me")).toBe(2)
  })

  it.each([
    [401, "auth.invalidCredentials", "Username or password is incorrect."],
    [429, "auth.rateLimited", "Try again in 30 seconds."],
  ])("handles %i credential failure without revealing internal problem text", async (status, code, message) => {
    const { api, count } = mockApi()
    api.login = () => Promise.resolve(problem(status, code, { "Retry-After": "30" }))
    renderApp()
    const { user, form } = await enterCredentials()
    await user.click(form.submit)
    expect(await screen.findByText(message)).toBeVisible()
    expect(screen.queryByText("Private example detail")).not.toBeInTheDocument()
    expect(form.password).toHaveValue("")
    expect(count("login")).toBe(1)
  })

  it("refreshes a failed CSRF token explicitly without resending credentials", async () => {
    const { api, count } = mockApi()
    api.login = () => Promise.resolve(problem(400, "csrf.invalid"))
    renderApp()
    const { user, form } = await enterCredentials()
    await user.click(form.submit)
    expect(await screen.findByText("Refresh form security.")).toBeVisible()
    expect(form.submit).toBeDisabled()
    await user.click(screen.getByRole("button", { name: "Refresh form security" }))
    expect(await screen.findByText("Form security refreshed. Submit again when ready.")).toBeVisible()
    expect(count("csrf")).toBe(2)
    expect(count("login")).toBe(1)
    expect(form.submit).toBeEnabled()
  })

  it("recovers a lost sign-in response by reading the current session", async () => {
    const { api, count } = mockApi()
    api.login = async () => {
      api.account = administrator
      throw new TypeError("synthetic reset")
    }
    renderApp("/login?returnTo=https%3A%2F%2Fexample.invalid%2F")
    const { user, form } = await enterCredentials()
    await user.click(form.submit)
    expect(await screen.findByRole("heading", { name: "Welcome, Synthetic Administrator" })).toBeVisible()
    expect(count("login")).toBe(1)
    expect(count("me")).toBe(2)
  })

  it("keeps a failed session check recoverable without asserting logout", async () => {
    const { api } = mockApi(administrator)
    api.session = () => Promise.reject(new TypeError("synthetic network outage"))
    renderApp("/app/account")
    expect(await screen.findByRole("heading", { name: "Session unavailable" })).toBeVisible()
    expect(screen.queryByRole("heading", { name: "My account" })).not.toBeInTheDocument()
    expect(screen.queryByRole("heading", { name: "Staff sign in" })).not.toBeInTheDocument()
    api.session = () => Promise.resolve(Response.json(administrator))
    await userEvent.click(screen.getByRole("button", { name: "Check session" }))
    expect(await screen.findByRole("heading", { name: "My account" })).toBeVisible()
  })

  it("restricts mandatory password change, validates confirmation, and requires a new sign-in", async () => {
    const { api, count } = mockApi({ ...administrator, mustChangePassword: true, permissions: [] })
    const submit = vi.fn(api.changePassword)
    api.changePassword = submit
    const router = renderApp("/app/account")
    const user = userEvent.setup()
    expect(await screen.findByRole("heading", { name: "Set a new password" })).toBeVisible()
    expect(screen.queryByRole("navigation", { name: "Primary navigation" })).not.toBeInTheDocument()
    await user.type(screen.getByLabelText("Current password", { selector: "input" }), temporary)
    await user.type(screen.getByLabelText("New password", { exact: true, selector: "input" }), changed)
    await user.type(screen.getByLabelText("Confirm new password", { selector: "input" }), "Mismatch")
    await user.click(screen.getByRole("button", { name: "Save password" }))
    expect(await screen.findByText("Enter the same new password.")).toBeVisible()
    expect(count("change-password")).toBe(0)
    const confirmation = screen.getByLabelText("Confirm new password", { selector: "input" })
    await user.clear(confirmation)
    await user.type(confirmation, changed)
    await user.click(screen.getByRole("button", { name: "Save password" }))
    expect(await screen.findByText("Password changed. Sign in with your new password.")).toBeVisible()
    expect(router.state.location.pathname).toBe("/login")
    expect(submit).toHaveBeenCalledWith(expect.objectContaining({ body: JSON.stringify({
      currentPassword: temporary, newPassword: changed,
    }) }))
    expect(count("login")).toBe(0)
    const login = await enterCredentials(changed)
    await login.user.click(login.form.submit)
    expect(await screen.findByRole("heading", { name: "Welcome, Synthetic Administrator" })).toBeVisible()
  })

  it("denies an administrator direct business access and omits unavailable groups", async () => {
    mockApi(administrator)
    renderApp("/app/inventory/balances/anything")
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
    const nav = screen.getByRole("navigation", { name: "Primary navigation" })
    expect(within(nav).queryByText("Operations")).not.toBeInTheDocument()
    expect(within(nav).queryByRole("link", { name: "Users and roles" })).not.toBeInTheDocument()
    expect(within(nav).getByRole("link", { name: "My account" })).toBeVisible()
  })

  it("uses restricted lookup copy and hides unavailable operational and reporting links", async () => {
    mockApi(operationalViewer)
    renderApp("/app")
    expect(await screen.findByRole("heading", { name: "Material lookup" })).toBeVisible()
    expect(screen.getByText(/active material names, codes and base units/)).toBeVisible()
    expect(screen.getByRole("link", { name: "Materials" })).toBeVisible()
    expect(screen.queryByRole("link", { name: "Suppliers" })).not.toBeInTheDocument()
    expect(screen.getByRole("link", { name: "Stock balances" })).toBeVisible()
    expect(screen.getByRole("link", { name: "Check stock availability" })).toBeVisible()
    expect(screen.queryByRole("link", { name: "Stock movements" })).not.toBeInTheDocument()
  })

  it("only claims logout after a confirmed response or absent server session", async () => {
    const { api, count } = mockApi(administrator)
    api.logout = () => Promise.reject(new TypeError("synthetic network outage"))
    const router = renderApp("/app/account")
    const user = userEvent.setup()
    await screen.findByRole("heading", { name: "My account" })
    await user.click(screen.getByRole("button", { name: "Account menu" }))
    await user.click(await screen.findByRole("menuitem", { name: "Sign out" }))
    expect(await screen.findByText(/Sign-out could not be confirmed/)).toBeVisible()
    expect(router.state.location.pathname).toBe("/app/account")
    expect(count("logout")).toBe(1)
    api.logout = async () => {
      api.account = null
      return new Response(null, { status: 204 })
    }
    await user.click(screen.getByRole("button", { name: "Account menu" }))
    await user.click(await screen.findByRole("menuitem", { name: "Sign out" }))
    await loginForm()
    await act(async () => { await router.navigate(-1) })
    await waitFor(() => expect(screen.queryByRole("heading", { name: "My account" })).not.toBeInTheDocument())
  })

  it("offers safe navigation from an unknown route", async () => {
    mockApi()
    renderApp("/signup")
    expect(await screen.findByRole("heading", { name: "Page unavailable" })).toBeVisible()
    await userEvent.click(screen.getByRole("link", { name: "Return to sign in" }))
    await loginForm()
  })

  it("restores keyboard focus when the development confirmation is dismissed", async () => {
    mockApi(administrator)
    renderApp("/app/design-system")
    const user = userEvent.setup()
    const trigger = await screen.findByRole("button", { name: "Open example confirmation" })
    trigger.focus()
    await user.keyboard("{Enter}")
    const dialog = await screen.findByRole("alertdialog", { name: "Discard the example?" })
    expect(within(dialog).getByRole("button", { name: "Cancel" })).toHaveFocus()
    await user.keyboard("{Escape}")
    await waitFor(() => expect(dialog).not.toBeInTheDocument())
    expect(trigger).toHaveFocus()
  })
})
