using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Persistence;

public sealed class SchemaReadiness(InventoryDbContext context)
{
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(context.Database.GetConnectionString()))
        {
            return false;
        }

        try
        {
            if ((await context.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
            {
                return false;
            }

            var schemaCount = await context.Database.SqlQueryRaw<int>(
                """
                SELECT CAST(count(*) AS integer) AS "Value"
                FROM pg_catalog.pg_namespace
                WHERE nspname IN ('ims', 'identity', 'control')
                """).SingleAsync(cancellationToken);

            return schemaCount == 3;
        }
        catch (NpgsqlException)
        {
            return false;
        }
    }
}
