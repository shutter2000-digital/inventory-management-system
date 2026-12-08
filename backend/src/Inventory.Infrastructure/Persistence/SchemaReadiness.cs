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
                    AND has_table_privilege(to_regclass('identity.stock_control_appointments'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.admin_bootstrap'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.sessions'), 'SELECT')
                    AND has_table_privilege(to_regclass('identity.sessions'), 'INSERT')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'last_seen_at', 'UPDATE')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'idle_expires_at', 'UPDATE')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'revoked_at', 'UPDATE')
                    AND has_column_privilege(to_regclass('identity.sessions'), 'revoked_reason', 'UPDATE')
                    AND has_schema_privilege('control', 'USAGE')
                    AND has_table_privilege(to_regclass('control.audit_events'), 'INSERT')
                    AND has_table_privilege(to_regclass('control.business_audit_events'), 'SELECT')
                    AND has_table_privilege(to_regclass('control.security_audit_events'), 'SELECT')
                    AND has_schema_privilege('ims', 'USAGE')
                    AND has_table_privilege(to_regclass('ims.material_categories'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.material_categories'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.material_categories'), 'version', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.units_of_measure'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.units_of_measure'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.units_of_measure'), 'version', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.materials'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.materials'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.materials'), 'version', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.suppliers'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.suppliers'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.suppliers'), 'version', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.stock_positions'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.stock_positions'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.stock_positions'), 'updated_at', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.stock_positions'), 'on_hand', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.stock_positions'), 'reserved', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.stock_positions'), 'physical_version', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.stock_positions'), 'version', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.stock_positions'), 'opening_established', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.jobs'), 'SELECT')
                    AND has_column_privilege(to_regclass('ims.jobs'), 'version', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.jobs'), 'status', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.jobs'), 'original_approved_revision', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.jobs'), 'current_approved_revision', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.job_requirement_reduction_requests'), 'SELECT, INSERT')
                    AND has_column_privilege(to_regclass('ims.job_requirement_reduction_requests'), 'release_plan', 'SELECT')
                    AND has_table_privilege(to_regclass('ims.job_requirement_reduction_decisions'), 'SELECT, INSERT')
                    AND has_table_privilege(to_regclass('ims.job_waste_replacement_requests'), 'SELECT, INSERT')
                    AND has_table_privilege(to_regclass('ims.job_waste_replacement_decisions'), 'SELECT, INSERT')
                    AND has_function_privilege(to_regprocedure('ims.job_waste_replacement_basis(uuid,uuid)'), 'EXECUTE')
                    AND has_table_privilege(to_regclass('ims.exceptional_job_closure_requests'), 'SELECT, INSERT')
                    AND has_table_privilege(to_regclass('ims.exceptional_job_closure_decisions'), 'SELECT, INSERT')
                    AND has_function_privilege(to_regprocedure('ims.job_exception_stock_basis(uuid,uuid,boolean)'), 'EXECUTE')
                    AND has_function_privilege(to_regprocedure('ims.job_overrun_totals(uuid)'), 'EXECUTE')
                    AND has_table_privilege(to_regclass('ims.job_closures'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.job_closures'), 'INSERT')
                    AND has_function_privilege(to_regprocedure('ims.job_material_commitments(uuid,bigint,bigint)'), 'EXECUTE')
                    AND has_table_privilege(to_regclass('ims.job_requirements'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.job_requirements'), 'INSERT')
                    AND has_table_privilege(to_regclass('ims.job_requirement_revisions'), 'SELECT')
                    AND has_column_privilege(to_regclass('ims.job_requirement_revisions'), 'approved_by', 'INSERT')
                    AND has_column_privilege(to_regclass('ims.job_requirement_revisions'), 'approved_at', 'INSERT')
                    AND has_column_privilege(to_regclass('ims.job_requirement_revisions'), 'sign_off_reference', 'INSERT')
                    AND has_table_privilege(to_regclass('ims.job_requirement_revision_lines'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.job_requirement_revision_lines'), 'INSERT')
                    AND has_table_privilege(to_regclass('ims.reservations'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.reservations'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.reservations'), 'remaining_quantity', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.reservations'), 'version', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.reservation_events'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.reservation_events'), 'INSERT')
                    AND has_table_privilege(to_regclass('ims.opening_batches'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.opening_batches'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.opening_batches'), 'decision_operation_id', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.opening_lines'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.opening_lines'), 'INSERT')
                    AND has_table_privilege(to_regclass('ims.opening_lines'), 'DELETE')
                    AND has_column_privilege(to_regclass('ims.opening_lines'), 'source_row_reference', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.opening_establishments'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.opening_establishments'), 'INSERT')
                    AND has_table_privilege(to_regclass('ims.stock_counts'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.stock_counts'), 'INSERT')
                    AND has_table_privilege(to_regclass('ims.adjustment_requests'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.adjustment_requests'), 'INSERT')
                    AND has_column_privilege(to_regclass('ims.adjustment_requests'), 'decision_operation_id', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.stock_write_off_requests'), 'SELECT, INSERT')
                    AND has_column_privilege(to_regclass('ims.stock_write_off_requests'), 'status', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.stock_write_off_requests'), 'version', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.post_issue_waste_requests'), 'SELECT, INSERT')
                    AND has_column_privilege(to_regclass('ims.post_issue_waste_requests'), 'status', 'UPDATE')
                    AND has_column_privilege(to_regclass('ims.post_issue_waste_requests'), 'version', 'UPDATE')
                    AND has_table_privilege(to_regclass('ims.receipt_correction_requests'), 'SELECT, INSERT')
                    AND has_table_privilege(to_regclass('ims.receipt_correction_decisions'), 'SELECT, INSERT')
                    AND has_table_privilege(to_regclass('ims.stock_write_off_decisions'), 'SELECT, INSERT')
                    AND has_table_privilege(to_regclass('ims.post_issue_waste_decisions'), 'SELECT, INSERT')
                    AND has_function_privilege(to_regprocedure('ims.effective_post_issue_waste(uuid)'), 'EXECUTE')
                    AND has_table_privilege(to_regclass('ims.stock_postings'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.stock_postings'), 'INSERT')
                    AND has_table_privilege(to_regclass('ims.stock_movements'), 'SELECT')
                    AND has_table_privilege(to_regclass('ims.stock_movements'), 'INSERT')
                    AND has_table_privilege(to_regclass('control.operation_receipts'), 'SELECT')
                    AND has_column_privilege(to_regclass('control.operation_receipts'), 'client_operation_id', 'INSERT')
                    AND has_column_privilege(to_regclass('control.operation_receipts'), 'result_metadata', 'UPDATE')
                    AND has_column_privilege(to_regclass('control.operation_receipts'), 'committed_at', 'UPDATE')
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
