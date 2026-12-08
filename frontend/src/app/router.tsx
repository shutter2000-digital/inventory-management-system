import type { RouteObject } from "react-router"
import { canOpenReports, hasReportingRole, reportingAccess } from "@/lib/auth/reporting-access"
import { LoadingState } from "@/components/shared/states"
import { AppRouteFallback, EntryRoute, NavigationError, PermissionRoute, ProtectedRoute, PublicAuthRoute, PublicNotFound, SessionRoot, StandardMaterialRoute } from "./route-guards"
import {
  canReadJobReduction, canRequestJobReduction, jobReductionAccess,
  canReadWasteReplacement, canRequestWasteReplacement, wasteReplacementAccess,
  canReadExceptionalClosure, canRequestExceptionalClosure, exceptionalClosureAccess,
  canReadReceiptCorrections, canRequestReceiptCorrection, canReadPostIssueWaste, canRequestPostIssueWaste, canReadWriteOffs, canRequestWriteOff, canPostIssue, canPostReceipt, canPostReturn, canPreviewJobAllocation, canReadStock, canReadStockDetail, canReadStockHistory,
  issueAccess, jobAccess, jobIssueAccess, openingAccess, permissions as p, receiptAccess, returnAccess, stockBalanceAccess, stockHistoryAccess, supplierDetails,
  postIssueWasteAccess, receiptCorrectionAccess, reconciliationAccess, userAccess, writeOffAccess,
} from "@/lib/auth/permissions"

