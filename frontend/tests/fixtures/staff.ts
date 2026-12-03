import type { SessionDto } from "@/lib/api/generated/types.gen"

export const administrator: SessionDto = {
  userId: "15114472-5c41-4ebb-927f-dc49942544e6",
  username: "synthetic-admin",
  displayName: "Synthetic Administrator",
  mustChangePassword: false,
  roles: ["SYSTEM_ADMIN"],
  permissions: ["users.read", "users.create", "users.status.manage", "users.roles.assign",
    "users.password.reset", "audit.security.read"],
}

export const operationalViewer: SessionDto = {
  ...administrator,
  userId: "637ffd30-5464-488a-96d8-a23ec966c109",
  username: "synthetic-viewer",
  displayName: "Synthetic Viewer",
  roles: ["OPERATIONAL_VIEWER"],
  permissions: ["materials.read", "stock.balance.read"],
}

export function problem(status: number, code: string, headers?: HeadersInit) {
  const responseHeaders = new Headers(headers)
  responseHeaders.set("Content-Type", "application/problem+json")
  return Response.json({ type: "about:blank", title: "Private example detail", status, code, traceId: "synthetic-trace" },
    { status, headers: responseHeaders })
}

export function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((complete) => { resolve = complete })
  return { promise, resolve }
}
