using Inventory.Application.Authorization;
using Inventory.Application.Catalogue;

namespace Inventory.Application.Transactions;

public enum BusinessResponseScope
{
    PermissionOnly,
    StandardMaterial,
    SupplierDetails,
    StockReceipt,
    StandardJob,
    FactoryManagerJob
}

public sealed record BusinessAction(string Name, string Permission, string TargetType,
    BusinessResponseScope ResponseScope = BusinessResponseScope.PermissionOnly,
    IReadOnlyList<string>? AdditionalPermissions = null,
    bool StaffAccountSecurity = false)
{
    public AccessDecision Check(StaffActor? actor)
    {
        var required = AdditionalPermissions is { Count: > 0 } extra
            ? new[] { Permission }.Concat(extra).ToArray()
            : [Permission];
        var decision = StaffAuthorization.Check(actor, required);
        if (decision != AccessDecision.Allowed)
            return decision;

        var canDisclose = ResponseScope switch
        {
            BusinessResponseScope.PermissionOnly => true,
            BusinessResponseScope.StandardMaterial => InventoryReadVisibility.Materials(actor) == InventoryReadScope.Standard,
            BusinessResponseScope.SupplierDetails => InventoryReadVisibility.SupplierDetails(actor),
            BusinessResponseScope.StockReceipt => InventoryReadVisibility.StockBalances(actor) == InventoryReadScope.Standard
                && InventoryReadVisibility.StockHistory(actor),
            BusinessResponseScope.StandardJob => StaffAuthorization.Check(actor, [PermissionKeys.JobsRead]) == AccessDecision.Allowed,
            BusinessResponseScope.FactoryManagerJob => actor!.Roles.Contains(StaffRoles.FactoryManager)
                && StaffAuthorization.Check(actor, [PermissionKeys.JobsRead]) == AccessDecision.Allowed,
            _ => false
        };
        return canDisclose ? AccessDecision.Allowed : AccessDecision.Forbidden;
    }
}

public sealed class BusinessActions(IEnumerable<BusinessAction> definitions)
{
    private readonly Dictionary<string, BusinessAction> actions = definitions.ToDictionary(action => action.Name, StringComparer.Ordinal);

    public BusinessAction? Find(string name) => actions.GetValueOrDefault(name);

    public static IReadOnlyList<BusinessAction> Catalogue { get; } =
    [
        new(CatalogueCommands.CreateMaterial, PermissionKeys.MaterialsCreate, "material", BusinessResponseScope.StandardMaterial),
        new(CatalogueCommands.UpdateMaterial, PermissionKeys.MaterialsUpdate, "material", BusinessResponseScope.StandardMaterial),
        new(CatalogueCommands.ArchiveMaterial, PermissionKeys.MaterialsArchive, "material", BusinessResponseScope.StandardMaterial),
        new(CatalogueCommands.CreateCategory, PermissionKeys.CatalogueConfigure, "material_category"),
        new(CatalogueCommands.UpdateCategory, PermissionKeys.CatalogueConfigure, "material_category"),
        new(CatalogueCommands.ArchiveCategory, PermissionKeys.CatalogueConfigure, "material_category"),
        new(CatalogueCommands.CreateUnit, PermissionKeys.CatalogueConfigure, "unit_of_measure"),
        new(CatalogueCommands.UpdateUnit, PermissionKeys.CatalogueConfigure, "unit_of_measure"),
        new(CatalogueCommands.ArchiveUnit, PermissionKeys.CatalogueConfigure, "unit_of_measure"),
        new(SupplierCommands.Create, PermissionKeys.SuppliersCreate, SupplierCommands.Target, BusinessResponseScope.SupplierDetails),
        new(SupplierCommands.Update, PermissionKeys.SuppliersUpdate, SupplierCommands.Target, BusinessResponseScope.SupplierDetails),
        new(SupplierCommands.Archive, PermissionKeys.SuppliersArchive, SupplierCommands.Target, BusinessResponseScope.SupplierDetails)
    ];
}
