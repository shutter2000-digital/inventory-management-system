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

            var schemaReady = await context.Database.SqlQueryRaw<bool>(
                """
                SELECT (
                    (SELECT count(*) = 3 FROM pg_catalog.pg_namespace
                     WHERE nspname IN ('ims', 'identity', 'control'))
                    AND has_schema_privilege('identity', 'USAGE')
                    AND has_table_privilege(to_regclass('identity.users'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.users'), 'UPDATE')
                    AND has_table_privilege(to_regclass('identity.roles'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.user_roles'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.user_roles'), 'DELETE')
                    AND has_table_privilege(to_regclass('identity.permissions'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.role_permissions'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.admin_bootstrap'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.sessions'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.sessions'), 'INSERT')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'last_seen_at', 'UPDATE')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'idle_expires_at', 'UPDATE')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'revoked_at', 'UPDATE')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'revoked_reason', 'UPDATE')
                    AND has_schema_privilege('control', 'USAGE')
                    AND has_table_privilege(to_regclass('control.audit_events'), 'INSERT')
                ) IS TRUE AS "Value"
                """).SingleAsync(cancellationToken);

            return schemaReady;
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        {
            return false;
        }
    }
}
