import { pathSegment } from "@/lib/api/client"

export const usersPath = "/app/admin/users"
export const userPath = (userId: string) => `${usersPath}/${pathSegment(userId)}`
export const rolesViewPath = `${usersPath}?view=roles`
