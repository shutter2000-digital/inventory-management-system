using System.Net;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockReturnPersistenceTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Theory]
    [InlineData("control.operation_receipts", "action <> 'PostStockReturn' OR committed_at IS NOT NULL")]
    [InlineData("ims.stock_postings", "kind <> 'reusable_return'")]
    [InlineData("ims.stock_movements", "kind <> 'reusable_return'")]
    [InlineData("ims.issue_dispositions", "kind <> 'reusable_return'")]
    [InlineData("ims.stock_positions", "on_hand <> 4")]
    [InlineData("control.audit_events", "action <> 'PostStockReturn'")]
    [InlineData("control.operation_receipts", "action <> 'PostStockReturn' OR committed_at IS NULL")]
    public async Task MixedReturnRollsBackAtEveryPersistenceStageAndTheSameKeyCanRetry(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var jobMaterial = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var workshopMaterial = await EstablishWithReceiptAsync(manager, approver, 0, "4");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, jobMaterial, "6");
        await PostResultAsync(manager, Delivery(jobMaterial, "6"));
        var issued = await PostIssueOkAsync(manager, new IssueBody([
            UnreservedJobLine(job, requirement, jobMaterial.Material, "4"),
            NonJobLine(workshopMaterial.Material, "4", "Workshop use")
        ]));
        var sources = issued.GetProperty("movementIds").EnumerateArray().Select(row => row.GetGuid()).ToArray();
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(sources[0], "1")]));

        var originals = await OriginalRowsAsync(sources);
        var existingDispositions = (await GetAsync(manager, History(sources[0]))).GetRawText();
        var key = Guid.NewGuid();
        var body = new ReturnBody([new ReturnLine(sources[1], "2"), new ReturnLine(sources[0], "1")]);

        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_return_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var response = await PostReturnAsync(manager, body, key);
            await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, jobMaterial.Material, 3m, 0m, 3, 4);
            await AssertReconciledAsync(database, workshopMaterial.Material, 0m, 0m, 2, 2);
            Assert.Equal(3m, await database.ReadScalarAsMigratorAsync<decimal>("SELECT ims.effective_net_issued($1)", requirement));
            Assert.Equal(originals, await OriginalRowsAsync(sources));
            Assert.Equal(existingDispositions, (await GetAsync(manager, History(sources[0]))).GetRawText());
            Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
                SELECT count(*) FROM ims.stock_movements m JOIN ims.stock_postings p ON p.id = m.posting_id
                WHERE p.actor_id = $1 AND m.kind = 'reusable_return'
                """, manager.Staff.Id));
            Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.issue_dispositions WHERE actor_id = $1", manager.Staff.Id));
            Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM control.audit_events WHERE actor_id = $1 AND action = 'PostStockReturn'", manager.Staff.Id));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_return_failure");
        }

        await ReturnOkAsync(manager, body, key);
        await AssertReconciledAsync(database, jobMaterial.Material, 4m, 0m, 4, 5);
        await AssertReconciledAsync(database, workshopMaterial.Material, 2m, 0m, 3, 3);
        Assert.Equal(2m, await database.ReadScalarAsMigratorAsync<decimal>("SELECT ims.effective_net_issued($1)", requirement));
    }

    [Theory]
    [InlineData("orphan movement", "23514", "reusable_return_projection")]
    [InlineData("orphan disposition", "23503", "fk_issue_dispositions_return")]
    [InlineData("non-issue source", "23514", "issue_disposition_claim")]
    [InlineData("wrong material", "23514", "issue_disposition_pair")]
    [InlineData("wrong unit", "23514", null)]
    [InlineData("wrong quantity", "23514", "issue_disposition_pair")]
    [InlineData("wrong actor", "23514", "issue_disposition_claim")]
    [InlineData("wrong sequence", "23514", "issue_disposition_pair")]
    [InlineData("duplicate return movement", "23505", "ux_issue_dispositions_return")]
    [InlineData("excess capacity", "23514", "issue_disposition_capacity")]
    [InlineData("missing audit", "23514", null)]
    [InlineData("wrong audit target type", "23514", "issue_disposition_pair")]
    [InlineData("reused physical revision", "23514", "reusable_return_projection")]
    [InlineData("post_issue_waste", "23514", "ck_issue_dispositions_kind")]
    [InlineData("return_compensation", "23514", "ck_issue_dispositions_kind")]
    [InlineData("waste_compensation", "23514", "ck_issue_dispositions_kind")]
    public async Task DatabaseRejectsInvalidDirectReturnOrDisposition(string scenario, string state, string? constraint)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, approver, 0, "10");
        var other = await EstablishWithReceiptAsync(manager, approver, 0, "5");
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody([NonJobLine(material.Material, "10", "Workshop use")])));
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "3")]));
        var original = scenario == "non-issue source"
            ? await database.ReadScalarAsMigratorAsync<Guid>("SELECT id FROM ims.stock_movements WHERE material_id = $1 AND kind = 'opening'", material.Material)
            : issue;
        var id = Guid.NewGuid();

        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var connection = new NpgsqlConnection(database.Runtime);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            var sql = BuildDirectReturn(scenario);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("actor", manager.Staff.Id);
            command.Parameters.AddWithValue("dispositionActor", scenario == "wrong actor" ? approver.Staff.Id : manager.Staff.Id);
            command.Parameters.AddWithValue("issue", original);
            command.Parameters.AddWithValue("material", scenario == "wrong material" ? other.Material : material.Material);
            command.Parameters.AddWithValue("unit", scenario is "wrong material" or "wrong unit" ? other.Unit : material.Unit);
            command.Parameters.AddWithValue("quantity", scenario == "excess capacity" ? 8m : 1m);
            command.Parameters.AddWithValue("dispositionQuantity", scenario switch { "wrong quantity" => 2m, "excess capacity" => 8m, _ => 1m });
            command.Parameters.AddWithValue("eventNo", scenario == "wrong sequence" ? 2 : 1);
            command.Parameters.AddWithValue("kind", scenario is "post_issue_waste" or "return_compensation" or "waste_compensation"
                ? scenario : "reusable_return");

            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        });
        Assert.Equal(state, error.SqlState);
        if (constraint is not null) Assert.Equal(constraint, error.ConstraintName);
        if (scenario == "wrong unit") Assert.Contains("compatible initialized stock source", error.MessageText);
        if (scenario == "missing audit") Assert.Contains("outcome and business audit", error.MessageText);
        await AssertNoReceiptAsync(database, id);
        await AssertReconciledAsync(database, material.Material, 3m, 0m, 3, 3);
        Assert.Equal("7", (await GetAsync(manager, History(issue))).GetProperty("remainingDispositionCapacity").GetString());
    }

    private Task<string> OriginalRowsAsync(Guid[] issues) => database.ReadScalarAsMigratorAsync<string>(
        "SELECT jsonb_agg(to_jsonb(m) ORDER BY m.id)::text FROM ims.stock_movements m WHERE id = ANY($1)", issues);

    private static string BuildDirectReturn(string scenario)
    {
        var timestamp = scenario == "reused physical revision"
            ? "(SELECT updated_at FROM ims.stock_positions WHERE material_id = @material)"
            : "transaction_timestamp()";
        var version = scenario == "reused physical revision" ? "physical_version" : "physical_version + 1";
        var claim = $"""
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@id, @actor, @id, 'PostStockReturn', repeat('f', 64), 1, {timestamp});
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at)
            VALUES (@id, @id, @actor, 'reusable_return', ({timestamp} AT TIME ZONE 'Asia/Colombo')::date, {timestamp});
            """;
        var movement = scenario == "orphan disposition" ? "" : $"""
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version)
            SELECT @id, @id, 1, @material, @unit, @quantity, 'reusable_return', {version}
            FROM ims.stock_positions WHERE material_id = @material;
            """;
        string Disposition(string eventNo) => $"""
            INSERT INTO ims.issue_dispositions (id, issue_movement_id, operation_receipt_id, event_no, kind, quantity_delta,
                return_movement_id, recorded_at, effective_date, actor_id, reason)
            VALUES (gen_random_uuid(), @issue, @id, {eventNo}, @kind, @dispositionQuantity, @id,
                {timestamp}, ({timestamp} AT TIME ZONE 'Asia/Colombo')::date, @dispositionActor, 'Verified synthetic return');
            """;
        var disposition = scenario == "orphan movement" ? "" : Disposition("@eventNo");
        if (scenario == "duplicate return movement") disposition += "\n" + Disposition("2");

        var projection = scenario == "reused physical revision" ? "" : """
            UPDATE ims.stock_positions SET on_hand = on_hand + @quantity,
                physical_version = physical_version + 1, version = version + 1, updated_at = transaction_timestamp()
            WHERE material_id = @material;
            """;
        var targetType = scenario == "wrong audit target type" ? "job" : "stock_posting";
        var audit = scenario == "missing audit" ? "" : $"""
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES (gen_random_uuid(), @actor, @id, 'business', 'PostStockReturn', '{targetType}', @id::text, {timestamp});
            """;
        var complete = """
            UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                result_metadata = jsonb_build_object('status', 201, 'body', '{}'::jsonb, 'targetId', @id::text) WHERE id = @id;
            """;
        return string.Join('\n', claim, movement, disposition, projection, audit, complete);
    }
}
