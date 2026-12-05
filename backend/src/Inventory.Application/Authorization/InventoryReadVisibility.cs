namespace Inventory.Application.Authorization;

public enum InventoryReadScope
{
    None,
    OperationalLookup,
    Standard
}

public static class InventoryReadVisibility
{
    public static InventoryReadScope Materials(StaffActor? actor) => Scope(actor, [PermissionKeys.MaterialsRead]);

    public static InventoryReadScope StockBalances(StaffActor? actor) =>
        Scope(actor, [PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead]);

    public static bool StockHistory(StaffActor? actor) =>
        Scope(actor, [PermissionKeys.StockMovementsRead]) == InventoryReadScope.Standard;

    public static bool SupplierDetails(StaffActor? actor) =>
        StaffAuthorization.Check(actor, [PermissionKeys.SuppliersRead, PermissionKeys.SuppliersUpdate]) == AccessDecision.Allowed;

    public static bool IncludesMaterial(InventoryReadScope scope, bool isActive) =>
        scope == InventoryReadScope.Standard || (scope == InventoryReadScope.OperationalLookup && isActive);

    private static InventoryReadScope Scope(StaffActor? actor, string[] permissions)
    {
        if (StaffAuthorization.Check(actor, permissions) != AccessDecision.Allowed)
        {
            return InventoryReadScope.None;
        }

        var roles = actor!.Roles;
        if (roles.Any(role => role is StaffRoles.ManagementApprover or StaffRoles.FactoryManager or StaffRoles.StaffViewer))
        {
            return InventoryReadScope.Standard;
        }

        return roles.Contains(StaffRoles.OperationalViewer) ? InventoryReadScope.OperationalLookup : InventoryReadScope.None;
    }
}

// Project these fields directly from a query already scoped to visible, active materials.
public sealed record OperationalMaterialLookup(string Code, string Name, string Unit);

// Available is a decimal string, or null when the opening baseline is pending.
public sealed record OperationalStockLookup(string Code, string Name, string Unit, string? Available);
