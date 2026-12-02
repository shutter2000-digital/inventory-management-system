using Npgsql;
using Testcontainers.PostgreSql;

namespace Inventory.IntegrationTests;

internal static class PostgreSqlTestDatabase
{
    internal static PostgreSqlContainer Create() =>
        new PostgreSqlBuilder("postgres:18.7-bookworm")
            .WithDatabase("ims_test")
            .WithUsername("ims_test_admin")
            .WithPassword(Guid.NewGuid().ToString("N"))
            .Build();

    internal static async Task<(string Migration, string Runtime)> StartAsync(
        PostgreSqlContainer database, CancellationToken cancellationToken, bool existingFoundation = false)
    {
        await database.StartAsync(cancellationToken);
        var migration = RoleConnection(database.GetConnectionString(), "ims_migrator");
        var runtime = RoleConnection(database.GetConnectionString(), "ims_runtime");
        await using var admin = new NpgsqlConnection(database.GetConnectionString());
        await admin.OpenAsync(cancellationToken);
        await ExecuteAsync(admin, $"""
            CREATE ROLE ims_migrator LOGIN PASSWORD '{migration.Password}';
            CREATE ROLE ims_runtime LOGIN PASSWORD '{runtime.Password}';
            ALTER DATABASE ims_test OWNER TO ims_migrator;
            REVOKE CONNECT, TEMPORARY ON DATABASE ims_test FROM PUBLIC;
            GRANT CONNECT ON DATABASE ims_test TO ims_runtime;
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            GRANT USAGE ON SCHEMA public TO ims_runtime;
            """, cancellationToken);
        if (existingFoundation)
        {
            await ExecuteAsync(admin, """
                ALTER DEFAULT PRIVILEGES FOR ROLE ims_migrator IN SCHEMA public
                    GRANT SELECT ON TABLES TO ims_runtime;
                """, cancellationToken);
        }
        return (migration.ConnectionString, runtime.ConnectionString);
    }

    private static NpgsqlConnectionStringBuilder RoleConnection(string adminConnection, string username) =>
        new(adminConnection)
        {
            Username = username,
            Password = Guid.NewGuid().ToString("N"),
            Pooling = false
        };

    internal static async Task ExecuteAsync(
        NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
