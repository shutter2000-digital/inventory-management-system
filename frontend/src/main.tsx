import { StrictMode } from "react"
import { createRoot } from "react-dom/client"
import { createBrowserRouter, RouterProvider } from "react-router"
import { AppProviders } from "@/app/providers"
import { routes } from "@/app/router"
import "./index.css"

const root = document.getElementById("root")
if (!root) throw new Error("Application root is missing.")

const router = createBrowserRouter(routes)

createRoot(root).render(
  <StrictMode>
    <AppProviders>
      <RouterProvider router={router} />
    </AppProviders>
  </StrictMode>,
)
