import { Link, matchPath, NavLink, Outlet, useLocation, useMatches } from "react-router"
import { OperationStatusPanel } from "@/components/inventory/operation-status"
import { Brand } from "@/components/shared/brand"
import { PageContainer } from "@/components/shared/page-layout"
import { LoadingState } from "@/components/shared/states"
import {
  Breadcrumb, BreadcrumbItem, BreadcrumbLink, BreadcrumbList, BreadcrumbPage, BreadcrumbSeparator,
} from "@/components/ui/breadcrumb"
import { Separator } from "@/components/ui/separator"
import {
  Sidebar, SidebarContent, SidebarGroup, SidebarGroupContent, SidebarGroupLabel, SidebarHeader, SidebarInset,
  SidebarMenu, SidebarMenuButton, SidebarMenuItem, SidebarProvider, SidebarTrigger, useSidebar,
} from "@/components/ui/sidebar"
import { CredentialFeedback, SessionNotice } from "@/features/auth/credential-feedback"
import { useCredentialAction } from "@/features/auth/use-credential-action"
import type { SessionDto } from "@/lib/api/generated/types.gen"
import { useAuthSession } from "@/lib/auth/use-session"
import { canVisit, isDeniedDestination, navigation, visibleNavigation } from "@/lib/navigation/registry"
import { AccessDenied } from "../route-states"
import { AccountMenu } from "./account-menu"

function WorkspaceSidebar({ account }: { account: SessionDto }) {
  const { isMobile, setOpenMobile } = useSidebar()
  const { auth } = useAuthSession()
  const { pathname } = useLocation()
  return (
    <Sidebar collapsible="icon">
      <SidebarHeader className="h-14 justify-center border-b border-sidebar-border px-3 pr-12 md:pr-2 group-data-[collapsible=icon]:px-2">
        <Brand compact />
      </SidebarHeader>
      <SidebarContent>
        <nav aria-label="Primary navigation">
          {visibleNavigation(account).map(({ group, entries }) => (
            <SidebarGroup key={group}>
              <SidebarGroupLabel>{group}</SidebarGroupLabel>
              <SidebarGroupContent>
                <SidebarMenu>
                  {entries.map(({ id, route, label, icon: Icon }) => (
                    <SidebarMenuItem key={id}>
                      <SidebarMenuButton asChild isActive={!!matchPath({ path: route, end: route === "/app" }, pathname)}
                        tooltip={label} className="md:text-sm">
                        <NavLink to={route} end={route === "/app"} aria-label={label} onClick={() => {
                          auth.clearDenial()
                          if (isMobile) setOpenMobile(false)
                        }}>
                          <Icon aria-hidden="true" />
                          <span>{label}</span>
                        </NavLink>
                      </SidebarMenuButton>
                    </SidebarMenuItem>
                  ))}
                </SidebarMenu>
              </SidebarGroupContent>
            </SidebarGroup>
          ))}
        </nav>
      </SidebarContent>
    </Sidebar>
  )
}

export function AppShell() {
  const { auth, session } = useAuthSession()
  const { pathname } = useLocation()
  const matches = useMatches()
  const logout = useCredentialAction("sign-out")
  if (session.status !== "authenticated") return null

  const { account } = session
  const entry = navigation.find((item) => item.availability !== "planned" && canVisit(account, item)
    && matchPath({ path: item.route, end: item.route === "/app" }, pathname))
  const detail = matches.at(-1)?.handle
  const denied = session.denied || isDeniedDestination(account, pathname)
  const page = denied ? "Access denied" : typeof detail === "string" ? detail : entry?.label ?? "Page unavailable"
  const isWorkspace = entry?.route === "/app" && !session.denied

  return (
    <SidebarProvider>
      <a href="#main-content"
        className="sr-only focus:not-sr-only focus:fixed focus:top-2 focus:left-2 focus:z-60 focus:bg-background focus:px-3 focus:py-2">
        Skip to content
      </a>
      <WorkspaceSidebar account={account} />
      <SidebarInset className="min-w-0">
        <header className="sticky top-0 z-20 flex h-14 shrink-0 items-center gap-2 border-b bg-background px-3 sm:gap-3 sm:px-6">
          <SidebarTrigger aria-label="Toggle sidebar" className="size-9" />
          <Separator orientation="vertical" className="data-vertical:h-4 data-vertical:self-center" />
          <Breadcrumb className="min-w-0 flex-1">
            <BreadcrumbList className="flex-nowrap">
              {!isWorkspace && (
                <>
                  <BreadcrumbItem className="hidden sm:inline-flex">
                    <BreadcrumbLink asChild><Link to="/app" onClick={auth.clearDenial}>Workspace</Link></BreadcrumbLink>
                  </BreadcrumbItem>
                  <BreadcrumbSeparator className="hidden sm:block" />
                </>
              )}
              {entry && typeof detail === "string" && !denied && (
                <>
                  <BreadcrumbItem className="hidden sm:inline-flex">
                    <BreadcrumbLink asChild><Link to={entry.route}>{entry.label}</Link></BreadcrumbLink>
                  </BreadcrumbItem>
                  <BreadcrumbSeparator className="hidden sm:block" />
                </>
              )}
              <BreadcrumbItem className="min-w-0"><BreadcrumbPage className="truncate">{page}</BreadcrumbPage></BreadcrumbItem>
            </BreadcrumbList>
          </Breadcrumb>
          <AccountMenu account={account} pending={session.pending !== null}
            signOut={() => void logout.submit(auth.signOut)} />
        </header>
        <div id="main-content" tabIndex={-1} className="min-w-0 flex-1 bg-muted/45">
          <PageContainer>
            <SessionNotice />
            <CredentialFeedback action={logout} />
            {!session.pending && !session.denied && <OperationStatusPanel />}
            {session.pending ? <LoadingState label={session.pending === "sign-out" ? "Signing out…" : "Updating your session…"} />
              : session.denied ? <AccessDenied onReturn={auth.clearDenial} /> : <Outlet />}
          </PageContainer>
        </div>
      </SidebarInset>
    </SidebarProvider>
  )
}
