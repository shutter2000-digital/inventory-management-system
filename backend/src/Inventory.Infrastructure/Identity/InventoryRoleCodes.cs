using System.Collections.Frozen;
using Inventory.Application.Authorization;

namespace Inventory.Infrastructure.Identity;

public static class InventoryRoleCodes
{
    public const string ManagementApprover = StaffRoles.ManagementApprover;
    public const string FactoryManager = StaffRoles.FactoryManager;
    public const string StaffViewer = StaffRoles.StaffViewer;
    public const string OperationalViewer = StaffRoles.OperationalViewer;
    public const string SystemAdmin = StaffRoles.SystemAdmin;

    public static readonly Guid ManagementApproverId = new("fa5f798e-2673-4d3e-b848-306c43af5d87");
    public static readonly Guid FactoryManagerId = new("77fd659b-262b-4016-bf65-deb06914e4a6");
    public static readonly Guid StaffViewerId = new("6a8b48df-e184-42d9-88a7-ac78024341b9");
    public static readonly Guid OperationalViewerId = new("fbb90953-b0b6-47db-af62-e2285be1b29f");
    public static readonly Guid SystemAdminId = new("9b02c30f-a1a8-4a8a-a777-a5094d245716");

    internal static readonly FrozenDictionary<string, Guid> PredefinedIds = CreateSeedRoles()
        .ToFrozenDictionary(role => role.Name!, role => role.Id, StringComparer.Ordinal);

    internal static InventoryRole[] CreateSeedRoles() =>
    [
        CreateRole(ManagementApproverId, ManagementApprover, "Management Approver"),
        CreateRole(FactoryManagerId, FactoryManager, "Factory Manager"),
        CreateRole(StaffViewerId, StaffViewer, "Staff Viewer"),
        CreateRole(OperationalViewerId, OperationalViewer, "Operational Viewer"),
        CreateRole(SystemAdminId, SystemAdmin, "System Administrator")
    ];

    private static InventoryRole CreateRole(Guid id, string code, string displayName) => new()
    {
        Id = id,
        Name = code,
        NormalizedName = code,
        DisplayName = displayName,
        ConcurrencyStamp = id.ToString("N")
    };
}
