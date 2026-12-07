import "@testing-library/jest-dom/vitest"
import { cleanup } from "@testing-library/react"
import { afterEach, beforeEach, vi } from "vitest"

// jsdom has no scrolling layout, and Radix Select scrolls the focused option into view.
HTMLElement.prototype.scrollIntoView ??= vi.fn()

beforeEach(() => {
  // Checkbox uses ResizeObserver to size its form input. Browser tests cover real layout.
  vi.stubGlobal("ResizeObserver", class {
    observe = vi.fn()
    unobserve = vi.fn()
    disconnect = vi.fn()
  })
  vi.stubGlobal(
    "matchMedia",
    vi.fn((query: string) => ({
      media: query,
      matches: false,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
    })),
  )
})

afterEach(cleanup)
