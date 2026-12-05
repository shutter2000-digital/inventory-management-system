import { pathSegment } from "@/lib/api/client"

export const balancesPath = "/app/inventory/balances"
export const receivePath = "/app/inventory/receive"
export const movementsPath = "/app/inventory/movements"
export const openingPath = "/app/opening-stock"

export const balancePath = (id: string) => `${balancesPath}/${pathSegment(id)}`
export const movementPath = (id: string) => `${movementsPath}/${pathSegment(id)}`
export const postingPath = (id: string) => `${movementsPath}/postings/${pathSegment(id)}`
export const batchPath = (id: string) => `${openingPath}/${pathSegment(id)}`
