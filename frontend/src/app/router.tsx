import { Link, type RouteObject } from "react-router"
import { AppShell } from "@/app/layouts/app-shell"
import { SystemStatusPage } from "@/app/system-status-page"
import { EmptyState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"

export const routes: RouteObject[] = [
  {
    element: <AppShell />,
    children: [
      { index: true, element: <SystemStatusPage /> },
      {
        path: "*",
        element: (
          <EmptyState title="Page unavailable" description="Check the address or return to system status.">
            <Button asChild variant="outline">
              <Link to="/">Return to system status</Link>
            </Button>
          </EmptyState>
        ),
      },
    ],
  },
]
