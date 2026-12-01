using Microsoft.EntityFrameworkCore.Design;

namespace Inventory.Infrastructure.Persistence;

internal sealed class InventoryDbContextFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args) => InventoryPersistence.CreateMigrationContext(
        Environment.GetEnvironmentVariable("ConnectionStrings__InventoryMigrations"));
}
