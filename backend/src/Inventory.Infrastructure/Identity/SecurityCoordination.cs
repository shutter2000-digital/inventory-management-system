using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Identity;

internal static class SecurityCoordination
{
    internal static Task LockAsync(InventoryDbContext context, CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Security coordination requires the current mutation transaction.");
        }

        // The transaction-scoped lock is shared with initial administrator provisioning.
        return context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(732001, 6)", cancellationToken);
    }
}
