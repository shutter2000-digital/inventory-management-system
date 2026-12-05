using System.Net;
using System.Text.Json;
using Inventory.Api.Auth;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.AuthorizationPolicyTests;

namespace Inventory.IntegrationTests;

public sealed class AccountSecurityTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Me = "/api/v1/auth/me";
    private const string Account = "/account";

    [Fact]
    public async Task RbacT11_DeniedChangesLeaveAccountAndSessionsUntouched()
    {
        await using var host = database.CreateHost(mapTestEndpoints: endpoints => MapChangeProbe(endpoints));
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var adminClient = await SignInAsync(host, admin);
        using var targetClient = await SignInAsync(host, target);
        var csrf = await GetCsrfAsync(adminClient);
        var originalAdmin = await ReadStateAsync(host, admin.Id);
        var originalTarget = await ReadStateAsync(host, target.Id);

        object[] deniedChanges =
        [
            new { targetUserId = admin.Id, actorId = target.Id, roleCodes = new[] { StaffRoles.SystemAdmin, StaffRoles.ManagementApprover } },
            new AccountSecurityChange(admin.Id, RoleCodes: []),
            new AccountSecurityChange(admin.Id, IsActive: false),
            new AccountSecurityChange(target.Id, RoleCodes: ["UNKNOWN_ROLE"]),
            new AccountSecurityChange(target.Id, RoleCodes: [StaffRoles.StaffViewer, StaffRoles.FactoryManager], ApprovalReference: "unverified")
        ];
        foreach (var change in deniedChanges)
        {
            using var response = await PostProbeAsync(adminClient, Account, change, csrf);
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");
        }

        await AssertUnchangedAsync(host, admin.Id, originalAdmin);
        await AssertUnchangedAsync(host, target.Id, originalTarget);
        Assert.Null(Assert.Single(await database.SessionsAsync(admin.Id)).RevokedAt);
        Assert.Null(Assert.Single(await database.SessionsAsync(target.Id)).RevokedAt);
        Assert.DoesNotContain(await database.AuditAsync(admin.Id), row => row.Action == "authorization.account.changed");
    }

    [Fact]
    public async Task RbacT12T19_VerifiedGrantAndRemovalRevokeEveryPriorSessionAndRecordEvidence()
    {
        var approvals = new SyntheticApprovals();
        await using var host = database.CreateHost(mapTestEndpoints: endpoints => MapChangeProbe(endpoints),
            configureServices: services => services.AddSingleton<IBusinessRoleGrantApprovalSource>(approvals));
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        var original = await ReadStateAsync(host, target.Id);
        approvals.Approval = new BusinessRoleGrantApproval("synthetic-company-approval", target.Id, [StaffRoles.FactoryManager]);
        using var adminClient = await SignInAsync(host, admin);
        using var firstTargetClient = await SignInAsync(host, target);
        using var secondTargetClient = await SignInAsync(host, target);
        var csrf = await GetCsrfAsync(adminClient);

        using var unmatchedApproval = await PostProbeAsync(adminClient, Account, new AccountSecurityChange(target.Id,
            RoleCodes: [StaffRoles.StaffViewer, StaffRoles.ManagementApprover], ApprovalReference: approvals.Approval.Reference), csrf);
        await AssertProblemAsync(unmatchedApproval, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");
        await AssertUnchangedAsync(host, target.Id, original);

        var grant = new AccountSecurityChange(target.Id, RoleCodes: [StaffRoles.StaffViewer, StaffRoles.FactoryManager],
            ApprovalReference: approvals.Approval.Reference);
        using var granted = await PostProbeAsync(adminClient, Account, grant, csrf);
        Assert.Equal(HttpStatusCode.NoContent, granted.StatusCode);
        var changed = await ReadStateAsync(host, target.Id);
        Assert.Equal(original.Version + 1, changed.Version);
        Assert.Contains(InventoryRoleCodes.FactoryManagerId, changed.Roles);
        Assert.Equal(2, (await database.SessionsAsync(target.Id)).Count);
        Assert.All(await database.SessionsAsync(target.Id), session => Assert.NotNull(session.RevokedAt));
        using var firstReplay = await firstTargetClient.GetAsync(Me);
        using var secondReplay = await secondTargetClient.GetAsync(Me);
        await AssertProblemAsync(firstReplay, HttpStatusCode.Unauthorized, "auth.required");
        await AssertProblemAsync(secondReplay, HttpStatusCode.Unauthorized, "auth.required");

        using var targetAfterGrant = await SignInAsync(host, target);
        using var grantedMe = await targetAfterGrant.GetAsync(Me);
        grantedMe.EnsureSuccessStatusCode();
        var capabilities = (await ReadJsonAsync(grantedMe)).GetProperty("permissions");
        Assert.Contains(capabilities.EnumerateArray(), entry => entry.GetString() == PermissionKeys.StockReceiptPost);

        using var unchanged = await PostProbeAsync(adminClient, Account, grant, csrf);
        Assert.Equal(HttpStatusCode.NoContent, unchanged.StatusCode);
        Assert.Equal(changed.Version, (await ReadStateAsync(host, target.Id)).Version);
        var evidence = Assert.Single(await database.AuditAsync(admin.Id), row => row.Action == "authorization.account.changed");
        using var audit = JsonDocument.Parse(evidence.Json);
        Assert.Equal(target.Id.ToString(), audit.RootElement.GetProperty("target_id").GetString());
        Assert.Equal(approvals.Approval.Reference, audit.RootElement.GetProperty("related_refs").GetProperty("approvalReference").GetString());
        Assert.Single(audit.RootElement.GetProperty("before_data").GetProperty("roleCodes").EnumerateArray());
        Assert.Equal(2, audit.RootElement.GetProperty("after_data").GetProperty("roleCodes").GetArrayLength());
        Assert.DoesNotContain(admin.Password, evidence.Json, StringComparison.Ordinal);

        using var removed = await PostProbeAsync(adminClient, Account, new AccountSecurityChange(target.Id,
            RoleCodes: [StaffRoles.StaffViewer]), csrf);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var afterRemoval = await ReadStateAsync(host, target.Id);
        Assert.Equal(changed.Version + 1, afterRemoval.Version);
        Assert.Equal(new[] { InventoryRoleCodes.StaffViewerId }, afterRemoval.Roles);
        using var revokedByRemoval = await targetAfterGrant.GetAsync(Me);
        await AssertProblemAsync(revokedByRemoval, HttpStatusCode.Unauthorized, "auth.required");
    }

    [Fact]
    public async Task AccountChangeRollsBackRoleVersionAndRevocationWhenAuditWriteFails()
    {
        await using var host = database.CreateHost(mapTestEndpoints: endpoints => MapChangeProbe(endpoints));
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var adminClient = await SignInAsync(host, admin);
        using var targetClient = await SignInAsync(host, target);
        var original = await ReadStateAsync(host, target.Id);
        await database.ExecuteAsMigratorAsync($"""
            ALTER TABLE control.audit_events ADD CONSTRAINT ck_ims008_test_reject_change
                CHECK (action <> 'authorization.account.changed' OR actor_id <> '{admin.Id:D}') NOT VALID
            """);
        try
        {
            using var rejected = await PostProbeAsync(adminClient, Account, new AccountSecurityChange(target.Id,
                IsActive: false, RoleCodes: []), await GetCsrfAsync(adminClient));
            await AssertProblemAsync(rejected, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertUnchangedAsync(host, target.Id, original);
            Assert.Null(Assert.Single(await database.SessionsAsync(target.Id)).RevokedAt);
            using var preserved = await targetClient.GetAsync(Me);
            preserved.EnsureSuccessStatusCode();
            Assert.DoesNotContain(await database.AuditAsync(admin.Id), item => item.Action == "authorization.account.changed");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT ck_ims008_test_reject_change");
        }
    }

    [Fact]
    public async Task RbacT11_ConcurrentAdministratorsCannotRemoveTheLastActiveAdministrator()
    {
        var isolated = new AuthenticationDatabaseFixture();
        try
        {
            await isolated.InitializeAsync();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var arrivals = 0;
            await using var host = isolated.CreateHost(mapTestEndpoints: endpoints =>
            {
                MapChangeProbe(endpoints);
                MapChangeProbe(endpoints, "/race", async ct =>
                {
                    if (Interlocked.Increment(ref arrivals) == 2)
                    {
                        gate.TrySetResult();
                    }
                    await gate.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
                });
            });
            var first = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
            using var firstClient = await SignInAsync(host, first);
            var firstCsrf = await GetCsrfAsync(firstClient);
            using var lastAdmin = await PostProbeAsync(firstClient, Account, new AccountSecurityChange(first.Id, RoleCodes: []),
                firstCsrf);
            await AssertProblemAsync(lastAdmin, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");
            Assert.Contains(await isolated.AuditAsync(first.Id), row => row.Action == "authorization.denied"
                && row.Json.Contains(nameof(AccessDecision.LastAdministrator), StringComparison.Ordinal));

            var second = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
            using var secondClient = await SignInAsync(host, second);
            var secondCsrf = await GetCsrfAsync(secondClient);
            var attempts = await Task.WhenAll(
                PostProbeAsync(firstClient, "/race", new AccountSecurityChange(second.Id, IsActive: false), firstCsrf),
                PostProbeAsync(secondClient, "/race", new AccountSecurityChange(first.Id, RoleCodes: []), secondCsrf));
            using var firstResult = attempts[0];
            using var secondResult = attempts[1];
            Assert.Equal(2, arrivals);
            Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Unauthorized },
                attempts.Select(response => response.StatusCode).Order());
            var firstState = await ReadStateAsync(host, first.Id);
            var secondState = await ReadStateAsync(host, second.Id);
            Assert.Single(new[] { firstState, secondState }, state => state.Active && state.Roles.Contains(InventoryRoleCodes.SystemAdminId));
        }
        finally
        {
            await isolated.DisposeAsync();
        }
    }

    [Fact]
    public async Task RbacT19_AdmittedMutationRechecksPermissionUnderTheAccountLock()
    {
        var reachedHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        await using var host = database.CreateHost(mapTestEndpoints: endpoints =>
        {
            MapChangeProbe(endpoints);
            endpoints.MapPost(Probe + "/admitted", async (StaffAuthorization authorization, InventoryDbContext context, CancellationToken ct) =>
            {
                reachedHandler.TrySetResult();
                await resume.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
                await using var transaction = await context.Database.BeginTransactionAsync(ct);
                var actor = await authorization.RevalidateForMutationAsync(ct);
                var decision = StaffAuthorization.Check(actor, [PermissionKeys.StockReceiptPost]);
                if (decision != AccessDecision.Allowed)
                {
                    return AuthorizationProblems.Denied(decision);
                }
                Interlocked.Increment(ref writes);
                await transaction.CommitAsync(ct);
                return Results.NoContent();
            }).RequirePermissions(PermissionKeys.StockReceiptPost);
        });
        var operatorAccount = await CreateStaffAsync(host, StaffRoles.FactoryManager);
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var operatorClient = await SignInAsync(host, operatorAccount);
        using var adminClient = await SignInAsync(host, admin);
        var inFlight = PostProbeAsync(operatorClient, "/admitted", csrf: await GetCsrfAsync(operatorClient));
        try
        {
            await reachedHandler.Task.WaitAsync(TimeSpan.FromSeconds(20));
            using var changed = await PostProbeAsync(adminClient, Account, new AccountSecurityChange(operatorAccount.Id, RoleCodes: []),
                await GetCsrfAsync(adminClient));
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        }
        finally
        {
            resume.TrySetResult();
        }
        using var denied = await inFlight;
        await AssertProblemAsync(denied, HttpStatusCode.Unauthorized, "auth.required");
        Assert.Equal(0, writes);
    }

    private static void MapChangeProbe(IEndpointRouteBuilder endpoints, string path = Account,
        Func<CancellationToken, Task>? beforeApply = null) =>
        endpoints.MapPost(Probe + path, async (AccountSecurityChange request, AccountSecurityChanges changes, CancellationToken ct) =>
        {
            if (beforeApply is not null)
            {
                await beforeApply(ct);
            }
            var decision = await changes.ApplyAsync(request, ct);
            return decision == AccessDecision.Allowed ? Results.NoContent() : AuthorizationProblems.Denied(decision);
        }).RequireAnyPermission(PermissionKeys.UsersRolesAssign, PermissionKeys.UsersStatusManage);

    private static async Task<HttpClient> SignInAsync(InventoryTestHost host, StaffFixture staff)
    {
        var client = CreateClient(host);
        try
        {
            using var response = await LoginAsync(client, staff, await GetCsrfAsync(client));
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<AccountState> ReadStateAsync(InventoryTestHost host, Guid userId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var user = await db.Users.AsNoTracking().SingleAsync(user => user.Id == userId);
        var roles = await db.UserRoles.Where(assignment => assignment.UserId == userId)
            .OrderBy(assignment => assignment.RoleId).Select(assignment => assignment.RoleId).ToArrayAsync();
        return new AccountState(user.IsActive, user.AuthorizationVersion, roles);
    }

    private static async Task AssertUnchangedAsync(InventoryTestHost host, Guid userId, AccountState expected)
    {
        var actual = await ReadStateAsync(host, userId);
        Assert.Equal(expected.Active, actual.Active);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.Roles, actual.Roles);
    }

    private sealed class SyntheticApprovals : IBusinessRoleGrantApprovalSource
    {
        public BusinessRoleGrantApproval? Approval { get; set; }

        public Task<BusinessRoleGrantApproval?> FindApprovedAsync(string reference, CancellationToken cancellationToken) =>
            Task.FromResult(Approval?.Reference == reference ? Approval : null);
    }

    private sealed record AccountState(bool Active, long Version, Guid[] Roles);
}
