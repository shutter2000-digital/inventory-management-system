import { useEffect, useState } from "react"
import { useSearchParams } from "react-router"

export const pageSize = 25
export const maximumPage = Math.floor(100_000 / pageSize) + 1
export type SortKey = "name" | "code"

export function useDebouncedSearch(input: string) {
  const normalized = input.trim().normalize("NFC").slice(0, 128)
  const [search, setSearch] = useState(normalized)
  useEffect(() => {
    const timer = window.setTimeout(() => setSearch(normalized), 300)
    return () => window.clearTimeout(timer)
  }, [normalized])
  return { search: search || undefined, waiting: search !== normalized }
}

export function usePagedList<S extends string>(sortKeys: readonly [S, ...S[]], defaultDirection: "asc" | "desc" = "asc") {
  const [params, setParams] = useSearchParams()
  const [input, setInput] = useState("")
  const { search, waiting } = useDebouncedSearch(input)
  const pageValue = params.get("page") ?? ""
  const requestedPage = /^[1-9][0-9]*$/.test(pageValue) ? Math.min(Number(pageValue), maximumPage) : 1
  const sort = sortKeys.find((key) => key === params.get("sort")) ?? sortKeys[0]
  const order = params.get("direction")
  const direction = order === "asc" || order === "desc" ? order : defaultDirection
  const query = {
    page: waiting ? 1 : requestedPage, pageSize, search, sort, direction,
  }

  function write(patch: Record<string, string | undefined>, replace = false) {
    const next = new URLSearchParams(params)
    for (const [key, value] of Object.entries(patch)) {
      if (value) next.set(key, value)
      else next.delete(key)
    }
    if (next.toString() !== params.toString()) setParams(next, { replace })
  }

  return {
    query, params, write, input, waiting, filtered: !!input.trim(),
    updateInput(value: string) {
      setInput(value)
      write({ page: undefined }, true)
    },
    setPage: (page: number) => {
      if (Number.isInteger(page) && page > 0 && page <= maximumPage) write({ page: page === 1 ? undefined : String(page) })
    },
    setSort: (key: string) => {
      if (!sortKeys.some((allowed) => allowed === key)) return
      const next = key === sort ? direction === "asc" ? "desc" : "asc" : defaultDirection
      write({ sort: key, direction: next === defaultDirection ? undefined : next, page: undefined })
    },
    setFilter: (key: string, value: string) => write({ [key]: value === "all" ? undefined : value, page: undefined }),
    resetPage: () => write({ page: undefined }, true),
    clear: (extra: Record<string, undefined> = {}) => {
      setInput("")
      write({ ...extra, sort: undefined, direction: undefined, page: undefined })
    },
  }
}

export function useListFilters(restricted = false, materialOpeningFilter = false) {
  const filters = usePagedList<SortKey>(["name", "code"])
  const rawActive = restricted ? undefined : filters.params.get("active")
  const active = rawActive === "true" ? true : rawActive === "false" ? false : undefined
  const opening = materialOpeningFilter ? filters.params.get("opening") : undefined
  const openingStatus: "pending" | "established" | undefined = opening === "pending" || opening === "established" ? opening : undefined
  return {
    ...filters,
    query: { ...filters.query, active, openingStatus },
    filtered: filters.filtered || active !== undefined || !!openingStatus,
    setActive: (value: string) => filters.setFilter("active", value),
    setOpening: (value: string) => filters.setFilter("opening", value),
    clear: () => filters.clear({ active: undefined, opening: undefined }),
  }
}

export type ListFilters = ReturnType<typeof useListFilters>
