using Npgsql;
using Xunit;

namespace Inventory.IntegrationTests;

internal static class SyntheticReceiptHistory
{
    internal const string Action = "SyntheticReceiptHistory";

    // A persisted fixture for migration and foreign-key checks without a receipt workflow route.
    internal static async Task StageAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operation,
        Guid actor, OpeningTestSupport.Item item, Guid? supplier = null, CancellationToken ct = default)
    {
        var sourceColumns = supplier.HasValue ? ", supplier_id, delivery_reference" : string.Empty;
        var sourceValues = supplier.HasValue ? ", @supplier, 'Synthetic delivery reference'" : string.Empty;
        await using var command = new NpgsqlCommand($$"""
            SELECT id FROM identity.users WHERE id = @actor FOR NO KEY UPDATE;
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@operation, @actor, @operation, 'SyntheticReceiptHistory', repeat('a', 64), 1, transaction_timestamp());
            SELECT material_id FROM ims.stock_positions WHERE material_id = @material FOR NO KEY UPDATE;
            SELECT id FROM ims.materials WHERE id = @material FOR NO KEY UPDATE;
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at, reason{{sourceColumns}})
            VALUES (@operation, @operation, @actor, 'receipt', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date,
                transaction_timestamp(), 'Synthetic historical delivery'{{sourceValues}});
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta,
                kind, position_physical_version)
            SELECT @operation, @operation, 1, @material, @unit, 2.125, 'receipt', physical_version + 1
            FROM ims.stock_positions WHERE material_id = @material;
            UPDATE ims.stock_positions SET on_hand = on_hand + 2.125, physical_version = physical_version + 1,
                version = version + 1, updated_at = transaction_timestamp() WHERE material_id = @material;
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES (gen_random_uuid(), @actor, @operation, 'business', 'SyntheticReceiptHistory', 'stock_posting',
                CAST(@operation AS text), transaction_timestamp());
            UPDATE control.operation_receipts
            SET result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', CAST(@operation AS text)),
                committed_at = transaction_timestamp()
            WHERE id = @operation;
            """, connection, transaction);
        command.Parameters.AddWithValue("operation", operation);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("material", item.Material);
        command.Parameters.AddWithValue("unit", item.Unit);
        if (supplier is Guid supplierId) command.Parameters.AddWithValue("supplier", supplierId);
        Assert.Equal(6, await command.ExecuteNonQueryAsync(ct));
    }
}
