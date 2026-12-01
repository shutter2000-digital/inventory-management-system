using System.Net;
using Inventory.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Inventory.IntegrationTests;

public sealed class PostgreSqlMigrationTests
{
    [Fact]
    public async Task CleanDatabaseMigratesWithSeparateRuntimeAndMigrationCredentials()
    {
        await using var database = new PostgreSqlBuilder("postgres:18.7-bookworm")
            .WithDatabase("ims_test")
            .WithUsername("ims_test_admin")
            .WithPassword(Guid.NewGuid().ToString("N"))
            .Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var cancellationToken = timeout.Token;
        await database.StartAsync(cancellationToken);

        var migration = CreateRoleConnection(database.GetConnectionString(), "ims_test_migrator");
        var runtime = CreateRoleConnection(database.GetConnectionString(), "ims_test_runtime");
        await using var admin = new NpgsqlConnection(database.GetConnectionString());
        await admin.OpenAsync(cancellationToken);
        await ExecuteAsync(admin, $"""
            CREATE ROLE ims_test_migrator LOGIN PASSWORD '{migration.Password}';
            CREATE ROLE ims_test_runtime LOGIN PASSWORD '{runtime.Password}';
            ALTER DATABASE ims_test OWNER TO ims_test_migrator;
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            ALTER DEFAULT PRIVILEGES FOR ROLE ims_test_migrator IN SCHEMA public
                GRANT SELECT ON TABLES TO ims_test_runtime;
            """, cancellationToken);

        await using var factory = ApiHealthTests.CreateFactory("Production", runtime.ConnectionString);
        using var client = factory.CreateClient();

        await ApiHealthTests.AssertHealthAsync(client, "/health/live", HttpStatusCode.OK, "Healthy");
        await ApiHealthTests.AssertHealthAsync(client, "/health/ready", HttpStatusCode.ServiceUnavailable, "Unhealthy");

        await InventoryPersistence.ApplyMigrationsAsync(migration.ConnectionString, cancellationToken);
        await InventoryPersistence.ApplyMigrationsAsync(migration.ConnectionString, cancellationToken);

        await using var runtimeConnection = new NpgsqlConnection(runtime.ConnectionString);
        await runtimeConnection.OpenAsync(cancellationToken);
        await using var check = new NpgsqlCommand("""
            SELECT
                current_user,
                (SELECT count(*) FROM pg_catalog.pg_namespace WHERE nspname IN ('ims', 'identity', 'control')),
                (SELECT count(*) FROM public."__EFMigrationsHistory"),
                (SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname IN ('ims', 'identity', 'control'))
            """, runtimeConnection);
        await using (var reader = await check.ExecuteReaderAsync(cancellationToken))
        {
            Assert.True(await reader.ReadAsync(cancellationToken));
            Assert.Equal("ims_test_runtime", reader.GetString(0));
            Assert.Equal(3, reader.GetInt64(1));
            Assert.Equal(1, reader.GetInt64(2));
            Assert.Equal(0, reader.GetInt64(3));
        }

        var error = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(runtimeConnection, "CREATE SCHEMA accidental_schema", cancellationToken));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);

        await ApiHealthTests.AssertHealthAsync(client, "/health/ready", HttpStatusCode.OK, "Healthy");
    }

    private static NpgsqlConnectionStringBuilder CreateRoleConnection(string adminConnectionString, string username) =>
        new(adminConnectionString)
        {
            Username = username,
            Password = Guid.NewGuid().ToString("N"),
            Pooling = false
        };

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
