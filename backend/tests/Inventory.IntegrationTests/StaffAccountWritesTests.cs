using System.Net;
using System.Text.Json;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;

namespace Inventory.IntegrationTests;

public sealed class StaffAccountWritesTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Users = "/api/v1/users";

    [Fact]
    public async Task CreatesAnInactiveAccountWithoutRolesOrCredentialAndAuditsTheReason()
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        var username = $"synthetic.{Guid.NewGuid():N}"[..40];

        using var created = await SendAsync(client, HttpMethod.Post, Users, csrf,
            new { username, displayName = "  Synthetic New Staff  ", reason = "Synthetic onboarding request" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var account = await ReadJsonAsync(created);
        var id = account.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/users/{id}", created.Headers.Location?.OriginalString);
        Assert.Equal(username, account.GetProperty("username").GetString());
        Assert.Equal("Synthetic New Staff", account.GetProperty("displayName").GetString());
        Assert.False(account.GetProperty("isActive").GetBoolean());
        Assert.True(account.GetProperty("enrollmentPending").GetBoolean());
        Assert.True(account.GetProperty("mustChangePassword").GetBoolean());
        Assert.Empty(account.GetProperty("roleCodes").EnumerateArray());
        Assert.Equal(["createdAt", "displayName", "enrollmentPending", "id", "isActive", "mustChangePassword", "recoveryEmailHint",
            "roleCodes", "updatedAt", "username", "version"], account.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

        var audit = Assert.Single(await database.AuditAsync(admin.Id), row => row.Action == "authorization.account.created");
        using (var json = JsonDocument.Parse(audit.Json))
        {
            Assert.Equal(id.ToString(), json.RootElement.GetProperty("target_id").GetString());
            Assert.Equal("Synthetic onboarding request", json.RootElement.GetProperty("reason").GetString());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("before_data").ValueKind);
        }

        Assert.Equal(JsonValueKind.Null, account.GetProperty("recoveryEmailHint").ValueKind);

        // Until a setup link is used the account has no credential, so it cannot sign in.
        using var anonymous = CreateClient(host);
        using var login = await SendAsync(anonymous, HttpMethod.Post, "/api/v1/auth/login", await GetCsrfAsync(anonymous),
            new { username, password = "Synthetic!Guess-1234567" });
        await AssertProblemAsync(login, HttpStatusCode.Unauthorized, "auth.invalidCredentials");

        using var duplicate = await SendAsync(client, HttpMethod.Post, Users, csrf,
            new { username = username.ToUpperInvariant(), displayName = "Other", reason = "Synthetic duplicate" });
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "users.usernameTaken");
    }

    [Theory]
    [InlineData("""{"username":"ab","displayName":"Synthetic","reason":"Synthetic"}""")]
    [InlineData("""{"username":"-leading","displayName":"Synthetic","reason":"Synthetic"}""")]
    [InlineData("""{"username":"synthetic@example.invalid","displayName":"Synthetic","reason":"Synthetic"}""")]
    [InlineData("""{"username":"synthetic-name","displayName":"   ","reason":"Synthetic"}""")]
    [InlineData("""{"username":"synthetic-name","displayName":"Synthetic\u0007","reason":"Synthetic"}""")]
    [InlineData("""{"username":"synthetic-name","displayName":"Synthetic","reason":""}""")]
    [InlineData("""{"username":"synthetic-name","displayName":"Synthetic"}""")]
    [InlineData("""{"username":"synthetic-name","displayName":"Synthetic","reason":"Synthetic","email":"not-an-address"}""")]
    [InlineData("""{"username":"synthetic-name","displayName":"Synthetic","reason":"Synthetic","password":"Synthetic!123456"}""")]
    [InlineData("""{"username":"synthetic-name","displayName":"Synthetic","reason":"Synthetic","roleCodes":["SYSTEM_ADMIN"]}""")]
    public async Task RejectsInvalidOrUnsupportedCreateFields(string body)
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        using var response = await SendRawAsync(client, HttpMethod.Post, Users, csrf, body);
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "request.invalid");
        Assert.DoesNotContain(await database.AuditAsync(admin.Id), row => row.Action == "authorization.account.created");
    }

    [Fact]
    public async Task DeactivationRevokesSessionsRecordsReasonAndRejectsAStaleRetry()
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        using var targetClient = CreateClient(host);
        await SignInAsync(targetClient, target);
        var version = (await GetAsync(client, $"{Users}/{target.Id}")).GetProperty("version").GetString();
        var request = new { isActive = false, reason = "Synthetic leaver", expectedVersion = version };

        using var changed = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/set-status", csrf, request);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var account = await ReadJsonAsync(changed);
        Assert.False(account.GetProperty("isActive").GetBoolean());
        Assert.Equal((long.Parse(version!) + 1).ToString(), account.GetProperty("version").GetString());
        Assert.All(await database.SessionsAsync(target.Id), session => Assert.NotNull(session.RevokedAt));
        using (var me = await targetClient.GetAsync("/api/v1/auth/me"))
            await AssertProblemAsync(me, HttpStatusCode.Unauthorized, "auth.required");
        var audit = Assert.Single(await database.AuditAsync(admin.Id), row => row.Action == "authorization.account.changed");
        Assert.Contains("Synthetic leaver", audit.Json, StringComparison.Ordinal);

        // A retry of the same request, after an uncertain outcome, cannot apply the change a second time.
        using var retry = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/set-status", csrf, request);
        await AssertProblemAsync(retry, HttpStatusCode.Conflict, "resource.staleVersion");
        Assert.Single(await database.AuditAsync(admin.Id), row => row.Action == "authorization.account.changed");

        using var reactivated = await SendAsync(client, HttpMethod.Post, $"{Users}/{target.Id}/set-status", csrf,
            new { isActive = true, reason = "Synthetic return", expectedVersion = account.GetProperty("version").GetString() });
        Assert.True((await ReadJsonAsync(reactivated)).GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task RoleChangesApplyOnlyPermittedGrantsAndExplainEachDenial()
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        var path = $"{Users}/{target.Id}/roles";
        var version = (await GetAsync(client, $"{Users}/{target.Id}")).GetProperty("version").GetString();

        // Business-role grants stay denied until a reviewed approval source is configured (ADR 011).
        using var business = await SendAsync(client, HttpMethod.Put, path, csrf, new
        {
            roleCodes = new[] { StaffRoles.StaffViewer, StaffRoles.FactoryManager }, reason = "Synthetic promotion",
            authorizationReference = "SYNTHETIC-1", expectedVersion = version
        });
        var problem = await AssertProblemAsync(business, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");
        Assert.Contains("approval evidence", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);

        using var unknown = await SendAsync(client, HttpMethod.Put, path, csrf,
            new { roleCodes = new[] { "UNKNOWN_ROLE" }, reason = "Synthetic", expectedVersion = version });
        await AssertProblemAsync(unknown, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");

        using var self = await SendAsync(client, HttpMethod.Put, $"{Users}/{admin.Id}/roles", csrf, new
        {
            // Adding rather than removing keeps the last-administrator rule out of this self-change check.
            roleCodes = new[] { StaffRoles.SystemAdmin, StaffRoles.StaffViewer }, reason = "Synthetic",
            expectedVersion = (await GetAsync(client, $"{Users}/{admin.Id}")).GetProperty("version").GetString()
        });
        var selfProblem = await AssertProblemAsync(self, HttpStatusCode.Forbidden, "users.privilegeChangeDenied");
        Assert.Contains("your own", selfProblem.GetProperty("detail").GetString(), StringComparison.Ordinal);

        Assert.Equal(version, (await GetAsync(client, $"{Users}/{target.Id}")).GetProperty("version").GetString());

        // Removing a business role and granting the administrative role need no business approval evidence.
        using var changed = await SendAsync(client, HttpMethod.Put, path, csrf,
            new { roleCodes = new[] { StaffRoles.SystemAdmin }, reason = "Synthetic administrator cover", expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var account = await ReadJsonAsync(changed);
        Assert.Equal(StaffRoles.SystemAdmin, Assert.Single(account.GetProperty("roleCodes").EnumerateArray()).GetString());

        using var stale = await SendAsync(client, HttpMethod.Put, path, csrf,
            new { roleCodes = Array.Empty<string>(), reason = "Synthetic", expectedVersion = version });
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "resource.staleVersion");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(StaffRoles.ManagementApprover)]
    [InlineData(StaffRoles.FactoryManager)]
    [InlineData(StaffRoles.StaffViewer)]
    [InlineData(StaffRoles.OperationalViewer)]
    public async Task DeniesEveryNonAdministrativeBundle(string? role)
    {
        await using var host = database.CreateHost();
        var staff = await CreateStaffAsync(host, role);
        var target = await CreateStaffAsync(host, StaffRoles.StaffViewer);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, staff);
        var requests = new (HttpMethod Method, string Path, object Body)[]
        {
            (HttpMethod.Post, Users, new { username = "synthetic-denied", displayName = "Synthetic", reason = "Synthetic" }),
            (HttpMethod.Post, $"{Users}/{target.Id}/set-status", new { isActive = false, reason = "Synthetic", expectedVersion = "1" }),
            (HttpMethod.Put, $"{Users}/{target.Id}/roles", new { roleCodes = Array.Empty<string>(), reason = "Synthetic", expectedVersion = "1" })
        };
        foreach (var (method, path, body) in requests)
        {
            using var response = await SendAsync(client, method, path, csrf, body);
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        }
    }

    [Fact]
    public async Task RejectsMissingCsrfMalformedIdsAndUnknownAccounts()
    {
        await using var host = database.CreateHost();
        var admin = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        using var client = CreateClient(host);
        var csrf = await SignInAsync(client, admin);
        var body = new { isActive = false, reason = "Synthetic", expectedVersion = "1" };

        using var noCsrf = await SendAsync(client, HttpMethod.Post, $"{Users}/{Guid.NewGuid()}/set-status", null, body);
        await AssertProblemAsync(noCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var malformed = await SendAsync(client, HttpMethod.Post, $"{Users}/not-a-uuid/set-status", csrf, body);
        await AssertProblemAsync(malformed, HttpStatusCode.BadRequest, "request.invalid");
        using var missing = await SendAsync(client, HttpMethod.Post, $"{Users}/{Guid.NewGuid()}/set-status", csrf, body);
        await AssertProblemAsync(missing, HttpStatusCode.NotFound, "resource.notFound");
        using var text = new HttpRequestMessage(HttpMethod.Post, $"{Users}/{Guid.NewGuid()}/set-status")
        {
            Content = new StringContent("isActive=false")
        };
        text.Headers.Add("X-CSRF-Token", csrf);
        // The route accepts only JSON, so the fail-closed policy refuses a body routing cannot match.
        using var unsupported = await client.SendAsync(text);
        await AssertProblemAsync(unsupported, HttpStatusCode.Forbidden, "auth.forbidden");
    }

    internal static async Task<string> SignInAsync(HttpClient client, StaffFixture staff)
    {
        using var login = await LoginAsync(client, staff, await GetCsrfAsync(client));
        return await GetCsrfAsync(client);
    }

    internal static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? csrf, object body) =>
        SendRawAsync(client, method, path, csrf, JsonSerializer.Serialize(body));

    internal static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, HttpMethod method, string path, string? csrf, string body)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        };
        if (csrf is not null) request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request);
    }

    internal static async Task<JsonElement> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJsonAsync(response);
    }
}
