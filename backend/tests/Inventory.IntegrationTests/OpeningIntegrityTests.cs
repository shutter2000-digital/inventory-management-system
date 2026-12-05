using System.Net;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

public sealed class OpeningIntegrityTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Theory]
    [InlineData("ims.opening_establishments", "false")]
    [InlineData("ims.stock_movements", "kind <> 'opening'")]
    [InlineData("ims.stock_positions", "NOT opening_established")]
    [InlineData("ims.opening_batches", "status <> 'posted'")]
    [InlineData("control.audit_events", "action <> 'ApproveOpeningBatch'")]
    [InlineData("control.operation_receipts", "action <> 'ApproveOpeningBatch' OR committed_at IS NULL")]
    public async Task FailureAtAnyPersistenceStageRollsBackTheEntireMixedApprovalAndSameKeyCanRetry(string table, string check)
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var positive = await CreateItemAsync(preparer);
        var zero = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(positive, "3.125"), OpeningLine(zero, "0"))));
        await SubmitAsync(preparer, id);
        var key = Guid.NewGuid();

        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT test_opening_fault CHECK ({check}) NOT VALID");
        try
        {
            using var failure = await ApproveAsync(approver, id, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
            await AssertPositionAsync(database, positive);
            await AssertPositionAsync(database, zero);
            await AssertEvidenceAsync(database, id, 0, 0, 0);
            await AssertNoReceiptAsync(database, key);
            var batch = await ReadBatchAsync(preparer, id);
            Assert.Equal("pending", batch.GetProperty("status").GetString());
            Assert.Equal("1", batch.GetProperty("version").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, batch.GetProperty("signOffReference").ValueKind);
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>("""
                SELECT count(*) FROM control.audit_events WHERE target_id = $1::uuid::text AND action = 'ApproveOpeningBatch'
                """, id));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT test_opening_fault");
        }

        using var success = await ApproveAsync(approver, id, key);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.False(success.Headers.Contains("Idempotency-Replayed"));
        await AssertEvidenceAsync(database, id, 2, 1, 1);
        await AssertPositionAsync(database, positive, 3.125m, opened: true, physical: 1, version: 1);
        await AssertPositionAsync(database, zero, opened: true, version: 1);
    }

    [Fact]
    public async Task RuntimeCannotInitializeAPositionDirectlyOrChangePostedOpeningHistory()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer);
        var other = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "2"))));
        var draft = await ReadBatchAsync(preparer, id);
        var line = Id(draft.GetProperty("lines")[0]);
        await using var runtime = new NpgsqlConnection(database.Runtime);
        await runtime.OpenAsync();

        await RejectSqlAsync(runtime, PostgresErrorCodes.CheckViolation,
            "UPDATE ims.stock_positions SET opening_established = true WHERE material_id = $1", item.Material);
        await RejectSqlAsync(runtime, PostgresErrorCodes.CheckViolation, """
            INSERT INTO ims.opening_lines (id, batch_id, line_no, material_id, base_unit_id, quantity)
            VALUES (gen_random_uuid(), $1, 2, $2, $3, 0)
            """, id, other.Material, item.Unit);
        await RejectSqlAsync(runtime, PostgresErrorCodes.UniqueViolation, """
            INSERT INTO ims.opening_lines (id, batch_id, line_no, material_id, base_unit_id, quantity)
            SELECT gen_random_uuid(), batch_id, 2, material_id, base_unit_id, quantity
            FROM ims.opening_lines WHERE id = $1
            """, line);
        await SubmitAsync(preparer, id);
        using var approved = await ApproveAsync(approver, id);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);

        await RejectSqlAsync(runtime, PostgresErrorCodes.CheckViolation,
            "UPDATE ims.opening_batches SET status = 'draft', version = version + 1 WHERE id = $1", id);
        await RejectSqlAsync(runtime, PostgresErrorCodes.CheckViolation, "DELETE FROM ims.opening_lines WHERE id = $1", line);
        await RejectSqlAsync(runtime, PostgresErrorCodes.CheckViolation,
            "UPDATE ims.opening_lines SET source_row_reference = 'changed' WHERE id = $1", line);
        await RejectSqlAsync(runtime, PostgresErrorCodes.InsufficientPrivilege,
            "DELETE FROM ims.opening_establishments WHERE material_id = $1", item.Material);
        await RejectSqlAsync(runtime, PostgresErrorCodes.UniqueViolation, """
            INSERT INTO ims.opening_establishments (material_id, opening_line_id, operation_receipt_id, established_at)
            SELECT material_id, opening_line_id, operation_receipt_id, established_at
            FROM ims.opening_establishments WHERE material_id = $1
            """, item.Material);
        var reuse = await RejectSqlAsync(runtime, PostgresErrorCodes.UniqueViolation, """
            INSERT INTO ims.opening_establishments (material_id, opening_line_id, operation_receipt_id, established_at)
            SELECT $2, opening_line_id, operation_receipt_id, established_at FROM ims.opening_establishments WHERE material_id = $1
            """, item.Material, other.Material);
        Assert.Contains("opening_line_id", reuse.ConstraintName);
        await AssertPositionAsync(database, item, 2m, opened: true, physical: 1, version: 1);
        await AssertPositionAsync(database, other);
        await AssertEvidenceAsync(database, id, 1, 1, 1);
    }

    [Fact]
    public async Task DeferredChecksRejectPositiveApprovalEvidenceWithoutItsRequiredMovement()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "10"))));
        await SubmitAsync(preparer, id);
        var key = Guid.NewGuid();
        await using var runtime = new NpgsqlConnection(database.Runtime);
        await runtime.OpenAsync();
        await using var transaction = await runtime.BeginTransactionAsync();
        const string sql = """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@receipt, @approver, @receipt, 'ApproveOpeningBatch', repeat('a', 64), 1, transaction_timestamp());
            UPDATE ims.opening_batches
            SET status = 'posted', version = 2, decided_by = @approver, decided_at = transaction_timestamp(),
                decision_reason = 'Synthetic attempt', sign_off_reference = 'Synthetic sign-off', decision_operation_id = @receipt
            WHERE id = @batch;
            UPDATE ims.stock_positions
            SET opening_established = true, on_hand = 10, physical_version = 1, version = 1, updated_at = transaction_timestamp()
            WHERE material_id = @material;
            INSERT INTO ims.opening_establishments (material_id, opening_line_id, operation_receipt_id, established_at)
            SELECT material_id, id, @receipt, transaction_timestamp() FROM ims.opening_lines WHERE batch_id = @batch;
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES (gen_random_uuid(), @approver, @receipt, 'business', 'ApproveOpeningBatch', 'opening_batch', CAST(@batch AS text), transaction_timestamp());
            UPDATE control.operation_receipts
            SET result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', CAST(@batch AS text)),
                committed_at = transaction_timestamp()
            WHERE id = @receipt;
            """;
        await using var statement = new NpgsqlCommand(sql, runtime, transaction);
        statement.Parameters.AddWithValue("receipt", key);
        statement.Parameters.AddWithValue("approver", approver.Staff.Id);
        statement.Parameters.AddWithValue("batch", id);
        statement.Parameters.AddWithValue("material", item.Material);
        Assert.Equal(6, await statement.ExecuteNonQueryAsync());
        var failure = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Contains("matching position and applicable movement", failure.MessageText);
        await AssertPositionAsync(database, item);
        await AssertEvidenceAsync(database, id, 0, 0, 0);
        await AssertNoReceiptAsync(database, key);
    }

    [Fact]
    public async Task AZeroOpeningLineCannotBePersistedAsAPhysicalMovement()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "0"))));
        await SubmitAsync(preparer, id);
        var key = Guid.NewGuid();
        await using (var runtime = new NpgsqlConnection(database.Runtime))
        {
            await runtime.OpenAsync();
            await using var transaction = await runtime.BeginTransactionAsync();
            await using var statement = new NpgsqlCommand("""
                INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES (@receipt, @approver, @receipt, 'ApproveOpeningBatch', repeat('b', 64), 1, transaction_timestamp());
                INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at, reason, opening_batch_id)
                VALUES (@receipt, @receipt, @approver, 'opening', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date,
                    transaction_timestamp(), 'Synthetic opening', @batch);
                INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind,
                    position_physical_version, opening_line_id)
                SELECT gen_random_uuid(), @receipt, line_no, material_id, base_unit_id, 0, 'opening', 1, id
                FROM ims.opening_lines WHERE batch_id = @batch;
                """, runtime, transaction);
            statement.Parameters.AddWithValue("receipt", key);
            statement.Parameters.AddWithValue("approver", approver.Staff.Id);
            statement.Parameters.AddWithValue("batch", id);
            var failure = await Assert.ThrowsAsync<PostgresException>(() => statement.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
            Assert.Equal("ck_stock_movements_quantity", failure.ConstraintName);
        }
        await AssertPositionAsync(database, item);
        await AssertEvidenceAsync(database, id, 0, 0, 0);
        await AssertNoReceiptAsync(database, key);
    }

    private static async Task<PostgresException> RejectSqlAsync(NpgsqlConnection connection, string code, string sql, params Guid[] ids)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var id in ids)
        {
            command.Parameters.AddWithValue(id);
        }
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(code, error.SqlState);
        return error;
    }
}
