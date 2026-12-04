using Inventory.Application.Authorization;
using Inventory.Application.Catalogue;

namespace Inventory.Application.Transactions;

public sealed record BusinessAction(string Name, string Permission, string TargetType, bool RequiresStandardMaterialScope = false)
{
    public AccessDecision Check(StaffActor? actor)
    {
        var decision = StaffAuthorization.Check(actor, [Permission]);
        return decision == AccessDecision.Allowed && RequiresStandardMaterialScope &&
            InventoryReadVisibility.Materials(actor) != InventoryReadScope.Standard
            ? AccessDecision.Forbidden : decision;
    }
}

public sealed class BusinessActions(IEnumerable<BusinessAction> definitions)
{
    private readonly Dictionary<string, BusinessAction> actions = definitions.ToDictionary(action => action.Name, StringComparer.Ordinal);

    public BusinessAction? Find(string name) => actions.GetValueOrDefault(name);

    public static IReadOnlyList<BusinessAction> Catalogue { get; } =
    [
        new(CatalogueCommands.CreateMaterial, PermissionKeys.MaterialsCreate, "material", true),
        new(CatalogueCommands.UpdateMaterial, PermissionKeys.MaterialsUpdate, "material", true),
        new(CatalogueCommands.ArchiveMaterial, PermissionKeys.MaterialsArchive, "material", true),
        new(CatalogueCommands.CreateCategory, PermissionKeys.CatalogueConfigure, "material_category"),
        new(CatalogueCommands.UpdateCategory, PermissionKeys.CatalogueConfigure, "material_category"),
        new(CatalogueCommands.ArchiveCategory, PermissionKeys.CatalogueConfigure, "material_category"),
        new(CatalogueCommands.CreateUnit, PermissionKeys.CatalogueConfigure, "unit_of_measure"),
        new(CatalogueCommands.UpdateUnit, PermissionKeys.CatalogueConfigure, "unit_of_measure"),
        new(CatalogueCommands.ArchiveUnit, PermissionKeys.CatalogueConfigure, "unit_of_measure")
    ];
}
