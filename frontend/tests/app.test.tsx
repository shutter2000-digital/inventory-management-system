import { render, screen, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { describe, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"

function renderApp(path = "/") {
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(
    <AppProviders>
      <RouterProvider router={router} />
    </AppProviders>,
  )
}

describe("foundation application", () => {
  it("renders the sidebar and checks the API from the system status page", async () => {
    const fetch = vi.fn().mockResolvedValue(Response.json({ status: "Healthy" }))
    vi.stubGlobal("fetch", fetch)

    renderApp()

    expect(within(screen.getByRole("main")).getByRole("heading", { name: "Inventory Management System" })).toBeVisible()
    const navigation = screen.getByRole("navigation", { name: "Primary navigation" })
    expect(within(navigation).getByRole("link", { name: "System status" })).toHaveAttribute("aria-current", "page")
    expect(await screen.findByText("API reachable")).toBeVisible()
    expect(fetch).toHaveBeenCalledWith("/health/live", expect.objectContaining({ credentials: "same-origin" }))

    const sidebarToggle = screen.getByRole("button", { name: "Toggle sidebar" })
    expect(sidebarToggle).toHaveAttribute("aria-expanded", "true")
    await userEvent.click(sidebarToggle)
    expect(sidebarToggle).toHaveAttribute("aria-expanded", "false")
    expect(within(navigation).getByRole("link", { name: "System status" })).toBeVisible()
  })

  it("shows loading, then a persistent API failure and allows refresh", async () => {
    const fetch = vi
      .fn()
      .mockResolvedValueOnce(Response.json({ title: "Unavailable" }, { status: 503 }))
      .mockResolvedValueOnce(Response.json({ status: "Healthy" }))
    vi.stubGlobal("fetch", fetch)

    renderApp()

    expect(screen.getByRole("status")).toHaveTextContent("Checking API connection")
    expect(screen.getByRole("button", { name: "Refresh" })).toBeDisabled()
    expect(await screen.findByRole("alert")).toHaveTextContent("API unavailable")

    await userEvent.click(screen.getByRole("button", { name: "Refresh" }))

    expect(await screen.findByText("API reachable")).toBeVisible()
    expect(screen.queryByRole("alert")).not.toBeInTheDocument()
    expect(fetch).toHaveBeenCalledTimes(2)
  })

  it("offers safe navigation from an unknown route", async () => {
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue(Response.json({ status: "Healthy" })))

    renderApp("/unavailable")

    expect(screen.getByRole("heading", { name: "Page unavailable" })).toBeVisible()
    await userEvent.click(screen.getByRole("link", { name: "Return to system status" }))
    expect(await screen.findByRole("heading", { name: "Inventory Management System" })).toBeVisible()
    expect(await screen.findByText("API reachable")).toBeVisible()
  })
})
