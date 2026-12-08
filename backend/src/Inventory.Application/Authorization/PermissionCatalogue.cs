using System.Collections.Frozen;
using System.Collections.Immutable;

namespace Inventory.Application.Authorization;

public static class PermissionKeys
{
    public const string UsersRead = "users.read";
    public const string UsersCreate = "users.create";
    public const string UsersStatusManage = "users.status.manage";
    public const string UsersRolesAssign = "users.roles.assign";
    public const string UsersPasswordReset = "users.password.reset";
    public const string AuditSecurityRead = "audit.security.read";
    public const string MaterialsRead = "materials.read";
    public const string MaterialsCreate = "materials.create";
    public const string MaterialsUpdate = "materials.update";
    public const string MaterialsArchive = "materials.archive";
    public const string CatalogueConfigure = "catalogue.configure";
    public const string SuppliersRead = "suppliers.read";
    public const string SuppliersCreate = "suppliers.create";
    public const string SuppliersUpdate = "suppliers.update";
    public const string SuppliersArchive = "suppliers.archive";
    public const string StockBalanceRead = "stock.balance.read";
    public const string StockMovementsRead = "stock.movements.read";
    public const string StockReceiptPost = "stock.receipt.post";
    public const string StockIssuePost = "stock.issue.post";
    public const string StockReturnPost = "stock.return.post";
    public const string StockWastePost = "stock.waste.post";
    public const string StockWriteOffRequest = "stock.writeoff.request";
    public const string StockPostIssueWasteRequest = "stock.postissuewaste.request";
    public const string DirectorDecide = "controls.director.decide";
    public const string StockCorrectionRequest = "stock.correction.request";
    public const string StockCorrectionApprove = "stock.correction.approve";
    public const string JobsRead = "jobs.read";
    public const string JobsCreate = "jobs.create";
    public const string JobsUpdate = "jobs.update";
    public const string JobsActivate = "jobs.activate";
    public const string JobsReserve = "jobs.reserve";
    public const string JobsRelease = "jobs.release";
    public const string JobsClose = "jobs.close";
    public const string JobsExceptionRequest = "jobs.exception.request";
    public const string JobsExceptionApprove = "jobs.exception.approve";
    public const string CountsRead = "counts.read";
    public const string CountsRecord = "counts.record";
    public const string AdjustmentsRead = "adjustments.read";
    public const string AdjustmentsRequest = "adjustments.request";
    public const string AdjustmentsApprove = "adjustments.approve";
    public const string OpeningPrepare = "opening.prepare";
    public const string OpeningApprove = "opening.approve";
    public const string ReportsRead = "reports.read";
    public const string ReportsExport = "reports.export";
    public const string AuditBusinessRead = "audit.business.read";
}

public static class StaffRoles
{
    public const string ManagementApprover = "MANAGEMENT_APPROVER";
    public const string FactoryManager = "FACTORY_MANAGER";
    public const string StaffViewer = "STAFF_VIEWER";
    public const string OperationalViewer = "OPERATIONAL_VIEWER";
    public const string SystemAdmin = "SYSTEM_ADMIN";

    public static bool IsPredefined(string? role) =>
        role is ManagementApprover or FactoryManager or StaffViewer or OperationalViewer or SystemAdmin;
}

public sealed record PermissionDefinition(string Key, string Description, ImmutableArray<string> RoleCodes);

public static class PermissionCatalogue
{
    private static readonly ImmutableArray<string> Management = [StaffRoles.ManagementApprover];
    private static readonly ImmutableArray<string> Managers = [.. Management, StaffRoles.FactoryManager];
    private static readonly ImmutableArray<string> StandardReaders = [.. Managers, StaffRoles.StaffViewer];
    private static readonly ImmutableArray<string> LookupReaders = [.. StandardReaders, StaffRoles.OperationalViewer];
    private static readonly ImmutableArray<string> Administrators = [StaffRoles.SystemAdmin];

