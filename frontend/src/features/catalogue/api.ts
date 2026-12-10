import { queryOptions, type QueryClient } from "@tanstack/react-query"
import type { z } from "zod"
import { apiRequest, pathSegment } from "@/lib/api/client"
import type { BusinessCommand } from "@/lib/api/business-operations"
import type {
  ListMaterialsData, MaterialCategoryDto, MaterialDto, OperationReference, SupplierDto, UnitOfMeasureDto,
} from "@/lib/api/generated/types.gen"
import {
  zMaterialCategoryDto, zMaterialDto, zPageResponseOfMaterialCategoryDto, zPageResponseOfMaterialDto,
  zListMaterialsResponse, zPageResponseOfSupplierDto, zPageResponseOfUnitOfMeasureDto,
  zSupplierDto, zUnitOfMeasureDto,
} from "@/lib/api/generated/zod.gen"
import {
  canReadExceptionalClosure, canReadJobReduction, canReadWasteReplacement, canReadPostIssueWaste, canReadReceiptCorrections, canReadStockHistory, canReadWriteOffs, hasPermission, hasStandardMaterialScope, meetsRequirement, openingAccess, permissions as p,
} from "@/lib/auth/permissions"
import { protectedQueryKey, type IdentityScope, type SessionState } from "@/lib/auth/session"
import { batchPath, movementPath, postingPath } from "@/lib/navigation/inventory-paths"
import { exceptionalClosurePath, jobOverrunPath, jobPath, jobReductionPath, wasteReplacementPath } from "@/lib/navigation/job-paths"
import { adjustmentPath, countPath, receiptCorrectionPath, wasteRequestPath, writeOffPath } from "@/lib/navigation/reconciliation-paths"
import { userPath } from "@/lib/navigation/user-paths"

type CatalogueRecords = {
  materials: MaterialDto
  categories: MaterialCategoryDto
  units: UnitOfMeasureDto
  suppliers: SupplierDto
}
export type CatalogueKind = keyof CatalogueRecords
export type CatalogueRecord = CatalogueRecords[CatalogueKind]
export type CatalogueRecordFor<K extends CatalogueKind> = CatalogueRecords[K]
export type ListQuery = NonNullable<ListMaterialsData["query"]>
type CataloguePage<T> = { items: T[]; page: number; pageSize: number; totalCount: number }
type Mutation = "create" | "update" | "archive"

const resources: { [K in CatalogueKind]: {
  path: `/api/v1/${string}`
  reference: string
  actions: Record<Mutation, string>
  detail: z.ZodType<CatalogueRecords[K]>
  page: z.ZodType<CataloguePage<CatalogueRecords[K]>>
} } = {
  materials: { path: "/api/v1/materials", reference: "material",
    actions: { create: "CreateMaterial", update: "UpdateMaterial", archive: "ArchiveMaterial" },
    detail: zMaterialDto, page: zPageResponseOfMaterialDto },
  categories: { path: "/api/v1/categories", reference: "material_category",
    actions: { create: "CreateMaterialCategory", update: "UpdateMaterialCategory", archive: "ArchiveMaterialCategory" },
    detail: zMaterialCategoryDto, page: zPageResponseOfMaterialCategoryDto },
  units: { path: "/api/v1/units", reference: "unit_of_measure",
    actions: { create: "CreateUnitOfMeasure", update: "UpdateUnitOfMeasure", archive: "ArchiveUnitOfMeasure" },
    detail: zUnitOfMeasureDto, page: zPageResponseOfUnitOfMeasureDto },
  suppliers: { path: "/api/v1/suppliers", reference: "supplier",
    actions: { create: "CreateSupplier", update: "UpdateSupplier", archive: "ArchiveSupplier" },
    detail: zSupplierDto, page: zPageResponseOfSupplierDto },
}

export function catalogueList<K extends CatalogueKind>(scope: IdentityScope, kind: K, query: ListQuery) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "catalogue", kind, "list", query),
    queryFn: ({ signal }) => apiRequest(resources[kind].path, resources[kind].page, {
      query, signal: AbortSignal.any([scope.signal, signal]),
    }),
    staleTime: 30_000,
  })
}

export function materialLookupList(scope: IdentityScope, query: Pick<ListQuery, "search" | "page" | "pageSize" | "sort" | "direction">) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "catalogue", "materials", "lookup", query),
    queryFn: ({ signal }) => apiRequest("/api/v1/materials", zListMaterialsResponse.options[1], {
      query, signal: AbortSignal.any([scope.signal, signal]),
    }),
    staleTime: 30_000,
  })
}

export function catalogueDetail<K extends CatalogueKind>(scope: IdentityScope, kind: K, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "catalogue", kind, "detail", id),
    queryFn: ({ signal }) => apiRequest(`${resources[kind].path}/${pathSegment(id)}`, resources[kind].detail, {
      signal: AbortSignal.any([scope.signal, signal]),
    }),
    staleTime: 30_000,
  })
}

