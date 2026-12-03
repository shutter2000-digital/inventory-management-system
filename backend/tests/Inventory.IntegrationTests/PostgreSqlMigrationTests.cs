using System.Net;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Inventory.IntegrationTests;

public sealed class PostgreSqlMigrationTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData("20261201095933_FoundationSchemas", 1)]
    [InlineData("20261202153646_IdentityPersistence", 2)]
    public async Task AuthMigrationSupportsCleanDatabasesAndExistingSchemaUpgrades(string? previousMigration, int appliedCount)
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var cancellationToken = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, cancellationToken, previousMigration is not null);

        if (previousMigration is not null)
        {
            await using var previous = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
                .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public"))
                .Options);
            await previous.GetService<IMigrator>().MigrateAsync(previousMigration, cancellationToken);
            Assert.Equal(appliedCount, (await previous.Database.GetAppliedMigrationsAsync(cancellationToken)).Count());
            Assert.NotEmpty(await previous.Database.GetPendingMigrationsAsync(cancellationToken));
        }

        await using var factory = ApiHealthTests.CreateFactory("Production", runtime, bootstrapConfigured: true);
        using var client = factory.CreateClient();
        await ApiHealthTests.AssertHealthAsync(client, "/health/live", HttpStatusCode.OK, "Healthy");
        await ApiHealthTests.AssertHealthAsync(client, "/health/ready", HttpStatusCode.ServiceUnavailable, "Unhealthy");

        await InventoryPersistence.ApplyMigrationsAsync(migration, cancellationToken);
        await InventoryPersistence.ApplyMigrationsAsync(migration, cancellationToken);

        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var roles = await context.Roles.OrderBy(role => role.Name).ToListAsync(cancellationToken);
        Assert.Equal(
            [
                (InventoryRoleCodes.FactoryManager, InventoryRoleCodes.FactoryManagerId),
                (InventoryRoleCodes.ManagementApprover, InventoryRoleCodes.ManagementApproverId),
                (InventoryRoleCodes.OperationalViewer, InventoryRoleCodes.OperationalViewerId),
                (InventoryRoleCodes.StaffViewer, InventoryRoleCodes.StaffViewerId),
                (InventoryRoleCodes.SystemAdmin, InventoryRoleCodes.SystemAdminId)
            ],
            roles.Select(role => (role.Name, role.Id)));
        Assert.Empty(await context.Users.ToListAsync(cancellationToken));
        Assert.Empty(await context.AdminBootstrapRecords.ToListAsync(cancellationToken));

        await using var runtimeConnection = new NpgsqlConnection(runtime);
        await runtimeConnection.OpenAsync(cancellationToken);
        await using var check = new NpgsqlCommand("""
            SELECT
                current_user,
                (SELECT count(*) FROM pg_catalog.pg_namespace WHERE nspname IN ('ims', 'identity', 'control')),
                (SELECT count(*) FROM public."__EFMigrationsHistory"),
                (SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname IN ('ims', 'control')),
                (SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname = 'identity'),
                (SELECT NOT (rolsuper OR rolcreatedb OR rolcreaterole) FROM pg_catalog.pg_roles WHERE rolname = current_user)
            """, runtimeConnection);
        await using (var reader = await check.ExecuteReaderAsync(cancellationToken))
        {
            Assert.True(await reader.ReadAsync(cancellationToken));
            Assert.Equal("ims_runtime", reader.GetString(0));
            Assert.Equal(3, reader.GetInt64(1));
            Assert.Equal(3, reader.GetInt64(2));
            Assert.Equal(1, reader.GetInt64(3));
            Assert.Equal(9, reader.GetInt64(4));
            Assert.True(reader.GetBoolean(5));
        }

        await using var migratorConnection = new NpgsqlConnection(migration);
        await migratorConnection.OpenAsync(cancellationToken);
        await PostgreSqlTestDatabase.ExecuteAsync(migratorConnection,
            "CREATE TABLE public.future_table (id integer)", cancellationToken);
        foreach (var denied in new[]
        {
            "CREATE SCHEMA accidental_schema",
            "CREATE TABLE identity.accidental_table (id integer)",
            "DELETE FROM identity.users",
            "DELETE FROM identity.sessions",
            "UPDATE identity.sessions SET authorization_version = 1",
            "SELECT * FROM control.audit_events",
            "DELETE FROM control.audit_events",
            "SELECT * FROM identity.user_claims",
            "SELECT * FROM public.future_table"
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                PostgreSqlTestDatabase.ExecuteAsync(runtimeConnection, denied, cancellationToken));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }

        await ApiHealthTests.AssertHealthAsync(client, "/health/ready", HttpStatusCode.OK, "Healthy");
    }
}
