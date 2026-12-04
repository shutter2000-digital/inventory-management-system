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

export function useListFilters(restricted = false, materialOpeningFilter = false) {
  const [params, setParams] = useSearchParams()
  const [input, setInput] = useState("")
  const { search, waiting } = useDebouncedSearch(input)
  const pageValue = params.get("page") ?? ""
  const requestedPage = /^[1-9][0-9]*$/.test(pageValue) ? Math.min(Number(pageValue), maximumPage) : 1
  const sort: SortKey = params.get("sort") === "code" ? "code" : "name"
  const direction = params.get("direction") === "desc" ? "desc" as const : "asc" as const
  const active = restricted ? undefined : params.get("active")
  const opening = materialOpeningFilter ? params.get("opening") : undefined
  const openingStatus: "pending" | "established" | undefined = opening === "pending" || opening === "established" ? opening : undefined
  const query = {
    page: waiting ? 1 : requestedPage, pageSize, search, sort, direction,
    active: active === "true" ? true : active === "false" ? false : undefined,
    openingStatus,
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
    query, input, waiting, filtered: !!input.trim() || query.active !== undefined || !!query.openingStatus,
    updateInput(value: string) {
      setInput(value)
      write({ page: undefined }, true)
    },
    setPage: (page: number) => {
      if (Number.isInteger(page) && page > 0 && page <= maximumPage) write({ page: page === 1 ? undefined : String(page) })
    },
    setSort: (key: SortKey) => write({ sort: key, direction: key === sort && direction === "asc" ? "desc" : undefined, page: undefined }),
    setActive: (value: string) => write({ active: value === "all" ? undefined : value, page: undefined }),
    setOpening: (value: string) => write({ opening: value === "all" ? undefined : value, page: undefined }),
    resetPage: () => write({ page: undefined }, true),
    clear: () => {
      setInput("")
      write({ active: undefined, opening: undefined, sort: undefined, direction: undefined, page: undefined })
    },
  }
}

export type ListFilters = ReturnType<typeof useListFilters>
