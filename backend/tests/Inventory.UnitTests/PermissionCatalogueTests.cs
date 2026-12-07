using System.Reflection;
using Inventory.Application.Authorization;
using Xunit;

namespace Inventory.UnitTests;

public sealed class PermissionCatalogueTests
{
    private static readonly string[] Roles =
    [
        StaffRoles.ManagementApprover, StaffRoles.FactoryManager, StaffRoles.StaffViewer,
        StaffRoles.OperationalViewer, StaffRoles.SystemAdmin
    ];

    [Fact]
    public void CatalogueAndAllFiveBundlesMatchTheCanonicalMatrix()
    {
        var specification = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roles-and-permissions.md"));
        var section = specification.Split(["## 4. Permission catalogue and role matrix", "## 5. Conditional authorization"],
            StringSplitOptions.None)[1];
        var expected = section.Split('\n')
            .Select(line => line.Trim().Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length == 9 && cells[1].StartsWith('`'))
            .ToDictionary(cells => cells[1].Trim('`'), cells => cells, StringComparer.Ordinal);
        var catalogue = PermissionCatalogue.Definitions.ToDictionary(permission => permission.Key, StringComparer.Ordinal);
        var constants = typeof(PermissionKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!).Order(StringComparer.Ordinal);

        Assert.NotEmpty(expected);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), catalogue.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), constants);
        foreach (var (key, cells) in expected)
        {
            var granted = Roles.Where((_, index) => cells[index + 3] == "Y").ToArray();
            if (key is PermissionKeys.StockWriteOffRequest or PermissionKeys.StockPostIssueWasteRequest or PermissionKeys.DirectorDecide)
                Assert.Empty(granted);
            else
                Assert.InRange(granted.Length, 1, Roles.Length - 1);
            Assert.Equal(cells[2], catalogue[key].Description);
            Assert.Equal(granted, catalogue[key].RoleCodes);

            // RBAC-T09/T10: each permission has both allowed and denied predefined actors.
            foreach (var role in Roles)
            {
                var actor = new StaffActor(Guid.NewGuid(), false, [role],
                    [.. catalogue.Values.Where(permission => permission.RoleCodes.Contains(role)).Select(permission => permission.Key)]);
                Assert.Equal(granted.Contains(role) ? AccessDecision.Allowed : AccessDecision.Forbidden,
                    StaffAuthorization.Check(actor, [key]));
            }
        }
    }

    [Fact]
    public void MissingAndUnknownPermissionsFailClosedEvenInAlternatives()
    {
        var actor = new StaffActor(Guid.NewGuid(), false, [StaffRoles.StaffViewer], [PermissionKeys.MaterialsRead, "*", "unknown.key"]);
        Assert.Equal(AccessDecision.Forbidden, StaffAuthorization.Check(actor, []));
        Assert.Equal(AccessDecision.Forbidden, StaffAuthorization.Check(actor, ["*"]));
        Assert.Equal(AccessDecision.Forbidden, StaffAuthorization.Check(actor, [PermissionKeys.MaterialsRead, "unknown.key"], any: true));
        Assert.Equal(AccessDecision.Forbidden, StaffAuthorization.Check(actor, [PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead]));
        Assert.Equal(AccessDecision.Allowed, StaffAuthorization.Check(actor, [PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead], any: true));
        Assert.Equal(AccessDecision.Unauthenticated, StaffAuthorization.Check(null, [PermissionKeys.MaterialsRead]));
        Assert.Equal(AccessDecision.PasswordChangeRequired, StaffAuthorization.Check(actor with { MustChangePassword = true }, [PermissionKeys.MaterialsRead]));
    }
}
