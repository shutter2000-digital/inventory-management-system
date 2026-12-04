import type { RouteObject } from "react-router"
import { LoadingState } from "@/components/shared/states"
import { AppRouteFallback, EntryRoute, NavigationError, PermissionRoute, ProtectedRoute, PublicAuthRoute, PublicNotFound, SessionRoot, StandardMaterialRoute } from "./route-guards"
import { permissions as p, supplierDetails } from "@/lib/auth/permissions"

const materialForm = async () => ({ Component: (await import("@/features/materials/material-form")).MaterialFormPage })
const supplierForm = async () => ({ Component: (await import("@/features/suppliers/supplier-form")).SupplierFormPage })
const optionForm = async () => ({ Component: (await import("@/features/catalogue/option-form")).OptionFormPage })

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
            { path: "materials", element: <PermissionRoute requirement={{ all: [p.materialsRead] }} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/materials/material-list")).MaterialListPage }) },
              { element: <StandardMaterialRoute />, children: [
                { path: "new", element: <PermissionRoute requirement={{ all: [p.materialsCreate] }} />, children: [
                  { index: true, handle: "Add material", lazy: materialForm },
                ] },
                { path: ":id", handle: "Material details",
                  lazy: async () => ({ Component: (await import("@/features/materials/material-detail")).MaterialDetailPage }) },
                { path: ":id/edit", element: <PermissionRoute requirement={{ all: [p.materialsUpdate] }} />, children: [
                  { index: true, handle: "Edit material", lazy: materialForm },
                ] },
              ] },
            ] },
            { path: "catalogue", element: <PermissionRoute requirement={{ all: [p.catalogueConfigure] }} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/catalogue/option-list")).OptionListPage }) },
              { path: ":kind/new", handle: "Add record", lazy: optionForm },
              { path: ":kind/:id", handle: "Record details",
                lazy: async () => ({ Component: (await import("@/features/catalogue/option-detail")).OptionDetailPage }) },
              { path: ":kind/:id/edit", handle: "Edit record", lazy: optionForm },
            ] },
            { path: "suppliers", element: <PermissionRoute requirement={{ all: [p.suppliersRead] }} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/suppliers/supplier-list")).SupplierListPage }) },
              { path: "new", element: <PermissionRoute requirement={{ all: [...supplierDetails, p.suppliersCreate] }} />, children: [
                { index: true, handle: "Add supplier", lazy: supplierForm },
              ] },
              { path: ":id", handle: "Supplier details",
                lazy: async () => ({ Component: (await import("@/features/suppliers/supplier-detail")).SupplierDetailPage }) },
              { path: ":id/edit", element: <PermissionRoute requirement={{ all: supplierDetails }} />, children: [
                { index: true, handle: "Edit supplier", lazy: supplierForm },
              ] },
            ] },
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
