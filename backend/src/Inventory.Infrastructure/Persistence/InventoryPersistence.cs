using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Inventory.Infrastructure.Persistence;

public static class InventoryPersistence
{
    public const string RuntimeConnectionName = DatabaseConnections.RuntimeConnectionName;
    public const string MigrationConnectionName = DatabaseConnections.MigrationConnectionName;

    public static IServiceCollection AddInventoryPersistence(
        this IServiceCollection services, Func<IServiceProvider, string?> resolveConnectionString) =>
        services.AddDbContext<InventoryDbContext>((provider, options) =>
            options.UseNpgsql(resolveConnectionString(provider), ConfigureProvider));

    public static async Task ApplyMigrationsAsync(string? connectionString, CancellationToken cancellationToken = default)
    {
        await using var context = CreateMigrationContext(connectionString);
        await context.Database.MigrateAsync(cancellationToken);
    }

    internal static InventoryDbContext CreateMigrationContext(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new DatabaseConfigurationException(
                "Set ConnectionStrings__InventoryMigrations or DATABASE_MIGRATION_URL for the migration database.");
        }

        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(connectionString, ConfigureProvider)
            .Options;
        return new InventoryDbContext(options);
    }

    private static void ConfigureProvider(NpgsqlDbContextOptionsBuilder options) =>
        options.MigrationsHistoryTable("__EFMigrationsHistory", "public");
}