export function catalogueCommand<K extends CatalogueKind>(
  kind: K, operation: Mutation, body: unknown, id?: string,
): BusinessCommand<CatalogueRecords[K]> {
  const resource = resources[kind]
  const path: `/api/v1/${string}` = id ? `${resource.path}/${pathSegment(id)}` : resource.path
  return {
    path: operation === "archive" ? `${path}/archive` : path,
    method: operation === "update" ? "PUT" : "POST",
    action: resource.actions[operation],
    referenceType: resource.reference,
    status: operation === "create" ? 201 : 200,
    body, response: resource.detail,
  }
}

export function recordPath(kind: CatalogueKind, id?: string) {
  const base = kind === "categories" || kind === "units" ? `/app/catalogue/${kind}` : `/app/${kind}`
  return id ? `${base}/${pathSegment(id)}` : base
}

export function catalogueHome(kind: CatalogueKind) {
  if (kind === "categories") return "/app/catalogue"
  if (kind === "units") return "/app/catalogue?view=units"
  return recordPath(kind)
}

const referenceKinds = {
  material: "materials", material_category: "categories", unit_of_measure: "units", supplier: "suppliers",
} as const

export function catalogueReference(reference: OperationReference) {
  return Object.hasOwn(referenceKinds, reference.type) ? referenceKinds[reference.type as keyof typeof referenceKinds] : null
}

export function referencePath(reference: OperationReference, session: SessionState, related?: readonly OperationReference[]) {
  if (session.status !== "authenticated") return null
  if (reference.type === "staff_account") return hasPermission(session.account, p.usersRead) ? userPath(reference.id) : null
  if (reference.type === "job") return hasPermission(session.account, p.jobsRead) ? jobPath(reference.id) : null
  if (reference.type === "opening_batch") return meetsRequirement(session.account, openingAccess) ? batchPath(reference.id) : null
  if (reference.type === "stock_posting") return canReadStockHistory(session.account) ? postingPath(reference.id) : null
  if (reference.type === "stock_movement") return canReadStockHistory(session.account) ? movementPath(reference.id) : null
  if (reference.type === "stock_count") return hasPermission(session.account, p.countsRead) ? countPath(reference.id) : null
  if (reference.type === "post_issue_waste_request") return canReadPostIssueWaste(session.account) ? wasteRequestPath(reference.id) : null
  if (reference.type === "job_waste_replacement") {
    const job = related?.find((item) => item.type === "job")
    return job && canReadWasteReplacement(session.account) ? wasteReplacementPath(job.id, reference.id) : null
  }
  if (reference.type === "job_overrun") {
    const job = related?.find((item) => item.type === "job")
    return job && canReadWasteReplacement(session.account) ? jobOverrunPath(job.id, reference.id) : null
  }
  if (reference.type === "job_exceptional_closure") {
    const job = related?.find((item) => item.type === "job")
    return job && canReadExceptionalClosure(session.account) ? exceptionalClosurePath(job.id, reference.id) : null
  }
  if (reference.type === "job_requirement_reduction") {
    const job = related?.find((item) => item.type === "job")
    return job && canReadJobReduction(session.account) ? jobReductionPath(job.id, reference.id) : null
  }
  if (reference.type === "correction_request") return canReadReceiptCorrections(session.account) ? receiptCorrectionPath(reference.id) : null
  if (reference.type === "write_off_request") return canReadWriteOffs(session.account) ? writeOffPath(reference.id) : null
  if (reference.type === "adjustment_request") return hasPermission(session.account, p.adjustmentsRead) ? adjustmentPath(reference.id) : null
  const kind = catalogueReference(reference)
  if (!kind) return null
  const allowed = kind === "materials" ? hasStandardMaterialScope(session.account)
    : hasPermission(session.account, kind === "suppliers" ? p.suppliersRead : p.catalogueConfigure)
  return allowed ? recordPath(kind, reference.id) : null
}

const supplierSummary = zSupplierDto.pick({ id: true, name: true, code: true, active: true })

export function supplierSummaryQuery(scope: IdentityScope, id: string) {
  return queryOptions({
    queryKey: protectedQueryKey(scope, "catalogue", "suppliers", "summary", id),
    queryFn: ({ signal }) => apiRequest(`/api/v1/suppliers/${pathSegment(id)}`, supplierSummary, {
      signal: AbortSignal.any([scope.signal, signal]),
    }),
    staleTime: 30_000,
  })
}

export function refreshCatalogue(queries: QueryClient, session: SessionState, references: readonly OperationReference[]) {
  if (session.status !== "authenticated" || session.scope.signal.aborted) return
  const { scope } = session
  void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "catalogue") }).then(() => {
    if (scope.signal.aborted) return
    for (const reference of references) {
      const kind = catalogueReference(reference)
      if (kind && referencePath(reference, session)) {
        void queries.prefetchQuery({ ...catalogueDetail(scope, kind, reference.id), staleTime: 0 })
      }
    }
  })
}
