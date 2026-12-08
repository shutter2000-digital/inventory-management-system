using System.Net;
using System.Text.Json;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StaffAccountWritesTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Users = "/api/v1/users";
    private const string Operations = "/api/v1/operations/";

    [Fact]
    public async Task CreateIsInactiveWithoutCredentialsAndReplaysExactlyOnce()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var other = await SignInAsync(host, StaffRoles.SystemAdmin);
        var key = Guid.NewGuid();
        var request = new { username = "synthetic-" + Guid.NewGuid().ToString("N"), displayName = "Synthetic staff", reason = "Approved staff record" };
        using var first = await WriteAsync(admin, HttpMethod.Post, Users, request, key);
        var row = await RequireJsonAsync(first, HttpStatusCode.Created);
        var id = Id(row);
        Assert.Equal($"{Users}/{id}", first.Headers.Location?.OriginalString);
        Assert.False(row.GetProperty("isActive").GetBoolean());
        Assert.True(row.GetProperty("mustChangePassword").GetBoolean());
        Assert.Empty(row.GetProperty("roleCodes").EnumerateArray());
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>(
            "SELECT password_hash IS NULL AND email IS NULL FROM identity.users WHERE id = $1", id));
        using var replay = await WriteAsync(admin, HttpMethod.Post, Users, request, key);
        Assert.Equal(row.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.Created)).GetRawText());
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        using var mismatch = await WriteAsync(admin, HttpMethod.Post, Users, request with { reason = "Different reason" }, key);
        await AssertProblemAsync(mismatch, HttpStatusCode.Conflict, "operation.keyConflict");
        using var duplicate = await WriteAsync(admin, HttpMethod.Post, Users, request);
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "users.usernameTaken");
        var recovered = await GetAsync(admin, Operations + key);
        var reference = Assert.Single(recovered.GetProperty("resultReferences").EnumerateArray());
        Assert.Equal(id, Id(reference));
        using var foreign = await other.Client.GetAsync(Operations + key);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var activate = await WriteAsync(admin, HttpMethod.Post, $"{Users}/{id}/set-status",
            new { isActive = true, expectedVersion = row.GetProperty("version").GetString(), reason = "Attempt activation" });
        await AssertProblemAsync(activate, HttpStatusCode.Conflict, "users.enrollmentPending");
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM control.audit_events a JOIN control.operation_receipts r ON a.operation_receipt_id = r.id
            WHERE r.client_operation_id = $1 AND a.scope = 'security'
            """, key));
    }

    [Fact]
    public async Task StatusRevokesSessionsAndRejectsStaleRevisionWhileReplayRetainsOriginalOutcome()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var target = await SignInAsync(host, StaffRoles.StaffViewer);
        var path = $"{Users}/{target.Staff.Id}/set-status";
        var basis = await GetAsync(admin, $"{Users}/{target.Staff.Id}");
        var request = new { isActive = false, expectedVersion = basis.GetProperty("version").GetString(), reason = "Staff offboarding" };
        var key = Guid.NewGuid();
        using var changed = await WriteAsync(admin, HttpMethod.Post, path, request, key);
        var inactive = await RequireJsonAsync(changed, HttpStatusCode.OK);
        Assert.False(inactive.GetProperty("isActive").GetBoolean());
        using var revoked = await target.Client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        using var stale = await WriteAsync(admin, HttpMethod.Post, path, request);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "resource.staleVersion");
        using var enabled = await WriteAsync(admin, HttpMethod.Post, path,
            new { isActive = true, expectedVersion = inactive.GetProperty("version").GetString(), reason = "Staff return" });
        Assert.True((await RequireJsonAsync(enabled, HttpStatusCode.OK)).GetProperty("isActive").GetBoolean());
        using var replay = await WriteAsync(admin, HttpMethod.Post, path, request, key);
        Assert.False((await RequireJsonAsync(replay, HttpStatusCode.OK)).GetProperty("isActive").GetBoolean());
        Assert.True((await GetAsync(admin, $"{Users}/{target.Staff.Id}")).GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task RoleEditingAndRecoveryStayUnavailableAndSelfDeactivationIsDenied()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var target = await SignInAsync(host, StaffRoles.StaffViewer);
        var adminPath = $"{Users}/{admin.Staff.Id}";
        var adminRow = await GetAsync(admin, adminPath);
        using var self = await WriteAsync(admin, HttpMethod.Post, adminPath + "/set-status",
            new { isActive = false, expectedVersion = adminRow.GetProperty("version").GetString(), reason = "Synthetic self check" });
        await AssertProblemAsync(self, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");

        var targetPath = $"{Users}/{target.Staff.Id}";
        var before = await GetAsync(admin, targetPath);
        var version = before.GetProperty("version").GetString();
        var forgedApproval = new { roleCodes = Array.Empty<string>(), expectedVersion = version,
            reason = "Synthetic unapproved removal", authorizationReference = "unverified-reference" };
        using var removal = await WriteAsync(admin, HttpMethod.Put, targetPath + "/roles", forgedApproval);
        Assert.Equal(HttpStatusCode.NotFound, removal.StatusCode);
        using var reset = await WriteAsync(admin, HttpMethod.Post, targetPath + "/password-reset",
            new { reason = "Synthetic reset", authorizationReference = "unverified-reference" });
        Assert.Equal(HttpStatusCode.NotFound, reset.StatusCode);
        Assert.Equal(before.GetRawText(), (await GetAsync(admin, targetPath)).GetRawText());
        using var session = await target.Client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
    }

    [Fact]
    public async Task RequireCurrentPermissionCsrfAndOperationKeyBeforeChangingAnAccount()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        var request = new { username = "synthetic-policy", displayName = "Synthetic staff", reason = "Test only" };
        using var denied = await WriteAsync(viewer, HttpMethod.Post, Users, request);
        await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        using var csrf = await WriteAsync(admin, HttpMethod.Post, Users, request, useCsrf: false);
        await AssertProblemAsync(csrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var missing = await WriteAsync(admin, HttpMethod.Post, Users, request, omitKey: true);
        await AssertProblemAsync(missing, HttpStatusCode.BadRequest, "operation.keyRequired");
        using var extra = await WriteAsync(admin, HttpMethod.Post, Users,
            new { request.username, request.displayName, request.reason, email = "synthetic@example.invalid" });
        await AssertProblemAsync(extra, HttpStatusCode.BadRequest, "request.invalid");
        Assert.False(await database.ReadScalarAsMigratorAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM identity.users WHERE normalized_user_name = 'SYNTHETIC-POLICY')"));
    }

    [Fact]
    public async Task SecurityAuditFailureRollsBackStatusSessionsAndReceipt()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var target = await SignInAsync(host, StaffRoles.StaffViewer);
        var path = $"{Users}/{target.Staff.Id}";
        var initial = await GetAsync(admin, path);
        var request = new { isActive = false, expectedVersion = initial.GetProperty("version").GetString(), reason = "Synthetic rollback check" };
        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync("""
            ALTER TABLE control.audit_events ADD CONSTRAINT test_reject_staff_status_audit
            CHECK (action <> 'SetStaffAccountStatus') NOT VALID
            """);
        try
        {
            using var failed = await WriteAsync(admin, HttpMethod.Post, path + "/set-status", request, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal(initial.GetRawText(), (await GetAsync(admin, path)).GetRawText());
            using var session = await target.Client.GetAsync("/api/v1/auth/me");
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            Assert.False(await database.ReadScalarAsMigratorAsync<bool>(
                "SELECT EXISTS(SELECT 1 FROM control.operation_receipts WHERE client_operation_id = $1)", key));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT test_reject_staff_status_audit");
        }
        using var retried = await WriteAsync(admin, HttpMethod.Post, path + "/set-status", request, key);
        Assert.False((await RequireJsonAsync(retried, HttpStatusCode.OK)).GetProperty("isActive").GetBoolean());
    }
}
