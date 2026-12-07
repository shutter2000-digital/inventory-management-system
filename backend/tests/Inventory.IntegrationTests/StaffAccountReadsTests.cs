using System.Net;
using System.Text.Json;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;

namespace Inventory.IntegrationTests;

public sealed class StaffAccountReadsTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Users = "/api/v1/users";
    private const string Roles = "/api/v1/roles";
    private static readonly string[] UserFields =
        ["createdAt", "displayName", "enrollmentPending", "id", "isActive", "mustChangePassword", "recoveryEmailHint", "roleCodes",
         "updatedAt", "username", "version"];

    [Fact]
    public async Task ListsAndReadsOnlySafeMetadataWithStablePagingAndLiteralSearch()
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var client = await SignInAsync(host, admin);
        var first = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        var second = await CreateStaffAsync(host, StaffRoles.OperationalViewer, isActive: false);
        var label = $"Synthetic-{Guid.NewGuid():N} 10%_\\";
        foreach (var staff in new[] { first, second })
            await ChangeStaffAsync(host, staff, async (manager, user) =>
            {
                user.DisplayName = label;
                user.Email = "synthetic-contact@example.invalid";
                user.PhoneNumber = "synthetic-private-contact";
                user.AuthorizationVersion = 9007199254740993;
                Assert.True((await manager.UpdateAsync(user)).Succeeded);
            });
        var distractor = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        await ChangeStaffAsync(host, distractor, async (manager, user) =>
        {
            user.DisplayName = label.Replace("10%_", "10AB", StringComparison.Ordinal);
            Assert.True((await manager.UpdateAsync(user)).Succeeded);
        });

        var query = $"?search={Uri.EscapeDataString(label.ToUpperInvariant())}&sort=displayName&pageSize=1";
        var pageOne = await GetAsync(client, Users + query);
        var pageTwo = await GetAsync(client, Users + query + "&page=2");
        Assert.Equal(2, pageOne.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, pageOne.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, pageTwo.GetProperty("page").GetInt32());
        var ordered = new[] { first.Id, second.Id }.Order().ToArray();
        Assert.Equal(ordered[0], Assert.Single(pageOne.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(ordered[1], Assert.Single(pageTwo.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        foreach (var active in new[] { true, false })
        {
            var filtered = await GetAsync(client, Users + query + $"&active={active.ToString().ToLowerInvariant()}");
            Assert.Equal(1, filtered.GetProperty("totalCount").GetInt32());
            var item = Assert.Single(filtered.GetProperty("items").EnumerateArray());
            Assert.Equal(active, item.GetProperty("isActive").GetBoolean());
            AssertFields(item, UserFields);
        }
        var row = await GetAsync(client, Users + "/" + second.Id);
        AssertFields(row, UserFields);
        Assert.Equal("9007199254740993", row.GetProperty("version").GetString());
        Assert.False(row.GetProperty("enrollmentPending").GetBoolean());
        Assert.Equal(StaffRoles.OperationalViewer, Assert.Single(row.GetProperty("roleCodes").EnumerateArray()).GetString());
        Assert.False(row.GetProperty("isActive").GetBoolean());
        var byUsername = await GetAsync(client, Users + "?search=" + first.Username);
        Assert.Equal(first.Id, Assert.Single(byUsername.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var descending = await GetAsync(client, Users + $"?search={Uri.EscapeDataString(label)}&direction=desc");
        Assert.Equal(new[] { first.Username, second.Username }.OrderDescending(StringComparer.Ordinal),
            descending.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("username").GetString()));
        Assert.Equal(0, (await GetAsync(client, Users + "?search=no-match-" + Guid.NewGuid())).GetProperty("totalCount").GetInt32());
        Assert.Empty((await GetAsync(client, Users + query + "&page=3")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task RoleCatalogueMatchesExistingBundlesAndCombinedAccountRolesAreSorted()
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        await ChangeStaffAsync(host, admin, async (manager, user) =>
            Assert.True((await manager.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded));
        using var client = await SignInAsync(host, admin);
        var roles = (await GetAsync(client, Roles)).EnumerateArray().ToArray();
        var expected = new[] { StaffRoles.ManagementApprover, StaffRoles.FactoryManager, StaffRoles.StaffViewer,
            StaffRoles.OperationalViewer, StaffRoles.SystemAdmin }.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, roles.Select(row => row.GetProperty("code").GetString()));
        foreach (var role in roles)
        {
            AssertFields(role, ["code", "displayName", "permissions"]);
            var code = role.GetProperty("code").GetString()!;
            Assert.Equal(PermissionCatalogue.Definitions.Where(permission => permission.RoleCodes.Contains(code))
                .Select(permission => permission.Key).Order(StringComparer.Ordinal),
                role.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()));
        }
        var account = await GetAsync(client, Users + "/" + admin.Id);
        Assert.Equal(new[] { StaffRoles.FactoryManager, StaffRoles.SystemAdmin },
            account.GetProperty("roleCodes").EnumerateArray().Select(role => role.GetString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(StaffRoles.ManagementApprover)]
    [InlineData(StaffRoles.FactoryManager)]
    [InlineData(StaffRoles.StaffViewer)]
    [InlineData(StaffRoles.OperationalViewer)]
    public async Task DeniesEveryNonAdministrativeBundleIncludingOwnAccount(string? role)
    {
        await using var host = database.CreateHost();
        var staff = await CreateStaffAsync(host, role);
        using var client = await SignInAsync(host, staff);
        foreach (var path in new[] { Users, Users + "/" + staff.Id, Users + "/not-a-uuid", Roles })
        {
            using var response = await client.GetAsync(path);
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        }
    }

    [Theory]
    [InlineData("password")]
    [InlineData("inactive")]
    [InlineData("version")]
    [InlineData("roles")]
    public async Task ExistingSessionRespectsCurrentAccountAndGrants(string change)
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var client = await SignInAsync(host, admin);
        await GetAsync(client, Users);
        await ChangeStaffAsync(host, admin, async (manager, user) =>
        {
            if (change == "roles")
                Assert.True((await manager.RemoveFromRoleAsync(user, StaffRoles.SystemAdmin)).Succeeded);
            else
            {
                if (change == "password") user.MustChangePassword = true;
                if (change == "inactive") user.IsActive = false;
                if (change == "version") user.AuthorizationVersion++;
                Assert.True((await manager.UpdateAsync(user)).Succeeded);
            }
        });
        var status = change is "inactive" or "version" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
        var code = change == "password" ? "auth.passwordChangeRequired"
            : status == HttpStatusCode.Unauthorized ? "auth.required" : "auth.forbidden";
        foreach (var path in new[] { Users, Users + "/" + admin.Id, Roles })
        {
            using var response = await client.GetAsync(path);
            await AssertProblemAsync(response, status, code);
        }
    }

    [Theory]
    [InlineData(PermissionKeys.UsersRead)]
    [InlineData(PermissionKeys.UsersRolesAssign)]
    public async Task RoleCatalogueAcceptsEitherPermissionWithoutGrantingAccountRead(string removedPermission)
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var client = await SignInAsync(host, admin);
        var roleId = Inventory.Infrastructure.Identity.InventoryRoleCodes.SystemAdminId;
        await database.ExecuteAsMigratorAsync("DELETE FROM identity.role_permissions WHERE role_id = $1 AND permission_key = $2", roleId, removedPermission);
        try
        {
            Assert.Equal(5, (await GetAsync(client, Roles)).GetArrayLength());
            using var accounts = await client.GetAsync(Users);
            if (removedPermission == PermissionKeys.UsersRead)
                await AssertProblemAsync(accounts, HttpStatusCode.Forbidden, "auth.forbidden");
            else Assert.Equal(HttpStatusCode.OK, accounts.StatusCode);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("INSERT INTO identity.role_permissions (role_id, permission_key) VALUES ($1, $2)", roleId, removedPermission);
        }
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?page=100002&pageSize=1")]
    [InlineData("?page=1&page=2")]
    [InlineData("?sort=passwordHash")]
    [InlineData("?direction=sideways")]
    [InlineData("?active=1")]
    [InlineData("?email=synthetic@example.invalid")]
    [InlineData("?roleCodes=SYSTEM_ADMIN")]
    [InlineData("?search=%00")]
    [InlineData("?search=%0A")]
    public async Task RejectsUnsupportedOrUnboundedListQueries(string query)
    {
        await using var host = database.CreateHost();
        using var client = await SignInAsync(host, await CreateStaffAsync(host, StaffRoles.SystemAdmin));
        using var response = await client.GetAsync(Users + query);
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "request.invalid");
    }

    [Fact]
    public async Task RejectsLongSearchMalformedIdsAndUnsupportedDetailFilters()
    {
        await using var host = database.CreateHost();
        using var client = await SignInAsync(host, await CreateStaffAsync(host, StaffRoles.SystemAdmin));
        foreach (var path in new[] { Users + "?search=" + new string('x', 129), Users + "/not-a-uuid",
            Users + "/" + Guid.Empty, Users + "/" + Guid.NewGuid() + "?includeSecrets=true", Roles + "?page=1" })
        {
            using var response = await client.GetAsync(path);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "request.invalid");
        }
        using var missing = await client.GetAsync(Users + "/" + Guid.NewGuid());
        await AssertProblemAsync(missing, HttpStatusCode.NotFound, "resource.notFound");
    }

    private static void AssertFields(JsonElement row, string[] fields) =>
        Assert.Equal(fields, row.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

    private static async Task<HttpClient> SignInAsync(InventoryTestHost host, StaffFixture staff)
    {
        var client = CreateClient(host);
        using var login = await LoginAsync(client, staff, await GetCsrfAsync(client));
        return client;
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await ReadJsonAsync(response);
    }
}

// Authentication must reject these requests before any database access is needed.
public sealed class StaffAccountAnonymousTests
{
    [Theory]
    [InlineData("/api/v1/users")]
    [InlineData("/api/v1/users/11111111-1111-1111-1111-111111111111")]
    [InlineData("/api/v1/roles")]
    public async Task AnonymousRequestsCannotEnumerateAccountsOrRoles(string path)
    {
        await using var host = new InventoryTestHost("Development");
        using var client = CreateClient(host);
        using var response = await client.GetAsync(path);
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "auth.required");
    }
}