    // Proposed permission matrix in docs/requirements/roles-and-permissions.md, section 4.
    public static ImmutableArray<PermissionDefinition> Definitions { get; } =
    [
        new(PermissionKeys.UsersRead, "View account administration metadata", Administrators),
        new(PermissionKeys.UsersCreate, "Create a named account", Administrators),
        new(PermissionKeys.UsersStatusManage, "Activate/deactivate accounts", Administrators),
        new(PermissionKeys.UsersRolesAssign, "Assign/revoke approved predefined roles", Administrators),
        new(PermissionKeys.UsersPasswordReset, "Initiate controlled password recovery", Administrators),
        new(PermissionKeys.AuditSecurityRead, "Review account, role and authentication-related audit records", Administrators),
        new(PermissionKeys.MaterialsRead, "View material catalogue; limited fields for O", LookupReaders),
        new(PermissionKeys.MaterialsCreate, "Create materials", Managers),
        new(PermissionKeys.MaterialsUpdate, "Update permitted master data, precision and thresholds subject to BR-07/12", Managers),
        new(PermissionKeys.MaterialsArchive, "Archive eligible materials subject to FR-MAT-04", Managers),
        new(PermissionKeys.CatalogueConfigure, "Manage approved categories and units (FR-ADM-01)", Managers),
        new(PermissionKeys.SuppliersRead, "View supplier records and approved contact details", StandardReaders),
        new(PermissionKeys.SuppliersCreate, "Create supplier records", Managers),
        new(PermissionKeys.SuppliersUpdate, "Update supplier details", Managers),
        new(PermissionKeys.SuppliersArchive, "Archive suppliers while retaining historical references", Managers),
        new(PermissionKeys.StockBalanceRead, "View on-hand, reserved, available and low-stock status", LookupReaders),
        new(PermissionKeys.StockMovementsRead, "View full movement history and supporting references", StandardReaders),
        new(PermissionKeys.StockReceiptPost, "Post verified receipt", Managers),
        new(PermissionKeys.StockIssuePost, "Post reserved/unreserved issue, including approved non-job purpose", Managers),
        new(PermissionKeys.StockReturnPost, "Post verified reusable return linked to original issue", Managers),
        new(PermissionKeys.StockWastePost, "Record in-stock damage or post-issue waste", Managers),
        new(PermissionKeys.StockWriteOffRequest, "Submit verified in-stock write-off requests within standard stock scope", []),
        new(PermissionKeys.StockPostIssueWasteRequest, "Submit verified post-issue waste requests within stock and job scope", []),
        new(PermissionKeys.DirectorDecide, "Exercise an explicit Director appointment with the required decision and resource scope", []),
        new(PermissionKeys.StockCorrectionRequest, "Propose compensating correction of a posted record", Managers),
        new(PermissionKeys.StockCorrectionApprove, "Approve and post a valid compensating correction requested by another user", Management),
        new(PermissionKeys.JobsRead, "View job records and material requirements/readiness", StandardReaders),
        new(PermissionKeys.JobsCreate, "Create draft job", Managers),
        new(PermissionKeys.JobsUpdate, "Update permitted job details and material requirements", Managers),
        new(PermissionKeys.JobsActivate, "Activate authorized draft job", Managers),
        new(PermissionKeys.JobsReserve, "Allocate available stock to active job", Managers),
        new(PermissionKeys.JobsRelease, "Release remaining job reservation", Managers),
        new(PermissionKeys.JobsClose, "Complete or cancel a job and release outstanding reservations", Managers),
        new(PermissionKeys.JobsExceptionRequest, "Submit a documented and revision-bound job exception request", [StaffRoles.FactoryManager]),
        new(PermissionKeys.JobsExceptionApprove, "Authorize documented requirement/closure exceptions", Management),
        new(PermissionKeys.CountsRead, "View counts and discrepancy records", StandardReaders),
        new(PermissionKeys.CountsRecord, "Record a physical observation", Managers),
        new(PermissionKeys.AdjustmentsRead, "View requests, approval status and posted references", StandardReaders),
        new(PermissionKeys.AdjustmentsRequest, "Submit adjustment with reason and current evidence", Managers),
        new(PermissionKeys.AdjustmentsApprove, "Approve/reject another user's adjustment request", Management),
        new(PermissionKeys.OpeningPrepare, "Prepare validated opening baseline/manual entry", Managers),
        new(PermissionKeys.OpeningApprove, "Approve and commit signed-off opening baseline", Management),
        new(PermissionKeys.ReportsRead, "View dashboard and standard inventory reports", StandardReaders),
        new(PermissionKeys.ReportsExport, "Export authorized report scope, if SRS FR-RPT-04 implemented", Managers),
        new(PermissionKeys.AuditBusinessRead, "Review business audit events and relevant metadata", Management),
    ];

    private static readonly FrozenSet<string> KnownKeys =
        Definitions.Select(definition => definition.Key).ToFrozenSet(StringComparer.Ordinal);

    public static bool IsKnown(string? permission) => permission is not null && KnownKeys.Contains(permission);
}
