using System.Net;
using System.Net.Http.Json;
using Inventory.Api.Auth;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;

namespace Inventory.IntegrationTests;

public sealed class AuthorizationPolicyTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    internal const string Probe = "/api/v1/test-authorization";
    private const string Auth = "/api/v1/auth";

    [Fact]
    public async Task ExplicitPoliciesAndAntiforgeryDenyUnauthorizedOperationsBeforeTheirHandler()
    {
        var writes = 0;
        await using var host = database.CreateHost(mapTestEndpoints: endpoints =>
        {
            var group = endpoints.MapGroup(Probe);
            group.MapPost("/write", () =>
            {
                Interlocked.Increment(ref writes);
                return TypedResults.NoContent();
            }).RequirePermissions(PermissionKeys.MaterialsCreate);
            group.MapGet("/named", () => TypedResults.NoContent()).RequireAuthorization(PermissionPolicies.For(PermissionKeys.MaterialsRead));
            group.MapGet("/all", () => TypedResults.NoContent()).RequirePermissions(PermissionKeys.MaterialsRead, PermissionKeys.MaterialsCreate);
            group.MapGet("/any", () => TypedResults.NoContent()).RequireAnyPermission(PermissionKeys.MaterialsRead, PermissionKeys.MaterialsCreate);
            group.MapGet("/unknown", () => TypedResults.NoContent()).RequireAuthorization(PermissionPolicies.For("unreviewed.permission"));
            group.MapGet("/unknown-alternative", () => TypedResults.NoContent()).RequireAnyPermission(PermissionKeys.MaterialsRead, "unreviewed.permission");
            group.MapGet("/implicit", () => TypedResults.NoContent());
            group.MapGet("/plain", () => TypedResults.NoContent()).RequireAuthorization();
            group.MapGet("/role-only", () => TypedResults.NoContent()).RequireAuthorization(
                new AuthorizationPolicyBuilder().RequireRole(StaffRoles.StaffViewer).Build());
            group.MapGet("/unreviewed-public", () => TypedResults.NoContent()).AllowAnonymous();
        });

        using var anonymous = CreateClient(host);
        using var denied = await anonymous.GetAsync(Probe + "/named");
        await AssertProblemAsync(denied, HttpStatusCode.Unauthorized, "auth.required");

        var viewer = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var viewerClient = CreateClient(host);
        using var viewerLogin = await LoginAsync(viewerClient, viewer, await GetCsrfAsync(viewerClient));
        var viewerCsrf = await GetCsrfAsync(viewerClient);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var deniedWrite = await PostProbeAsync(viewerClient, "/write", new { actorId = Guid.Empty }, viewerCsrf);
            await AssertProblemAsync(deniedWrite, HttpStatusCode.Forbidden, "auth.forbidden");
        }
        Assert.Equal(0, writes);
        var audit = Assert.Single(await database.AuditAsync(viewer.Id), row => row.Action == "authorization.denied");
        Assert.Contains(PermissionKeys.MaterialsCreate, audit.Json, StringComparison.Ordinal);
        Assert.Contains("correlation_id", audit.Json, StringComparison.Ordinal);
        Assert.DoesNotContain(viewer.Password, audit.Json, StringComparison.Ordinal);
        Assert.DoesNotContain(viewerCsrf, audit.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("actorId", audit.Json, StringComparison.Ordinal);

        foreach (var path in new[] { "/all", "/unknown", "/unknown-alternative", "/implicit", "/plain", "/role-only", "/unreviewed-public" })
        {
            using var response = await viewerClient.GetAsync(Probe + path);
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        }
        foreach (var path in new[] { "/named", "/any" })
        {
            using var response = await viewerClient.GetAsync(Probe + path);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        var manager = await CreateStaffAsync(host, StaffRoles.FactoryManager);
        using var managerClient = CreateClient(host);
        using var managerLogin = await LoginAsync(managerClient, manager, await GetCsrfAsync(managerClient));
        using var missingCsrf = await PostProbeAsync(managerClient, "/write");
        await AssertProblemAsync(missingCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var invalidCsrf = await PostProbeAsync(managerClient, "/write", csrf: "invalid-token");
        await AssertProblemAsync(invalidCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        Assert.Equal(0, writes);
        using var allowed = await PostProbeAsync(managerClient, "/write", csrf: await GetCsrfAsync(managerClient));
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal(1, writes);
    }

    [Fact]
    public async Task RbacT20_SessionReportsTheLiveRoleUnionAndRejectsClientClaims()
    {
        await using var host = database.CreateHost();
        var member = await CreateStaffAsync(host, StaffRoles.OperationalViewer);
        await ChangeStaffAsync(host, member, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.StaffViewer)).Succeeded));

        using var client = CreateClient(host);
        var token = await GetCsrfAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, Auth + "/login");
        request.Headers.Add("X-CSRF-Token", token);
        request.Content = JsonContent.Create(new
        {
            member.Username,
            member.Password,
            userId = Guid.NewGuid(),
            roles = new[] { StaffRoles.SystemAdmin },
            permissions = new[] { PermissionKeys.UsersRolesAssign }
        });
        using var rejected = await client.SendAsync(request);
        await AssertProblemAsync(rejected, HttpStatusCode.BadRequest, "request.invalid");
        using var login = await LoginAsync(client, member, token);
        login.EnsureSuccessStatusCode();
        var session = await ReadJsonAsync(login);
        Assert.Equal(member.Id, session.GetProperty("userId").GetGuid());
        Assert.Equal(new[] { StaffRoles.OperationalViewer, StaffRoles.StaffViewer },
            session.GetProperty("roles").EnumerateArray().Select(role => role.GetString()));
        Assert.Equal(new[]
        {
            PermissionKeys.AdjustmentsRead, PermissionKeys.CountsRead, PermissionKeys.JobsRead, PermissionKeys.MaterialsRead,
            PermissionKeys.ReportsRead, PermissionKeys.StockBalanceRead, PermissionKeys.StockMovementsRead, PermissionKeys.SuppliersRead
        }, Permissions(session));

        // Simulate an imported membership change without cookie regeneration or a request cache.
        await database.ExecuteAsMigratorAsync($"""
            DELETE FROM identity.user_roles
            WHERE user_id = '{member.Id:D}' AND role_id = '{InventoryRoleCodes.StaffViewerId:D}'
            """);
        using var me = await client.GetAsync(Auth + "/me");
        me.EnsureSuccessStatusCode();
        Assert.Equal(new[] { PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead }, Permissions(await ReadJsonAsync(me)));
    }

    [Fact]
    public async Task RbacT09T10_LookupUsesScopedDtoAndRestrictedRecordsAreUndisclosed()
    {
        await using var host = database.CreateHost(mapTestEndpoints: MapReadProbes);
        var operational = await CreateStaffAsync(host, StaffRoles.OperationalViewer);
        using var operationalClient = CreateClient(host);
        using var operationalLogin = await LoginAsync(operationalClient, operational, await GetCsrfAsync(operationalClient));
        using var lookup = await operationalClient.GetAsync(Probe + "/balance/IT-060");
        lookup.EnsureSuccessStatusCode();
        var restricted = await ReadJsonAsync(lookup);
        Assert.Equal(new[] { "available", "code", "name", "unit" },
            restricted.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("4.5", restricted.GetProperty("available").GetString());
        using var pending = await operationalClient.GetAsync(Probe + "/balance/IT-061");
        pending.EnsureSuccessStatusCode();
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await ReadJsonAsync(pending)).GetProperty("available").ValueKind);
        using var archivedLookup = await operationalClient.GetAsync(Probe + "/balance/ARCHIVED");
        await AssertProblemAsync(archivedLookup, HttpStatusCode.NotFound, "resource.notFound");

        var prohibited = new[]
        {
            PermissionKeys.SuppliersRead, PermissionKeys.JobsRead, PermissionKeys.StockMovementsRead,
            PermissionKeys.AuditBusinessRead, PermissionKeys.AuditSecurityRead, PermissionKeys.ReportsRead, PermissionKeys.ReportsExport
        };
        foreach (var permission in prohibited)
        {
            using var response = await operationalClient.GetAsync(Probe + "/" + permission);
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        }

        var standard = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var standardClient = CreateClient(host);
        using var standardLogin = await LoginAsync(standardClient, standard, await GetCsrfAsync(standardClient));
        using var archived = await standardClient.GetAsync(Probe + "/balance/ARCHIVED");
        archived.EnsureSuccessStatusCode();
        Assert.True((await ReadJsonAsync(archived)).TryGetProperty("materialId", out _));
        foreach (var permission in prohibited.Take(3))
        {
            using var response = await standardClient.GetAsync(Probe + "/" + permission);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        using var viewerAudit = await standardClient.GetAsync(Probe + "/" + PermissionKeys.AuditBusinessRead);
        await AssertProblemAsync(viewerAudit, HttpStatusCode.Forbidden, "auth.forbidden");

        var administrator = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var adminClient = CreateClient(host);
        using var adminLogin = await LoginAsync(adminClient, administrator, await GetCsrfAsync(adminClient));
        using var noBusiness = await adminClient.GetAsync(Probe + "/balance/IT-060");
        await AssertProblemAsync(noBusiness, HttpStatusCode.Forbidden, "auth.forbidden");
        using var securityAudit = await adminClient.GetAsync(Probe + "/" + PermissionKeys.AuditSecurityRead);
        Assert.Equal(HttpStatusCode.NoContent, securityAudit.StatusCode);
        await ChangeStaffAsync(host, administrator, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.OperationalViewer)).Succeeded));
        using var combined = await adminClient.GetAsync(Probe + "/balance/IT-060");
        combined.EnsureSuccessStatusCode();
        Assert.False((await ReadJsonAsync(combined)).TryGetProperty("materialId", out _));
        using var combinedMovements = await adminClient.GetAsync(Probe + "/" + PermissionKeys.StockMovementsRead);
        await AssertProblemAsync(combinedMovements, HttpStatusCode.Forbidden, "auth.forbidden");
    }

    [Fact]
    public async Task RbacT05T06_ApprovalUsesThePersistedRequesterInsteadOfTheRequestBody()
    {
        var accepted = 0;
        await using var host = database.CreateHost(mapTestEndpoints: endpoints =>
            endpoints.MapPost(Probe + "/approval", async (ApprovalProbe input, InventoryDbContext context,
                StaffAuthorization authorization, CancellationToken ct) =>
            {
                var owner = await context.Database.SqlQuery<Guid>($"""
                    SELECT requester_id AS "Value" FROM public.ims_008_test_requests WHERE id = {input.RequestId}
                    """).SingleOrDefaultAsync(ct);
                var decision = IndependentApproval.Check(authorization.Actor, ApprovalKind.Adjustment, owner);
                if (decision != AccessDecision.Allowed)
                {
                    return AuthorizationProblems.Denied(decision);
                }

                Interlocked.Increment(ref accepted);
                return Results.NoContent();
            }).RequirePermissions(PermissionKeys.AdjustmentsApprove));
        var requester = await CreateStaffAsync(host, StaffRoles.ManagementApprover);
        await ChangeStaffAsync(host, requester, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded));
        var reviewer = await CreateStaffAsync(host, StaffRoles.ManagementApprover);
        var factoryManager = await CreateStaffAsync(host, StaffRoles.FactoryManager);
        var requestId = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync($"""
            CREATE TABLE public.ims_008_test_requests (id uuid PRIMARY KEY, requester_id uuid NOT NULL);
            GRANT SELECT ON public.ims_008_test_requests TO ims_runtime;
            INSERT INTO public.ims_008_test_requests VALUES ('{requestId:D}', '{requester.Id:D}');
            """);

        using var requesterClient = CreateClient(host);
        using var requesterLogin = await LoginAsync(requesterClient, requester, await GetCsrfAsync(requesterClient));
        using var self = await PostProbeAsync(requesterClient, "/approval", new ApprovalProbe(requestId, reviewer.Id),
            await GetCsrfAsync(requesterClient));
        await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");

        using var factoryClient = CreateClient(host);
        using var factoryLogin = await LoginAsync(factoryClient, factoryManager, await GetCsrfAsync(factoryClient));
        using var unauthorized = await PostProbeAsync(factoryClient, "/approval", new ApprovalProbe(requestId, reviewer.Id),
            await GetCsrfAsync(factoryClient));
        await AssertProblemAsync(unauthorized, HttpStatusCode.Forbidden, "auth.forbidden");
        Assert.Equal(0, accepted);

        using var reviewerClient = CreateClient(host);
        using var reviewerLogin = await LoginAsync(reviewerClient, reviewer, await GetCsrfAsync(reviewerClient));
        using var allowed = await PostProbeAsync(reviewerClient, "/approval", new ApprovalProbe(requestId, reviewer.Id),
            await GetCsrfAsync(reviewerClient));
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal(1, accepted);
    }

    internal static async Task<HttpResponseMessage> PostProbeAsync(HttpClient client, string path, object? body = null, string? csrf = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Probe + path);
        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        return await client.SendAsync(request);
    }

    private static string?[] Permissions(System.Text.Json.JsonElement session) =>
        session.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()).ToArray();

    private static void MapReadProbes(IEndpointRouteBuilder endpoints)
    {
        var fixtures = new[]
        {
            new LookupFixture("IT-060", "Synthetic material", "metre", true, "4.5"),
            new LookupFixture("IT-061", "Synthetic pending material", "metre", true, null),
            new LookupFixture("ARCHIVED", "Synthetic archived material", "metre", false, "0")
        };
        var group = endpoints.MapGroup(Probe);
        group.MapGet("/balance/{code}", async (string code, HttpContext http,
            StaffAuthorization authorization, IAuthorizationService policies) =>
        {
            var scope = InventoryReadVisibility.StockBalances(authorization.Actor);
            var item = fixtures.SingleOrDefault(candidate =>
                candidate.Code == code && InventoryReadVisibility.IncludesMaterial(scope, candidate.Active));
            var accessible = await policies.AuthorizeAsync(http.User, new ResourceVisibility(item is not null),
                PermissionPolicies.For(PermissionKeys.StockBalanceRead));
            if (!accessible.Succeeded || item is null)
            {
                return AuthorizationProblems.Denied(AccessDecision.ResourceHidden);
            }
            return scope == InventoryReadScope.OperationalLookup
                ? Results.Ok(new OperationalStockLookup(item.Code, item.Name, item.Unit, item.Available))
                : Results.Ok(new { materialId = item.Id, item.Code, item.Name, item.Unit, item.Available, item.Active });
        }).RequirePermissions(PermissionKeys.MaterialsRead, PermissionKeys.StockBalanceRead);

        foreach (var permission in new[]
        {
            PermissionKeys.SuppliersRead, PermissionKeys.JobsRead, PermissionKeys.StockMovementsRead,
            PermissionKeys.AuditBusinessRead, PermissionKeys.AuditSecurityRead, PermissionKeys.ReportsRead, PermissionKeys.ReportsExport
        })
        {
            group.MapGet("/" + permission, () => TypedResults.NoContent()).RequirePermissions(permission);
        }
    }

    private sealed record LookupFixture(string Code, string Name, string Unit, bool Active, string? Available)
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed record ApprovalProbe(Guid RequestId, Guid RequesterId);
}