const materialForm = async () => ({ Component: (await import("@/features/materials/material-form")).MaterialFormPage })
const supplierForm = async () => ({ Component: (await import("@/features/suppliers/supplier-form")).SupplierFormPage })
const optionForm = async () => ({ Component: (await import("@/features/catalogue/option-form")).OptionFormPage })
const openingEditor = async () => ({ Component: (await import("@/features/opening/editor-page")).OpeningEditorPage })
const jobRequirement = async () => ({ Component: (await import("@/features/jobs/draft-pages")).JobRequirementPage })
const issue = async () => ({ Component: (await import("@/features/stock/issue-page")).IssuePage })
const returnStock = async () => ({ Component: (await import("@/features/stock/return-page")).ReturnPage })
const closure = async () => ({ Component: (await import("@/features/jobs/closure-page")).ClosurePage })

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
      ...(import.meta.env.DEV && import.meta.env.VITE_IMS_DEMO_IDENTITY === "true" ? [
        { path: "demo/credential", lazy: async () => ({ Component: (await import("@/features/auth/demo-credentials")).DemoCredentialPage }) },
      ] : []),
      { path: "app/change-password", element: <ProtectedRoute passwordChange />, children: [
        { index: true, lazy: async () => ({ Component: (await import("@/features/auth/change-password-page")).ChangePasswordPage }) },
      ] },
      { path: "app", element: <ProtectedRoute />, children: [
        {
          lazy: async () => ({ Component: (await import("./layouts/app-shell")).AppShell }),
          children: [
            { index: true, lazy: async () => ({ Component: (await import("./workspace-page")).WorkspacePage }) },
            ...(import.meta.env.DEV && import.meta.env.VITE_IMS_DEMO_IDENTITY === "true" ? [
              { path: "demo/role-approval", element: <PermissionRoute requirement={{ all: [p.businessAuditRead] }}
                scope={(account) => account.roles.includes("MANAGEMENT_APPROVER") && account.username.toLowerCase().startsWith("demo-")} />, children: [
                { index: true, lazy: async () => ({ Component: (await import("@/features/users/demo-roles")).DemoRoleApprovalPage }) },
              ] },
            ] : []),
            { path: "account", lazy: async () => ({ Component: (await import("@/features/auth/account-page")).AccountPage }) },
            { path: "dashboard", element: <PermissionRoute requirement={reportingAccess.dashboard} scope={hasReportingRole} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/reporting/dashboard")).DashboardPage }) },
            ] },
            { path: "reports", element: <PermissionRoute requirement={{ all: [p.reportsRead] }} scope={canOpenReports} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/reporting/reports")).ReportsPage }) },
            ] },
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
            { path: "inventory/balances", element: <PermissionRoute requirement={stockBalanceAccess} scope={canReadStock} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/stock/balances-page")).BalancesPage }) },
              { path: ":materialId", element: <PermissionRoute requirement={stockBalanceAccess} scope={canReadStockDetail} />, children: [
                { index: true, handle: "Balance details",
                  lazy: async () => ({ Component: (await import("@/features/stock/balance-detail-page")).BalanceDetailPage }) },
              ] },
            ] },
            { path: "inventory/receive", element: <PermissionRoute requirement={receiptAccess} scope={canPostReceipt} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/stock/receive-page")).ReceivePage }) },
            ] },
            { path: "inventory/issue", element: <PermissionRoute requirement={issueAccess} scope={canPostIssue} />, children: [
              { index: true, lazy: issue },
            ] },
            { path: "inventory/returns", element: <PermissionRoute requirement={returnAccess} scope={canPostReturn} />, children: [
              { index: true, lazy: returnStock },
              { path: ":movementId", handle: "Return from issue", lazy: returnStock },
            ] },
            { path: "inventory/movements", element: <PermissionRoute requirement={stockHistoryAccess} scope={canReadStockHistory} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/stock/movements-page")).MovementsPage }) },
              { path: "postings/:postingId", handle: "Posting details",
                lazy: async () => ({ Component: (await import("@/features/stock/history-detail-pages")).PostingDetailPage }) },
              { path: ":movementId", handle: "Movement details",
                lazy: async () => ({ Component: (await import("@/features/stock/history-detail-pages")).MovementDetailPage }) },
              { path: ":movementId/dispositions", handle: "Issue dispositions",
                lazy: async () => ({ Component: (await import("@/features/stock/dispositions-page")).DispositionsPage }) },
            ] },
            { path: "jobs", element: <PermissionRoute requirement={jobAccess.read} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/jobs/job-list")).JobListPage }) },
              { path: "new", element: <PermissionRoute requirement={jobAccess.create} />, children: [
                { index: true, handle: "New job draft", lazy: async () => ({ Component: (await import("@/features/jobs/draft-pages")).NewJobPage }) },
              ] },
              { path: ":jobId", lazy: async () => ({ Component: (await import("@/features/jobs/job-detail")).JobRecordRoute }), children: [
                { index: true, handle: "Job details", lazy: async () => ({ Component: (await import("@/features/jobs/job-detail")).JobDetailPage }) },
                { path: "exceptional-closures/new", element: <PermissionRoute requirement={exceptionalClosureAccess.request} scope={canRequestExceptionalClosure} />, children: [
                  { index: true, handle: "Request exceptional closure",
                    lazy: async () => ({ Component: (await import("@/features/jobs/exceptional-closure-request")).ExceptionalClosureRequestPage }) },
                ] },
                { path: "exceptional-closures/:requestId", element: <PermissionRoute requirement={exceptionalClosureAccess.read} scope={canReadExceptionalClosure} />, children: [
                  { index: true, handle: "Exceptional closure evidence",
                    lazy: async () => ({ Component: (await import("@/features/jobs/exceptional-closure-detail")).ExceptionalClosureDetailPage }) },
                ] },
                { path: "overruns/new/:requirementId", element: <PermissionRoute requirement={wasteReplacementAccess.request} scope={canRequestWasteReplacement} />, children: [
                  { index: true, handle: "Request material overrun",
                    lazy: async () => ({ Component: (await import("@/features/jobs/waste-replacement-request")).JobOverrunRequestPage }) },
                ] },
                { path: "overruns/:requestId", element: <PermissionRoute requirement={wasteReplacementAccess.read} scope={canReadWasteReplacement} />, children: [
                  { index: true, handle: "Material overrun evidence",
                    lazy: async () => ({ Component: (await import("@/features/jobs/waste-replacement-detail")).JobOverrunDetailPage }) },
                ] },
                { path: "waste-replacements/new/:wasteId", element: <PermissionRoute requirement={wasteReplacementAccess.request} scope={canRequestWasteReplacement} />, children: [
                  { index: true, handle: "Request waste replacement",
                    lazy: async () => ({ Component: (await import("@/features/jobs/waste-replacement-request")).WasteReplacementRequestPage }) },
                ] },
                { path: "waste-replacements/:requestId", element: <PermissionRoute requirement={wasteReplacementAccess.read} scope={canReadWasteReplacement} />, children: [
                  { index: true, handle: "Waste replacement evidence",
                    lazy: async () => ({ Component: (await import("@/features/jobs/waste-replacement-detail")).WasteReplacementDetailPage }) },
                ] },
                { path: "reductions/new/:requirementId", element: <PermissionRoute requirement={jobReductionAccess.request} scope={canRequestJobReduction} />, children: [
                  { index: true, handle: "Request requirement reduction",
                    lazy: async () => ({ Component: (await import("@/features/jobs/reduction-request")).JobReductionRequestPage }) },
                ] },
                { path: "reductions/:requestId", element: <PermissionRoute requirement={jobReductionAccess.read} scope={canReadJobReduction} />, children: [
                  { index: true, handle: "Requirement reduction evidence",
                    lazy: async () => ({ Component: (await import("@/features/jobs/reduction-detail")).JobReductionDetailPage }) },
                ] },
                { path: "revisions/:revision", handle: "Requirement revision",
                  lazy: async () => ({ Component: (await import("@/features/jobs/job-detail")).JobRevisionPage }) },
                { path: "allocation", element: <PermissionRoute requirement={jobAccess.preview} scope={canPreviewJobAllocation} />, children: [
                  { index: true, handle: "Allocation plan", lazy: async () => ({ Component: (await import("@/features/jobs/activation-page")).JobActivationPage }) },
                ] },
                { path: "reservations", handle: "Reservations",
                  lazy: async () => ({ Component: (await import("@/features/jobs/reservations-page")).JobReservationsPage }) },
                { path: "issue", element: <PermissionRoute requirement={jobIssueAccess} scope={canPostIssue} />, children: [
                  { index: true, handle: "Issue stock", lazy: issue },
                ] },
                { element: <PermissionRoute requirement={jobAccess.close} />, children: [
                  { path: "complete", handle: "Complete job", lazy: closure },
                  { path: "cancel", handle: "Cancel job", lazy: closure },
                ] },
                { element: <PermissionRoute requirement={jobAccess.update} />, children: [
                  { path: "requirements/new", handle: "Add requirement", lazy: jobRequirement },
                  { path: "requirements/:materialId", handle: "Update requirement", lazy: jobRequirement },
                ] },
              ] },
            ] },
            { path: "opening-stock", element: <PermissionRoute requirement={openingAccess} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/opening/batches-page")).BatchesPage }) },
              { path: ":batchId", handle: "Opening batch",
                lazy: async () => ({ Component: (await import("@/features/opening/batch-page")).OpeningBatchPage }) },
              { element: <PermissionRoute requirement={{ all: [p.openingPrepare] }} />, children: [
                { path: "new", handle: "New opening batch", lazy: openingEditor },
                { path: ":batchId/edit", handle: "Edit opening draft", lazy: openingEditor },
              ] },
            ] },
            { path: "reconciliation/counts", element: <PermissionRoute requirement={reconciliationAccess.counts} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/reconciliation/lists")).CountsPage }) },
              { path: "new", element: <PermissionRoute requirement={reconciliationAccess.record} scope={canReadStockDetail} />, children: [
                { index: true, handle: "Record physical count",
                  lazy: async () => ({ Component: (await import("@/features/reconciliation/count-observation")).CountObservationPage }) },
              ] },
              { path: ":countId", handle: "Count evidence",
                lazy: async () => ({ Component: (await import("@/features/reconciliation/count-detail")).CountDetailPage }) },
              { path: ":countId/request-adjustment", element: <PermissionRoute requirement={reconciliationAccess.request} />, children: [
                { index: true, handle: "Request adjustment",
                  lazy: async () => ({ Component: (await import("@/features/reconciliation/request-adjustment")).RequestAdjustmentPage }) },
              ] },
            ] },
            { path: "reconciliation/write-offs", element: <PermissionRoute requirement={writeOffAccess.read} scope={canReadWriteOffs} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/reconciliation/stock-control-list")).WriteOffListPage }) },
              { path: "new", element: <PermissionRoute requirement={writeOffAccess.request} scope={canRequestWriteOff} />, children: [
                { index: true, handle: "New write-off request",
                  lazy: async () => ({ Component: (await import("@/features/reconciliation/write-off-request")).WriteOffRequestPage }) },
              ] },
              { path: ":writeOffId", handle: "Write-off evidence",
                lazy: async () => ({ Component: (await import("@/features/reconciliation/write-off-detail")).WriteOffDetailPage }) },
            ] },
            { path: "reconciliation/post-issue-waste", element: <PermissionRoute requirement={postIssueWasteAccess.read} scope={canReadPostIssueWaste} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/reconciliation/stock-control-list")).PostIssueWasteListPage }) },
              { path: "new/:issueMovementId", element: <PermissionRoute requirement={postIssueWasteAccess.request} scope={canRequestPostIssueWaste} />, children: [
                { index: true, handle: "New waste request",
                  lazy: async () => ({ Component: (await import("@/features/reconciliation/post-issue-waste-request")).PostIssueWasteRequestPage }) },
              ] },
              { path: ":wasteId", handle: "Post-issue waste evidence",
                lazy: async () => ({ Component: (await import("@/features/reconciliation/post-issue-waste-detail")).PostIssueWasteDetailPage }) },
            ] },
            { path: "reconciliation/corrections", element: <PermissionRoute requirement={receiptCorrectionAccess.read} scope={canReadReceiptCorrections} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/reconciliation/receipt-correction-list")).ReceiptCorrectionListPage }) },
              { path: "new/:movementId", element: <PermissionRoute requirement={receiptCorrectionAccess.request} scope={canRequestReceiptCorrection} />, children: [
                { index: true, handle: "New receipt correction",
                  lazy: async () => ({ Component: (await import("@/features/reconciliation/receipt-correction-request")).ReceiptCorrectionRequestPage }) },
              ] },
              { path: ":correctionId", handle: "Receipt correction evidence",
                lazy: async () => ({ Component: (await import("@/features/reconciliation/receipt-correction-detail")).ReceiptCorrectionDetailPage }) },
            ] },
            { path: "reconciliation/adjustments", element: <PermissionRoute requirement={reconciliationAccess.adjustments} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/reconciliation/lists")).AdjustmentsPage }) },
              { path: ":adjustmentId", handle: "Adjustment evidence",
                lazy: async () => ({ Component: (await import("@/features/reconciliation/adjustment-detail")).AdjustmentDetailPage }) },
            ] },
            // Each audit scope has its own permission; neither grants the other.
            { path: "audit/business", element: <PermissionRoute requirement={{ all: [p.businessAuditRead] }} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/audit/audit-page")).BusinessAuditPage }) },
            ] },
            { path: "audit/security", element: <PermissionRoute requirement={{ all: [p.securityAuditRead] }} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/audit/audit-page")).SecurityAuditPage }) },
            ] },
            { path: "admin/users", element: <PermissionRoute requirement={userAccess.read} />, children: [
              { index: true, lazy: async () => ({ Component: (await import("@/features/users/users-page")).UsersPage }) },
              { path: ":id", handle: "Account details",
                lazy: async () => ({ Component: (await import("@/features/users/user-detail")).UserDetailPage }) },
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
