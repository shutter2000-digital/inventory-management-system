using System.Net;
using System.Text.Json;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobClosureTestSupport;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobClosurePersistenceTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Theory]
    [InlineData("control.operation_receipts", "action <> 'CancelJob' OR committed_at IS NOT NULL")]
    [InlineData("ims.job_closures", "outcome <> 'cancelled'")]
    [InlineData("ims.reservations", "remaining_quantity > 0")]
    [InlineData("ims.reservation_events", "kind <> 'released'")]
    [InlineData("ims.stock_positions", "reserved > 0")]
    [InlineData("ims.jobs", "status <> 'cancelled'")]
    [InlineData("control.audit_events", "action <> 'CancelJob'")]
    [InlineData("control.operation_receipts", "action <> 'CancelJob' OR committed_at IS NULL")]
    public async Task CancellationRollsBackEveryPersistenceStageAndCanRetryTheSameKey(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "6.00");
        await PostResultAsync(manager, Delivery(item, "10.00"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3.50")])));
        var before = await ReadinessAsync(manager, job);
        var body = CancelFrom(before);
        var originalEvents = (await ReadEventsAsync(manager, job, reservation)).GetRawText();
        var key = Guid.NewGuid();

        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_closure_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var response = await CloseAsync(manager, job, "cancel", body, key);
            await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            var state = await ReadinessAsync(manager, job);
            Assert.Equal("active", state.GetProperty("status").GetString());
            Assert.Equal("1", state.GetProperty("jobVersion").GetString());
            Assert.Equal("2", state.GetProperty("currentApprovedRevision").GetString());
            Assert.Equal(before.GetProperty("reviewToken").GetString(), state.GetProperty("reviewToken").GetString());
            Assert.Equal(JsonValueKind.Null, state.GetProperty("closure").ValueKind);
            Assert.Equal(originalEvents, (await ReadEventsAsync(manager, job, reservation)).GetRawText());
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>("SELECT count(*) FROM ims.job_closures WHERE job_id = $1", job));
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM control.audit_events WHERE action = 'CancelJob' AND target_id = $1::text", job));
            await AssertReconciledAsync(database, item.Material, 10m, 3.5m, 1, 3);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_closure_failure");
        }

        var committed = await CloseOkAsync(manager, job, "cancel", body, key);
        Assert.Single(committed.GetProperty("releasedReservations").EnumerateArray());
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 1, 4);
    }

    [Theory]
    [InlineData("control.operation_receipts", "action <> 'CompleteJob' OR committed_at IS NOT NULL")]
    [InlineData("ims.job_closures", "outcome <> 'completed'")]
    [InlineData("ims.jobs", "status <> 'completed'")]
    [InlineData("control.audit_events", "action <> 'CompleteJob'")]
    [InlineData("control.operation_receipts", "action <> 'CompleteJob' OR committed_at IS NULL")]
    public async Task CompletionRollsBackEveryPersistenceStageAndCanRetryTheSameKey(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "6.00");
        await PostResultAsync(manager, Delivery(item, "10.00"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "6.00")])));
        await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(job, requirement, item.Material, "6.00", new IssueAlloc(reservation, "6.00", "0"))]));
        var before = await ReadinessAsync(manager, job);
        Assert.True(before.GetProperty("canComplete").GetBoolean());
        var body = CompleteFrom(before) with { ExternalHandoverReference = "SYNTHETIC-HANDOVER" };
        var originalEvents = (await ReadEventsAsync(manager, job, reservation)).GetRawText();
        var key = Guid.NewGuid();

        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_closure_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var response = await CloseAsync(manager, job, "complete", body, key);
            await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            var state = await ReadinessAsync(manager, job);
            Assert.Equal("active", state.GetProperty("status").GetString());
            Assert.Equal(before.GetProperty("jobVersion").GetString(), state.GetProperty("jobVersion").GetString());
            Assert.Equal(body.ReviewToken, state.GetProperty("reviewToken").GetString());
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.job_closures WHERE job_id = $1", job));
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM control.audit_events WHERE action = 'CompleteJob' AND target_id = $1::text", job));
            Assert.Equal(originalEvents, (await ReadEventsAsync(manager, job, reservation)).GetRawText());
            await AssertReconciledAsync(database, item.Material, 4m, 0m, 2, 4);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_closure_failure");
        }

        var committed = await CloseOkAsync(manager, job, "complete", body, key);
        var evidence = committed.GetProperty("closure");
        Assert.Equal("completed", evidence.GetProperty("status").GetString());
        Assert.Equal(body.ExternalHandoverReference,
            evidence.GetProperty("confirmation").GetProperty("externalHandoverReference").GetString());
        Assert.Empty(committed.GetProperty("releasedReservations").EnumerateArray());
        Assert.Equal(originalEvents, (await ReadEventsAsync(manager, job, reservation)).GetRawText());
        await AssertReconciledAsync(database, item.Material, 4m, 0m, 2, 4);
    }

    [Theory]
    [InlineData("missing evidence", "job_closure_transition")]
    [InlineData("outstanding reservations", "job_closure_commit")]
    [InlineData("wrong actor", "job_closure_claim")]
    [InlineData("wrong action", "job_closure_claim")]
    [InlineData("exceptional action", "job_closure_claim")]
    [InlineData("wrong revision", "job_closure_claim")]
    [InlineData("forged snapshot", "job_closure_snapshot")]
    [InlineData("unreconciled completion", "job_closure_reconciliation")]
    [InlineData("BOM mutation", null)]
    [InlineData("physical posting", null)]
    [InlineData("wrong release", null)]
    public async Task DirectRuntimeClosureRequiresMatchingEvidenceAndWholeSettlement(string scenario, string? constraint)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "5");
        await PostResultAsync(manager, Delivery(item, "10"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")])));

        var review = await ReadinessAsync(manager, job);
        var observed = Assert.Single(review.GetProperty("requirements").EnumerateArray());
        var snapshot = JsonSerializer.Serialize(new[]
        {
            new
            {
                requirementId = requirement, materialId = item.Material, baseUnitId = item.Unit,
                unitSymbol = observed.GetProperty("material").GetProperty("unitSymbol").GetString(),
                quantityPrecision = 0, originalApprovedQuantity = 5, approvedQuantity = 5, grossIssued = 0,
                reusableReturned = 0, effectiveNetIssued = 0, outstandingReserved = 3
            }
        });
        var id = Guid.NewGuid();
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var connection = new NpgsqlConnection(database.Runtime);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(DirectClosureSql(scenario), connection, transaction);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("job", job);
            command.Parameters.AddWithValue("actor", manager.Staff.Id);
            command.Parameters.AddWithValue("evidenceActor", scenario == "wrong actor" ? approver.Staff.Id : manager.Staff.Id);
            command.Parameters.AddWithValue("action", scenario switch
            {
                "wrong action" or "unreconciled completion" => "CompleteJob",
                "exceptional action" => "ExceptionalCloseJob",
                _ => "CancelJob"
            });
            command.Parameters.AddWithValue("token", review.GetProperty("reviewToken").GetString()!);
            command.Parameters.AddWithValue("snapshot", scenario == "forged snapshot" ? "[]" : snapshot);
            command.Parameters.AddWithValue("version", scenario == "wrong revision" ? 2L : 1L);
            command.Parameters.AddWithValue("material", item.Material);
            command.Parameters.AddWithValue("reservation", reservation);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        if (constraint is not null) Assert.Equal(constraint, error.ConstraintName);
        if (scenario == "BOM mutation") Assert.Contains("lifecycle transition", error.MessageText);
        if (scenario == "physical posting") Assert.Contains("pending operation and Colombo date", error.MessageText);
        if (scenario == "wrong release") Assert.Contains("reservation", error.MessageText, StringComparison.OrdinalIgnoreCase);
        await AssertNoReceiptAsync(database, id);
        Assert.Equal("active", (await ReadinessAsync(manager, job)).GetProperty("status").GetString());
        await AssertReconciledAsync(database, item.Material, 10m, 3m, 1, 3);
    }

    [Fact]
    public async Task StoredClosureAndTerminalRuntimeTransitionAreImmutable()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var job = JobId(await CreateDraftAsync(manager, NewDraft()));
        var result = await CloseOkAsync(manager, job, "cancel", CancelFrom(await ReadinessAsync(manager, job)));
        var id = Id(result.GetProperty("closure"));
        foreach (var command in new[]
        {
            "UPDATE ims.job_closures SET reason = 'changed' WHERE id = $1",
            "DELETE FROM ims.job_closures WHERE id = $1"
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync(command, id));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }
        var truncate = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync("TRUNCATE ims.job_closures"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, truncate.SqlState);
        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync();
        await using var reopen = new NpgsqlCommand("UPDATE ims.jobs SET status = 'draft', version = version + 1 WHERE id = $1", connection);
        reopen.Parameters.AddWithValue(job);
        var runtimeError = await Assert.ThrowsAsync<PostgresException>(() => reopen.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, runtimeError.SqlState);
    }

    private static string DirectClosureSql(string scenario)
    {
        const string claim = """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@id, @actor, @id, @action, repeat('f', 64), 1, transaction_timestamp());
            """;
        var complete = scenario == "unreconciled completion";
        var outcome = complete ? "completed" : "cancelled";
        var confirmation = complete ? "true, true, true, 'Synthetic supervisor confirmation'" : "false, false, false, NULL";
        var evidence = scenario == "missing evidence" ? "" : $"""
            INSERT INTO ims.job_closures
                (id, job_id, operation_receipt_id, previous_status, outcome, previous_job_version, resulting_job_version,
                 approved_revision, actor_id, recorded_at, effective_date, reason, installation_confirmed, customer_handover_confirmed,
                 material_reconciliation_confirmed, supervisor_confirmation, reviewed_state_token, reviewed_materials)
            VALUES (@id, @job, @id, 'active', '{outcome}', @version, @version + 1, 2, @evidenceActor, transaction_timestamp(),
                (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, 'Synthetic closure', {confirmation}, @token, @snapshot::jsonb);
            """;
        var bom = scenario == "BOM mutation" ? ", current_requirement_revision = current_requirement_revision + 1" : "";
        var update = $"""
            UPDATE ims.jobs SET status = '{outcome}', version = version + 1, updated_by = @actor, updated_at = transaction_timestamp(){bom}
            WHERE id = @job;
            """;
        var physical = scenario == "physical posting" ? """
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at, delivery_reference, reason)
            VALUES (@id, @id, @actor, 'receipt', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, transaction_timestamp(),
                'SYN-CLOSURE', 'Invalid physical closure effect');
            """ : "";
        var release = scenario == "wrong release" ? """
            UPDATE ims.reservations SET remaining_quantity = 0, version = version + 1 WHERE id = @reservation;
            INSERT INTO ims.reservation_events (id, reservation_id, operation_receipt_id, event_no, kind, quantity,
                position_version, actor_id, recorded_at, effective_date, reason)
            VALUES (gen_random_uuid(), @reservation, @id, 1, 'released', 1, 4, @actor, transaction_timestamp(),
                (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, 'Invalid release amount');
            UPDATE ims.stock_positions SET reserved = 0, version = 4, updated_at = transaction_timestamp()
            WHERE material_id = @material;
            """ : "";
        const string commit = """
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES (gen_random_uuid(), @actor, @id, 'business', @action, 'job', @job::text, transaction_timestamp());
            UPDATE control.operation_receipts SET committed_at = transaction_timestamp(), result_metadata =
                jsonb_build_object('status', 200, 'targetId', @job::text, 'body', jsonb_build_object('closure',
                    jsonb_build_object('id', @id::text))) WHERE id = @id;
            """;
        return string.Join('\n', claim, evidence, update, physical, release, commit);
    }
}
