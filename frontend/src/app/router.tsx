import type { RouteObject } from "react-router"
import { LoadingState } from "@/components/shared/states"
import { AppRouteFallback, EntryRoute, NavigationError, ProtectedRoute, PublicAuthRoute, PublicNotFound, SessionRoot } from "./route-guards"

export const routes: RouteObject[] = [
  {
    element: <SessionRoot />,
    errorElement: <NavigationError />,
    hydrateFallbackElement: <main className="p-6"><LoadingState label="Loading the application…" /></main>,
    children: [
      { index: true, element: <EntryRoute /> },
      { element: <PublicAuthRoute />, children: [
        { path: "login", lazy: async () => ({ Component: (await import("@/features/auth/login-page")).LoginPage }) },
      ] },
      { path: "app/change-password", element: <ProtectedRoute passwordChange />, children: [
        { index: true, lazy: async () => ({ Component: (await import("@/features/auth/change-password-page")).ChangePasswordPage }) },
      ] },
      { path: "app", element: <ProtectedRoute />, children: [
        {
          lazy: async () => ({ Component: (await import("./layouts/app-shell")).AppShell }),
          children: [
            { index: true, lazy: async () => ({ Component: (await import("./workspace-page")).WorkspacePage }) },
            { path: "account", lazy: async () => ({ Component: (await import("@/features/auth/account-page")).AccountPage }) },
            ...(import.meta.env.DEV ? [
              { path: "system-status", lazy: async () => ({ Component: (await import("./system-status-page")).SystemStatusPage }) },
              { path: "design-system", lazy: async () => ({ Component: (await import("./design-system-page")).DesignSystemPage }) },
            ] : []),
            { path: "*", element: <AppRouteFallback /> },
          ],
        },
      ] },
      { path: "*", element: <PublicNotFound /> },
    ],
  },
]
