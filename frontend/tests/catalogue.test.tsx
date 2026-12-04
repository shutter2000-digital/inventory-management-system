import { act, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router"
import { beforeEach, describe, expect, it, vi } from "vitest"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import type { SessionDto } from "@/lib/api/generated/types.gen"
import { zMaterialCategoryDto, zMaterialDto, zSupplierDto, zUnitOfMeasureDto } from "@/lib/api/generated/zod.gen"
import { permissions as p } from "@/lib/auth/permissions"
import { administrator, deferred, operationalViewer, problem } from "./fixtures/staff"

const date = "2026-12-04T11:15:00Z"
const timestamps = { createdAt: date, updatedAt: date, version: "0", active: true }
const category = zMaterialCategoryDto.parse({
  ...timestamps, id: "a7f3d112-4386-438a-b40a-5ce9fcff834b", code: "CLAD", name: "Cladding",
})
const unit = zUnitOfMeasureDto.parse({
  ...timestamps, id: "6ebecece-8f54-4c08-a80d-2e279bf1a1a2", code: "PCS", name: "Piece", symbol: "pc", precision: 0,
})
const material = zMaterialDto.parse({
  ...timestamps, id: "650a709b-fdef-43f4-810b-66faf076d95d", name: "Roller profile", code: "ROLLER",
  baseUnitId: unit.id, categoryId: category.id, unit, quantityPrecision: 0, lowStockThreshold: null,
  notes: null, openingEstablished: false,
})
const supplier = zSupplierDto.parse({
  ...timestamps, id: "d8630583-9b58-4153-9f15-5013c79fd96a", code: "SYN-1", name: "Synthetic supplier",
  contactName: "Synthetic Contact", phone: "+94 00 000 0000", email: "catalogue@example.test", notes: "Internal synthetic note",
})

const manager: SessionDto = {
  ...administrator, roles: ["FACTORY_MANAGER"],
  permissions: [p.materialsRead, p.materialsCreate, p.materialsUpdate, p.materialsArchive,
    p.catalogueConfigure, p.suppliersRead, p.suppliersCreate, p.suppliersUpdate, p.suppliersArchive],
}
const viewer: SessionDto = { ...operationalViewer, roles: ["STAFF_VIEWER"], permissions: [p.materialsRead, p.suppliersRead] }

function rows(items: unknown[], page = 1, totalCount = items.length, pageSize = 25) {
  return Response.json({ items, page, totalCount, pageSize })
}

type Handler = (url: URL, request: RequestInit) => Response | Promise<Response> | undefined
function renderCatalogue(path: string, account: SessionDto = manager, handle?: Handler) {
  const fetch = vi.fn(async (path: string, init: RequestInit) => {
    const url = new URL(path, window.location.origin)
    if (url.pathname === "/api/v1/auth/me") return Response.json(account)
    if (url.pathname === "/api/v1/auth/csrf") return Response.json({ requestToken: "synthetic-csrf" })
    const reply = handle?.(url, init)
    if (reply) return reply
    if (init.method) throw new Error("Unexpected test mutation.")
    switch (url.pathname) {
      case "/api/v1/materials": return rows(account.roles.length === 1 && account.roles[0] === "OPERATIONAL_VIEWER"
        ? [{ code: material.code, name: material.name, unit: unit.symbol }] : [material])
      case `/api/v1/materials/${material.id}`: return Response.json(material)
      case "/api/v1/categories": return rows([category])
      case `/api/v1/categories/${category.id}`: return Response.json(category)
      case "/api/v1/units": return rows([unit])
      case `/api/v1/units/${unit.id}`: return Response.json(unit)
      case "/api/v1/suppliers": return rows([supplier])
      case `/api/v1/suppliers/${supplier.id}`: return Response.json(supplier)
      default: throw new Error(`Unexpected fixture path ${url.pathname}`)
    }
  })
  vi.stubGlobal("fetch", fetch)
  const router = createMemoryRouter(routes, { initialEntries: [path] })
  render(<AppProviders><RouterProvider router={router} /></AppProviders>)
  return { router, fetch }
}

function fieldProblem(status: number, code: string, path: string, message: string) {
  return Response.json({
    status, code, title: "Synthetic problem", traceId: "synthetic", type: "about:blank", errors: [{ path, message, code }],
  }, { status, headers: { "Content-Type": "application/problem+json" } })
}

beforeEach(() => sessionStorage.clear())

describe("catalogue interactions", () => {
  it("uses bounded server pagination, search and sorting while keeping search out of the URL", async () => {
    const nextMaterial = { ...material, id: "370c1086-6347-47a4-aa88-fee7d3fdd8b9", name: "Second page profile" }
    const categoryLabel = deferred<Response>()
    const { router, fetch } = renderCatalogue("/app/materials?active=true&opening=pending", manager, (url) => {
      if (url.pathname === `/api/v1/categories/${category.id}`) return categoryLabel.promise
      if (url.pathname !== "/api/v1/materials") return
      const page = Number(url.searchParams.get("page"))
      return rows([page === 2 ? nextMaterial : material], page, 26)
    })
    const user = userEvent.setup()
    const row = await screen.findByRole("link", { name: material.name }, { timeout: 5000 })
    act(() => row.focus())
    categoryLabel.resolve(Response.json(category))
    expect(await screen.findByText(category.name)).toBeVisible()
    expect(row).toHaveFocus()
    expect(screen.getByText("Pending opening", { exact: true })).toBeVisible()
    await user.click(screen.getByRole("button", { name: "Next page" }))
    expect(await screen.findByRole("link", { name: nextMaterial.name })).toBeVisible()
    expect(router.state.location.search).toContain("page=2")
    await user.type(screen.getByRole("searchbox", { name: "Search materials" }), "Roller")
    await waitFor(() => expect(fetch.mock.calls.some(([path]) =>
      path.includes("search=Roller") && path.includes("page=1") && path.includes("openingStatus=pending"))).toBe(true))
    expect(router.state.location.search).not.toContain("Roller")
    await user.click(await screen.findByRole("button", { name: "Sort by code" }))
    await waitFor(() => expect(fetch.mock.calls.some(([path]) => path.includes("sort=code"))).toBe(true))
    await user.click(screen.getByRole("button", { name: "Clear filters" }))
    expect(router.state.location.search).toBe("")
  })

  it("shows a loading state and a separate empty catalogue state", async () => {
    const pending = deferred<Response>()
    renderCatalogue("/app/materials", manager, (url) => url.pathname === "/api/v1/materials" ? pending.promise : undefined)
    expect(await screen.findByRole("status", { name: /Loading materials/i })).toBeVisible()
    expect(screen.queryByRole("heading", { name: "No materials yet" })).not.toBeInTheDocument()
    pending.resolve(rows([]))
    expect(await screen.findByRole("heading", { name: "No materials yet" })).toBeVisible()
  })

  it("creates a material with an exact zero and rejects fractional thresholds on an integer unit", async () => {
    const send = vi.fn<(request: RequestInit) => Response>(() => Response.json({ ...material, lowStockThreshold: "0" }, { status: 201 }))
    renderCatalogue("/app/materials/new", manager, (url, request) => url.pathname === "/api/v1/materials" && request.method === "POST"
      ? send(request) : undefined)
    const user = userEvent.setup()
    await user.type(await screen.findByRole("textbox", { name: /Material code/ }), material.code)
    await user.type(screen.getByRole("textbox", { name: /Material name/ }), material.name)
    await user.click(screen.getByRole("button", { name: "Category" }))
    await user.click(await within(screen.getByRole("dialog", { name: "Choose category" })).findByRole("button", { name: /Cladding/ }))
    await user.click(screen.getByRole("button", { name: "Base unit" }))
    await user.click(await within(screen.getByRole("dialog", { name: "Choose base unit" })).findByRole("button", { name: /Piece/ }))
    const threshold = screen.getByRole("textbox", { name: /Low-stock threshold/ })
    await user.type(threshold, "0.25")
    await user.click(screen.getByRole("button", { name: "Create material" }))
    expect(await screen.findByText("Use a whole number for this material.")).toBeVisible()
    expect(send).not.toHaveBeenCalled()
    await user.clear(threshold)
    await user.type(threshold, "0")
    await user.click(screen.getByRole("button", { name: "Create material" }))
    await waitFor(() => expect(send).toHaveBeenCalledTimes(1))
    expect(JSON.parse(send.mock.calls[0][0].body as string)).toMatchObject({
      lowStockThreshold: "0", baseUnitId: unit.id, categoryId: category.id, quantityPrecision: 0,
    })
    expect(await screen.findByRole("heading", { name: material.name })).toBeVisible()
  })

  it("maps duplicate code errors and retains the edit until the latest revision is explicitly loaded", async () => {
    let current = material
    const send = vi.fn<(request: RequestInit) => Response>(() => {
      if (send.mock.calls.length === 1) return fieldProblem(409, "catalogue.duplicateCode", "code", "The code is in use.")
      current = { ...material, name: "Current authorised record", version: "1" }
      return problem(409, "resource.staleVersion")
    })
    renderCatalogue(`/app/materials/${material.id}/edit`, manager, (url, request) =>
      url.pathname === `/api/v1/materials/${material.id}`
        ? request.method === "PUT" ? send(request) : Response.json(current) : undefined)
    const user = userEvent.setup()
    const save = await screen.findByRole("button", { name: "Save changes" })
    await user.click(save)
    expect(await screen.findByText("The code is in use.")).toBeVisible()
    expect(screen.getByRole("textbox", { name: /Material code/ })).toHaveAccessibleDescription("The code is in use.")
    const name = screen.getByRole("textbox", { name: /Material name/ })
    await user.clear(name)
    await user.type(name, "Proposed edit")
    await user.click(save)
    expect(await screen.findByText("Review the latest record")).toBeVisible()
    expect(name).toHaveValue("Proposed edit")
    expect(JSON.parse(send.mock.calls[1][0].body as string).expectedVersion).toBe("0")
    await user.click(await screen.findByRole("button", { name: "Replace draft with latest values" }))
    expect(name).toHaveValue("Current authorised record")
  })

  it("explains referenced records after an archive confirmation and keeps the active record", async () => {
    const send = vi.fn<(request: RequestInit) => Response>(() => problem(409, "catalogue.archiveBlocked"))
    renderCatalogue(`/app/catalogue/categories/${category.id}`, manager, (url, request) =>
      url.pathname.endsWith("/archive") ? send(request) : undefined)
    const user = userEvent.setup()
    await user.click(await screen.findByRole("button", { name: "Archive" }))
    const dialog = screen.getByRole("alertdialog")
    await user.click(within(dialog).getByRole("button", { name: "Archive category" }))
    expect(await within(dialog).findByText(/Enter an archive reason/)).toBeVisible()
    expect(send).not.toHaveBeenCalled()
    await user.type(within(dialog).getByRole("textbox", { name: /Archive reason/ }), "Synthetic cleanup")
    await user.click(within(dialog).getByRole("button", { name: "Archive category" }))
    expect(await screen.findByText(/active references or unresolved dependencies/)).toBeVisible()
    expect(screen.getByText("Active", { exact: true })).toBeVisible()
    expect(JSON.parse(send.mock.calls[0][0].body as string)).toMatchObject({ expectedVersion: "0", reason: "Synthetic cleanup" })
  })

  it("validates category fields and creates a category through the configuration route", async () => {
    const send = vi.fn<(request: RequestInit) => Response>(() => Response.json(category, { status: 201 }))
    renderCatalogue("/app/catalogue/categories/new", manager, (url, request) =>
      url.pathname === "/api/v1/categories" && request.method === "POST" ? send(request) : undefined)
    const user = userEvent.setup()
    const code = await screen.findByRole("textbox", { name: /Category code/ })
    await user.click(screen.getByRole("button", { name: "Create category" }))
    expect(code).toHaveFocus()
    expect(code).toHaveAttribute("aria-invalid", "true")
    expect(send).not.toHaveBeenCalled()
    await user.type(code, category.code)
    await user.type(screen.getByRole("textbox", { name: /Category name/ }), category.name)
    await user.click(screen.getByRole("button", { name: "Create category" }))
    expect(await screen.findByRole("heading", { name: category.name })).toBeVisible()
    expect(JSON.parse(send.mock.calls[0][0].body as string)).toEqual({ code: category.code, name: category.name })
  })

  it("offers whole quantities through six decimal places and explains a unit history conflict", async () => {
    const send = vi.fn<(request: RequestInit) => Response>(() => problem(409, "catalogue.historyProtected"))
    renderCatalogue(`/app/catalogue/units/${unit.id}/edit`, manager, (url, request) =>
      url.pathname.endsWith(unit.id) && request.method === "PUT" ? send(request) : undefined)
    const user = userEvent.setup()
    const precision = await screen.findByRole("combobox", { name: "Maximum precision" })
    act(() => precision.focus())
    await user.keyboard("{Enter}")
    expect(await screen.findAllByRole("option")).toHaveLength(7)
    await user.keyboard("{End}{Enter}")
    expect(precision).toHaveTextContent("6 decimal places")
    await user.click(screen.getByRole("button", { name: "Save changes" }))
    expect(await screen.findByText("Recorded use protects this unit or quantity precision.")).toBeVisible()
    expect(JSON.parse(send.mock.calls[0][0].body as string)).toMatchObject({ precision: 6, expectedVersion: "0" })
  })

  it("keeps the historical base unit visible and locked after opening is established", async () => {
    renderCatalogue(`/app/materials/${material.id}/edit`, manager, (url) =>
      url.pathname.endsWith(material.id) ? Response.json({ ...material, openingEstablished: true }) : undefined)
    const baseUnit = await screen.findByRole("button", { name: "Base unit" })
    expect(baseUnit).toBeDisabled()
    expect(baseUnit).toHaveTextContent("Piece (pc)")
    expect(screen.getByRole("combobox", { name: "Quantity precision" })).toBeDisabled()
    expect(screen.getByRole("textbox", { name: /Material name/ })).toBeEnabled()
  })

  it("sends nullable supplier fields and maps duplicate codes to the code input", async () => {
    const saved = { ...supplier, contactName: null, phone: null, email: null, notes: null }
    const send = vi.fn<(request: RequestInit) => Response>()
      .mockImplementationOnce(() => fieldProblem(409, "catalogue.duplicateCode", "code", "Supplier code already exists."))
      .mockImplementationOnce(() => Response.json(saved, { status: 201 }))
    renderCatalogue("/app/suppliers/new", manager, (url, request) => {
      if (url.pathname === "/api/v1/suppliers" && request.method === "POST") return send(request)
      if (url.pathname.endsWith(supplier.id)) return Response.json(saved)
    })
    const user = userEvent.setup()
    const code = await screen.findByRole("textbox", { name: /Supplier code/ })
    await user.type(code, "EXISTING")
    await user.type(screen.getByRole("textbox", { name: /Supplier name/ }), saved.name)
    const submit = screen.getByRole("button", { name: "Create supplier" })
    await user.click(submit)
    expect(await screen.findByText("Supplier code already exists.")).toBeVisible()
    expect(code).toHaveFocus()
    await user.clear(code)
    await user.type(code, saved.code)
    await user.click(submit)
    expect(await screen.findByRole("heading", { name: saved.name })).toBeVisible()
    expect(JSON.parse(send.mock.calls[1][0].body as string)).toMatchObject({
      code: saved.code, contactName: null, phone: null, email: null, notes: null,
    })
  })

  it("denies inventory routes to the default System Administrator without starting catalogue reads", async () => {
    const { router, fetch } = renderCatalogue("/app/materials", administrator)
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
    await act(async () => { await router.navigate("/app/suppliers") })
    expect(screen.getByRole("heading", { name: "Access denied" })).toBeVisible()
    expect(fetch.mock.calls.map(([path]) => path)).toEqual(["/api/v1/auth/me"])
  })

  it("hides supplier details and actions when combined grants lack the detail scope", async () => {
    const restricted: SessionDto = { ...viewer, roles: ["STAFF_VIEWER", "OPERATIONAL_VIEWER"],
      permissions: [...viewer.permissions, p.suppliersCreate] }
    const { router, fetch } = renderCatalogue("/app/suppliers", restricted)
    const user = userEvent.setup()
    await user.click(await screen.findByRole("link", { name: supplier.name }))
    expect(await screen.findByRole("heading", { name: supplier.name })).toBeVisible()
    expect(screen.queryByText(supplier.contactName!)).not.toBeInTheDocument()
    expect(screen.queryByText(supplier.notes!)).not.toBeInTheDocument()
    expect(screen.queryByRole("link", { name: "Edit supplier" })).not.toBeInTheDocument()
    await act(async () => { await router.navigate("/app/suppliers/new") })
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
    await act(async () => { await router.navigate("/app/catalogue") })
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
    expect(fetch.mock.calls.map(([path]) => path)).not.toContain("/api/v1/categories")
  })

  it("projects only active lookup fields for Operational Viewer and blocks direct material details", async () => {
    const { router, fetch } = renderCatalogue("/app/materials?active=false&opening=established", operationalViewer)
    expect(await screen.findByText(material.name)).toBeVisible()
    const table = screen.getByRole("table", { name: "Materials" })
    expect(within(table).getAllByRole("columnheader")).toHaveLength(3)
    expect(within(table).getByText(unit.symbol)).toBeVisible()
    expect(screen.queryByRole("link", { name: "Add material" })).not.toBeInTheDocument()
    const list = fetch.mock.calls.find(([path]) => path.startsWith("/api/v1/materials?"))?.[0] ?? ""
    expect(list).not.toContain("active=")
    expect(list).not.toContain("openingStatus")
    await act(async () => { await router.navigate(`/app/materials/${material.id}`) })
    expect(await screen.findByRole("heading", { name: "Access denied" })).toBeVisible()
    expect(fetch.mock.calls.map(([path]) => path)).not.toContain(`/api/v1/materials/${material.id}`)
  })
})
