using System.Net;
using System.Net.Http.Json;
using Inventory.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;

namespace Inventory.IntegrationTests;

public sealed class DemoCredentialTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task AnExpiredOrCrossAccountTokenCannotSetAPassword()
    {
        var clock = new CredentialClock();
        await using var host = database.CreateHost(clock);
        var account = await CreateAsync(host);
        var other = await CreateAsync(host);
        var token = await GenerateAsync(host, account.Id);
        Assert.Equal(StaffCredentialResult.InvalidCredential,
            await CompleteAsync(host, other.Id, token, NewPassword()));
        clock.UtcNow += TimeSpan.FromMinutes(15);
        Assert.Equal(StaffCredentialResult.InvalidCredential,
            await CompleteAsync(host, account.Id, token, NewPassword()));
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>(
            "SELECT password_hash IS NULL AND NOT is_active FROM identity.users WHERE id = $1", account.Id));
    }

    [Fact]
    public async Task ConcurrentEnrollmentConsumesTheCredentialOnceAndLeavesActivationToTheAdministrator()
    {
        await using var host = database.CreateHost();
        var account = await CreateAsync(host);
        var token = await GenerateAsync(host, account.Id);
        var results = await Task.WhenAll(CompleteAsync(host, account.Id, token, NewPassword()),
            CompleteAsync(host, account.Id, token, NewPassword()));
        Assert.Single(results, outcome => outcome == StaffCredentialResult.Success);
        Assert.Single(results, outcome => outcome == StaffCredentialResult.InvalidCredential);
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT password_hash IS NOT NULL AND NOT is_active AND NOT must_change_password
            FROM identity.users WHERE id = $1
            """, account.Id));
        var audit = Assert.Single(await database.AuditAsync(account.Id), row => row.Action == "auth.credential.enrolled");
        Assert.DoesNotContain(token, audit.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecoveryRevokesExistingSessionsAndEveryOutstandingCredentialLink()
    {
        await using var host = database.CreateHost();
        var account = await CreateAsync(host, active: true);
        using var client = host.CreateClient();
        using var signIn = await LoginAsync(client, account, await GetCsrfAsync(client));
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var token = await GenerateAsync(host, account.Id);
        var outstanding = await GenerateAsync(host, account.Id);
        var password = NewPassword();
        Assert.Equal(StaffCredentialResult.RejectedPassword, await CompleteAsync(host, account.Id, token, "weak"));
        Assert.Equal(StaffCredentialResult.Success, await CompleteAsync(host, account.Id, token, password));
        Assert.Equal(StaffCredentialResult.InvalidCredential, await CompleteAsync(host, account.Id, outstanding, NewPassword()));
        using var session = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, session.StatusCode);
        using var newClient = host.CreateClient();
        using var login = await LoginAsync(newClient, account with { Password = password }, await GetCsrfAsync(newClient));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var audit = Assert.Single(await database.AuditAsync(account.Id), row => row.Action == "auth.credential.recovered");
        Assert.DoesNotContain(token, audit.Json, StringComparison.Ordinal);
        Assert.DoesNotContain(password, audit.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DemoCredentialEndpointIsUnavailableOnTheRegularTestDatabaseEvenWhenRequested()
    {
        await using var host = database.CreateHost(settings: new Dictionary<string, string?> { ["Identity:DemoCredentialHandoff"] = "true" });
        using var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/demo-credentials/complete",
            new { accountId = Guid.NewGuid(), token = "demo", password = "demo" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<StaffFixture> CreateAsync(InventoryTestHost host, bool active = false)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
        var password = NewPassword();
        var account = new InventoryUser { UserName = $"demo-{Guid.NewGuid():N}", DisplayName = "Demo Staff", IsActive = active };
        Assert.True((active ? await users.CreateAsync(account, password) : await users.CreateAsync(account)).Succeeded);
        return new(account.Id, account.UserName, account.DisplayName, password);
    }

    private static async Task<string> GenerateAsync(InventoryTestHost host, Guid id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
        return await users.GeneratePasswordResetTokenAsync(Assert.IsType<InventoryUser>(await users.FindByIdAsync(id.ToString())));
    }

    private static async Task<StaffCredentialResult> CompleteAsync(InventoryTestHost host, Guid id, string token, string password)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StaffAuthentication>()
            .CompleteDemoCredentialAsync(id, token, password, CancellationToken.None);
    }

    private static string NewPassword() => $"Synthetic!Password1-{Guid.NewGuid():N}";

    private sealed class CredentialClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
