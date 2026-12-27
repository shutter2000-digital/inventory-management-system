import { fileURLToPath } from "node:url"
import tailwindcss from "@tailwindcss/vite"
import react from "@vitejs/plugin-react"
import { loadEnv } from "vite"
import { defineConfig } from "vitest/config"

export default defineConfig(({ mode }) => {
  const { VITE_API_PROXY_TARGET } = loadEnv(mode, process.cwd(), "VITE_API_PROXY_TARGET")
  const target = VITE_API_PROXY_TARGET || "http://127.0.0.1:5080"

  return {
    plugins: [react(), tailwindcss()],
    resolve: {
      alias: { "@": fileURLToPath(new URL("./src", import.meta.url)) },
    },
    server: {
      host: "127.0.0.1",
      port: 5173,
      strictPort: true,
      proxy: {
        "^/api(?:/|$)": { target },
        "^/health/live$": { target },
      },
    },
    test: {
      environment: "jsdom",
      // Keep the full DOM suites within the existing timeouts on shared build hosts.
      maxWorkers: 3,
      setupFiles: ["./tests/setup.ts"],
      include: ["tests/**/*.test.{ts,tsx}"],
      unstubGlobals: true,
    },
  }
})
