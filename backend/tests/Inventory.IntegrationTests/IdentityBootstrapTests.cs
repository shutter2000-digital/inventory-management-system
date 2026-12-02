using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Inventory.IntegrationTests;

public sealed class IdentityBootstrapTests
{
    [Fact]
    public async Task RuntimePersistsNamedUsersAndBootstrapRefusesExistingAccountsOrGrants()
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, timeout.Token);
        await InventoryPersistence.ApplyMigrationsAsync(migration, timeout.Token);

        await using var factory = ApiHealthTests.CreateFactory("Production", runtime);
        var password = TemporaryPassword();
        Guid accountId;
        DateTimeOffset createdAt;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
            var account = new InventoryUser
            {
                UserName = "synthetic-staff",
                DisplayName = "Synthetic Staff",
                IsActive = true,
                AuthorizationVersion = 4,
                MustChangePassword = false
            };

            Assert.True((await users.CreateAsync(account, password)).Succeeded);
            accountId = account.Id;
            createdAt = account.CreatedAt;
            Assert.NotEqual(Guid.Empty, accountId);
            Assert.NotEqual(default, createdAt);
            Assert.Equal(TimeSpan.Zero, createdAt.Offset);
            Assert.Null(account.Email);
            Assert.Equal("SYNTHETIC-STAFF", account.NormalizedUserName);
            Assert.NotNull(account.PasswordHash);
            Assert.NotEqual(password, account.PasswordHash);
            Assert.NotNull(account.SecurityStamp);
            Assert.NotNull(account.ConcurrencyStamp);
            Assert.True(account.LockoutEnabled);
            Assert.True(await users.CheckPasswordAsync(account, password));
            var eligibility = scope.ServiceProvider.GetRequiredService<AccountSignInEligibility>();
            Assert.True(eligibility.CanSignIn(account));

            var duplicate = await users.CreateAsync(new InventoryUser
            {
                UserName = "SYNTHETIC-STAFF",
                DisplayName = "Duplicate staff"
            }, TemporaryPassword());
            Assert.Contains(duplicate.Errors, error => error.Code == "DuplicateUserName");

            var bootstrap = scope.ServiceProvider.GetRequiredService<AdminBootstrap>();
            Assert.Equal(AdminBootstrapResult.UsernameExists, await bootstrap.RunAsync(
                new AdminBootstrapOptions("SYNTHETIC-STAFF", "Different display", TemporaryPassword()), timeout.Token));
            Assert.Empty(await users.GetRolesAsync(account));
            Assert.True(await users.CheckPasswordAsync(account, password));

            account.IsActive = false;
            account.AuthorizationVersion++;
            Assert.True((await users.UpdateAsync(account)).Succeeded);
            Assert.True((await users.AddToRoleAsync(account, InventoryRoleCodes.SystemAdmin)).Succeeded);
            Assert.Equal(AdminBootstrapResult.AdministratorAlreadyExists, await bootstrap.RunAsync(
                new AdminBootstrapOptions("synthetic-new", "Different staff", TemporaryPassword()), timeout.Token));
        }

        await using var reloaded = factory.Services.CreateAsyncScope();
        var context = reloaded.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var persisted = await context.Users.SingleAsync(timeout.Token);
        Assert.Equal(accountId, persisted.Id);
        Assert.Equal(createdAt.ToUnixTimeMilliseconds(), persisted.CreatedAt.ToUnixTimeMilliseconds());
        Assert.True(persisted.UpdatedAt >= persisted.CreatedAt);
        Assert.Equal(TimeSpan.Zero, persisted.UpdatedAt.Offset);
        Assert.False(persisted.IsActive);
        Assert.False(reloaded.ServiceProvider.GetRequiredService<AccountSignInEligibility>().CanSignIn(persisted));
        Assert.Equal(5, persisted.AuthorizationVersion);
        Assert.False(persisted.MustChangePassword);
        Assert.Empty(await context.AdminBootstrapRecords.ToListAsync(timeout.Token));

        context.Users.Add(new InventoryUser
        {
            UserName = "synthetic-staff-duplicate",
            NormalizedUserName = "SYNTHETIC-STAFF",
            DisplayName = "Duplicate staff"
        });
        var rejected = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(timeout.Token));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(rejected.InnerException).SqlState);
    }

    [Fact]
    public async Task BootstrapIsAtomicUnderConcurrentRequestsAndSafeToRepeat()
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, timeout.Token);
        await InventoryPersistence.ApplyMigrationsAsync(migration, timeout.Token);
        await using var factory = ApiHealthTests.CreateFactory("Production", runtime);

        async Task<AdminBootstrapResult> ProvisionAsync(string username, string displayName, string password)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AdminBootstrap>().RunAsync(
                new AdminBootstrapOptions(username, displayName, password), timeout.Token);
        }

        Assert.Equal(AdminBootstrapResult.IdentityRejected, await ProvisionAsync("synthetic-admin", "Synthetic Admin", "weak"));

        var candidates = new[]
        {
            (Username: "synthetic-admin-a", Password: TemporaryPassword()),
            (Username: "synthetic-admin-b", Password: TemporaryPassword())
        };
        var results = await Task.WhenAll(candidates.Select(candidate =>
            ProvisionAsync(candidate.Username, "Synthetic Admin", candidate.Password)));
        Assert.Single(results, result => result == AdminBootstrapResult.Provisioned);
        Assert.Single(results, result => result == AdminBootstrapResult.AdministratorAlreadyExists);
        var winner = candidates[Array.IndexOf(results, AdminBootstrapResult.Provisioned)];

        var replacement = TemporaryPassword();
        Assert.Equal(AdminBootstrapResult.AlreadyProvisioned,
            await ProvisionAsync(winner.Username.ToUpperInvariant(), "Replacement Name", replacement));
        await InventoryPersistence.ApplyMigrationsAsync(migration, timeout.Token);

        await using var verification = factory.Services.CreateAsyncScope();
        var context = verification.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var users = verification.ServiceProvider.GetRequiredService<UserManager<InventoryUser>>();
        var account = await context.Users.SingleAsync(timeout.Token);
        var marker = await context.AdminBootstrapRecords.SingleAsync(timeout.Token);
        Assert.Equal(account.Id, marker.UserId);
        Assert.Equal(TimeSpan.Zero, marker.ProvisionedAt.Offset);
        Assert.True(marker.ProvisionedAt >= account.CreatedAt);
        Assert.Equal(winner.Username, account.UserName);
        Assert.Equal("Synthetic Admin", account.DisplayName);
        Assert.True(account.IsActive);
        Assert.True(account.MustChangePassword);
        Assert.Equal(1, account.AuthorizationVersion);
        Assert.Equal([InventoryRoleCodes.SystemAdmin], await users.GetRolesAsync(account));
        Assert.True(await users.CheckPasswordAsync(account, winner.Password));
        Assert.False(await users.CheckPasswordAsync(account, replacement));
    }

    private static string TemporaryPassword() => $"Test-only!A1{Guid.NewGuid():N}";
}
