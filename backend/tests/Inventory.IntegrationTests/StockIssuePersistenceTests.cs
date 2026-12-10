using System.Net;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockIssuePersistenceTests(AuthenticationDatabaseFixture database)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    [Theory]
    [InlineData("control.operation_receipts", "action <> 'PostStockIssue' OR committed_at IS NOT NULL")]
    [InlineData("ims.stock_postings", "kind <> 'issue'")]
    [InlineData("ims.stock_movements", "kind <> 'issue'")]
    [InlineData("ims.reservations", "version = 0")]
    [InlineData("ims.reservation_events", "kind <> 'consumed'")]
    [InlineData("ims.stock_positions", "on_hand <> 5")]
    [InlineData("control.audit_events", "action <> 'PostStockIssue'")]
    [InlineData("control.operation_receipts", "action <> 'PostStockIssue' OR committed_at IS NULL")]
    public async Task MixedIssueRollsBackAtEveryPersistenceStageAndSameKeyCanRetry(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "10")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(manager, jobId, signOffReference: null);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var resId = Assert.Single((await ReserveOkAsync(manager, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        var key = Guid.NewGuid();
        var body = new IssueBody(
        [
            ReservedLine(jobId, reqId, mat.Material, "3", new IssueAlloc(resId, "3", "0")),
            UnreservedJobLine(jobId, reqId, mat.Material, "2")
        ], Reference: "ROLLBACK-ISS-1");

        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_iss_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var failed = await PostIssueAsync(manager, body, key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, mat.Material, 10m, 3m, physicalVersion: 1, version: 3);
            Assert.Equal(3m, await database.ReadScalarAsMigratorAsync<decimal>(
                "SELECT remaining_quantity FROM ims.reservations WHERE id = $1", resId));
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.stock_movements WHERE requirement_id = $1", reqId));
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.reservation_events WHERE reservation_id = $1 AND kind = 'consumed'", resId));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_iss_failure");
        }

        await PostIssueOkAsync(manager, body, key);
        await AssertReconciledAsync(database, mat.Material, 5m, 0m, physicalVersion: 2, version: 4);
    }

    [Fact]
    public async Task DatabaseTriggersEnforceIssueSourceLinkageCapacityDuplicateConsumptionAndImmutability()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "5")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(manager, jobId, signOffReference: null);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var resId = Assert.Single((await ReserveOkAsync(manager, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        var valid = await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(jobId, reqId, mat.Material, "1", new IssueAlloc(resId, "1", "0"))], Reference: "IMM-1"));
        var postingId = PostingId(valid);
        var movId = Assert.Single(valid.GetProperty("lines").EnumerateArray()).GetProperty("movementId").GetGuid();

        // Immutability triggers reject UPDATE and DELETE even as database owner!
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "UPDATE ims.stock_postings SET issue_reference = 'tampered' WHERE id = $1", postingId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "DELETE FROM ims.stock_postings WHERE id = $1", postingId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "UPDATE ims.stock_movements SET quantity_delta = -9 WHERE id = $1", movId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "DELETE FROM ims.stock_movements WHERE id = $1", movId);

        // 1) Reserved movement WITHOUT consumed event fails deferred require_movement_projection trigger.
        await AssertRuntimeTxErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@op, @actor, @op, 'PostStockIssue', repeat('1', 64), 1, transaction_timestamp());
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at)
            VALUES (@op, @op, @actor, 'issue', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, transaction_timestamp());
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version, requirement_id, issue_source)
            VALUES (@op, @op, 1, @mat, @unit, -1, 'issue', 3, @req, 'reserved');
            UPDATE ims.stock_positions SET on_hand = on_hand - 1, physical_version = physical_version + 1, version = version + 1 WHERE material_id = @mat;
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES (gen_random_uuid(), @actor, @op, 'business', 'PostStockIssue', 'stock_posting', @op::text, transaction_timestamp());
            UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                result_metadata = jsonb_build_object('status', 201, 'body', '{}'::jsonb, 'targetId', @op::text) WHERE id = @op;
            """, manager.Staff.Id, mat, reqId, resId);

        // 2) Unreserved_job movement WITH a consumed event fails check_reservation_event_claim.
        await AssertRuntimeTxErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@op, @actor, @op, 'PostStockIssue', repeat('2', 64), 1, transaction_timestamp());
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at)
            VALUES (@op, @op, @actor, 'issue', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, transaction_timestamp());
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version, requirement_id, issue_source)
            VALUES (@op, @op, 1, @mat, @unit, -1, 'issue', 3, @req, 'unreserved_job');
            INSERT INTO ims.reservation_events (id, reservation_id, operation_receipt_id, event_no, kind, quantity, position_version, actor_id, recorded_at, effective_date, issue_movement_id)
            VALUES (gen_random_uuid(), @res, @op, 1, 'consumed', 1, 5, @actor, transaction_timestamp(), (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, @op);
            """, manager.Staff.Id, mat, reqId, resId);

        // 3) Direct unreserved_job exceeding approved demand (Q=5, I=1, S=2 -> max U=2; attempting -4!) blocked at commit!
        await AssertRuntimeTxErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@op, @actor, @op, 'PostStockIssue', repeat('3', 64), 1, transaction_timestamp());
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at)
            VALUES (@op, @op, @actor, 'issue', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, transaction_timestamp());
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version, requirement_id, issue_source)
            VALUES (@op, @op, 1, @mat, @unit, -4, 'issue', 3, @req, 'unreserved_job');
            UPDATE ims.stock_positions SET on_hand = on_hand - 4, physical_version = physical_version + 1, version = version + 1 WHERE material_id = @mat;
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES (gen_random_uuid(), @actor, @op, 'business', 'PostStockIssue', 'stock_posting', @op::text, transaction_timestamp());
            UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                result_metadata = jsonb_build_object('status', 201, 'body', '{}'::jsonb, 'targetId', @op::text) WHERE id = @op;
            """, manager.Staff.Id, mat, reqId, resId);

        // 4) Physical posting trying to INCREASE reserved quantity blocked at commit!
        await AssertRuntimeTxErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@op, @actor, @op, 'PostStockIssue', repeat('4', 64), 1, transaction_timestamp());
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at)
            VALUES (@op, @op, @actor, 'issue', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, transaction_timestamp());
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version, non_job_purpose, issue_source)
            VALUES (@op, @op, 1, @mat, @unit, -1, 'issue', 3, 'Bad reserved bump', 'non_job');
            UPDATE ims.stock_positions SET on_hand = on_hand - 1, reserved = reserved + 1, physical_version = physical_version + 1, version = version + 1 WHERE material_id = @mat;
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES (gen_random_uuid(), @actor, @op, 'business', 'PostStockIssue', 'stock_posting', @op::text, transaction_timestamp());
            UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                result_metadata = jsonb_build_object('status', 201, 'body', '{}'::jsonb, 'targetId', @op::text) WHERE id = @op;
            """, manager.Staff.Id, mat, reqId, resId);

        // 5) Duplicate (issue_movement_id, reservation_id) consumed event rejected by partial unique index!
        await AssertRuntimeTxErrorAsync(PostgresErrorCodes.UniqueViolation, """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (@op, @actor, @op, 'PostStockIssue', repeat('5', 64), 1, transaction_timestamp());
            INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at)
            VALUES (@op, @op, @actor, 'issue', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, transaction_timestamp());
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version, requirement_id, issue_source)
            VALUES (@op, @op, 1, @mat, @unit, -2, 'issue', 3, @req, 'reserved');
            INSERT INTO ims.reservation_events (id, reservation_id, operation_receipt_id, event_no, kind, quantity, position_version, actor_id, recorded_at, effective_date, issue_movement_id)
            VALUES (gen_random_uuid(), @res, @op, 1, 'consumed', 1, 5, @actor, transaction_timestamp(), (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, @op);
            INSERT INTO ims.reservation_events (id, reservation_id, operation_receipt_id, event_no, kind, quantity, position_version, actor_id, recorded_at, effective_date, issue_movement_id)
            VALUES (gen_random_uuid(), @res, @op, 2, 'consumed', 1, 5, @actor, transaction_timestamp(), (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, @op);
            """, manager.Staff.Id, mat, reqId, resId);

        await AssertReconciledAsync(database, mat.Material, 9m, 2m, physicalVersion: 2, version: 4);
    }

    [Fact]
    public async Task UpgradeFromPopulatedIms020BaselineBackfillsLegacyIssuePreservesReservationsAndBlocksDowngrade()
    {
        const string ims020 = "20261206082217_StockReservations";
        await using var tempDb = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(tempDb, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(ims020, ct);

        await using var host = new InventoryTestHost("Development", runtime, configureServices: services =>
            services.AddSingleton(new BusinessAction(SyntheticReceiptHistory.Action, PermissionKeys.StockReceiptPost,
                "stock_posting", BusinessResponseScope.StandardMaterial)));
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var mat = await CreateItemAsync(manager, precision: 3);
        await EstablishAsync(manager, approver, OpeningLine(mat, "0"));
        var supplier = Id(await SupplierCatalogueTests.CreateAsync(manager, SupplierCatalogueTests.Sample("Synthetic-020-upg")));

        var receiptId = Guid.NewGuid();
        var legacyIssueId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        var resId = Guid.NewGuid();
        await using (var owner = new NpgsqlConnection(migration))
        {
            await owner.OpenAsync(ct);
            await using (var tx1 = await owner.BeginTransactionAsync(ct))
            {
                // Pre-IMS-021 receipt (+2.125) -> H=2.125, phys=1, ver=2.
                await SyntheticReceiptHistory.StageAsync(owner, tx1, receiptId, manager.Staff.Id, mat, supplier, ct: ct);
                await tx1.CommitAsync(ct);
            }
            await using (var tx2 = await owner.BeginTransactionAsync(ct))
            {
                // Legacy synthetic non-job issue (-0.125) -> H=2.000, phys=2, ver=3.
                await using var legacyIss = new NpgsqlCommand("""
                    INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                    VALUES (@op, @actor, @op, 'SyntheticLegacyIssue', repeat('e', 64), 1, transaction_timestamp());
                    INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at)
                    VALUES (@op, @op, @actor, 'issue', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date, transaction_timestamp());
                    INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version, non_job_purpose)
                    VALUES (@op, @op, 1, @mat, @unit, -0.125, 'issue', 2, 'Legacy workshop consumable');
                    UPDATE ims.stock_positions SET on_hand = 2.000, physical_version = 2, version = 3, updated_at = transaction_timestamp()
                    WHERE material_id = @mat;
                    INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                    VALUES (gen_random_uuid(), @actor, @op, 'business', 'SyntheticLegacyIssue', 'stock_posting', @op::text, transaction_timestamp());
                    UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                        result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', @op::text) WHERE id = @op;
                    """, owner, tx2);
                legacyIss.Parameters.AddWithValue("op", legacyIssueId);
                legacyIss.Parameters.AddWithValue("actor", manager.Staff.Id);
                legacyIss.Parameters.AddWithValue("mat", mat.Material);
                legacyIss.Parameters.AddWithValue("unit", mat.Unit);
                await legacyIss.ExecuteNonQueryAsync(ct);
                await tx2.CommitAsync(ct);
            }
            await using (var tx3a = await owner.BeginTransactionAsync(ct))
            {
                await using var draftCmd = new NpgsqlCommand("""
                    INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                    VALUES (@act, @actor, @act, 'CreateJobDraft', repeat('f', 64), 1, transaction_timestamp());
                    INSERT INTO ims.jobs (id, external_reference, external_reference_key, title, created_by, created_at, updated_by, updated_at, version, current_requirement_revision)
                    VALUES (@job, 'SYN-020-JOB', 'SYN-020-JOB', 'Pre-IMS-021 active job', @actor, transaction_timestamp(), @actor, transaction_timestamp(), 0, 1);
                    INSERT INTO ims.job_requirements (id, job_id, material_id, base_unit_id, quantity_precision)
                    VALUES (@req, @job, @mat, @unit, 3);
                    INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, line_count)
                    VALUES (@job, 1, @act, @actor, transaction_timestamp(), 1);
                    INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
                    VALUES (@job, 1, @req, 2.000, 1);
                    INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                    VALUES (gen_random_uuid(), @actor, @act, 'business', 'CreateJobDraft', 'job', @job::text, transaction_timestamp());
                    UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                        result_metadata = jsonb_build_object('status', 201, 'body', '{}'::jsonb, 'targetId', @job::text) WHERE id = @act;
                    """, owner, tx3a);
                draftCmd.Parameters.AddWithValue("act", Guid.NewGuid());
                draftCmd.Parameters.AddWithValue("actor", manager.Staff.Id);
                draftCmd.Parameters.AddWithValue("job", jobId);
                draftCmd.Parameters.AddWithValue("req", reqId);
                draftCmd.Parameters.AddWithValue("mat", mat.Material);
                draftCmd.Parameters.AddWithValue("unit", mat.Unit);
                await draftCmd.ExecuteNonQueryAsync(ct);
                await tx3a.CommitAsync(ct);
            }
            await using (var tx3b = await owner.BeginTransactionAsync(ct))
            {
                await using var approveCmd = new NpgsqlCommand("""
                    INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                    VALUES (@rel, @actor, @rel, 'SyntheticApprovedJobFixture', repeat('9', 64), 1, transaction_timestamp());
                    INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at)
                    VALUES (@job, 2, @rel, @actor, transaction_timestamp(), 'Legacy approve', 1, @actor, transaction_timestamp());
                    INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
                    VALUES (@job, 2, @req, 2.000, 1);
                    UPDATE ims.jobs SET status = 'active', version = 1, current_requirement_revision = 2,
                        original_approved_revision = 2, current_approved_revision = 2, updated_by = @actor, updated_at = transaction_timestamp()
                    WHERE id = @job;
                    INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                    VALUES (gen_random_uuid(), @actor, @rel, 'business', 'SyntheticApprovedJobFixture', 'job', @job::text, transaction_timestamp());
                    UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                        result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', @job::text) WHERE id = @rel;
                    """, owner, tx3b);
                approveCmd.Parameters.AddWithValue("rel", Guid.NewGuid());
                approveCmd.Parameters.AddWithValue("actor", manager.Staff.Id);
                approveCmd.Parameters.AddWithValue("job", jobId);
                approveCmd.Parameters.AddWithValue("req", reqId);
                await approveCmd.ExecuteNonQueryAsync(ct);
                await tx3b.CommitAsync(ct);
            }
            await using (var tx3c = await owner.BeginTransactionAsync(ct))
            {
                // Pre-IMS-021 reservation of 1.500 (allocated) -> H=2.000, R=1.500, A=0.500, phys=2, ver=4.
                await using var resCmd = new NpgsqlCommand("""
                    INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                    VALUES (@resOp, @actor, @resOp, 'ReserveJobStock', repeat('8', 64), 1, transaction_timestamp());
                    INSERT INTO ims.reservations (id, requirement_id, job_id, material_id, allocated_quantity, remaining_quantity, created_by, created_at, version)
                    VALUES (@res, @req, @job, @mat, 1.500, 1.500, @actor, transaction_timestamp(), 0);
                    INSERT INTO ims.reservation_events (id, reservation_id, operation_receipt_id, event_no, kind, quantity, position_version, actor_id, recorded_at, effective_date)
                    VALUES (gen_random_uuid(), @res, @resOp, 1, 'allocated', 1.500, 4, @actor, transaction_timestamp(), (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date);
                    UPDATE ims.stock_positions SET reserved = 1.500, version = 4, updated_at = transaction_timestamp() WHERE material_id = @mat;
                    INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                    VALUES (gen_random_uuid(), @actor, @resOp, 'business', 'ReserveJobStock', 'job', @job::text, transaction_timestamp());
                    UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                        result_metadata = jsonb_build_object('status', 201, 'body', '{}'::jsonb, 'targetId', @job::text) WHERE id = @resOp;
                    """, owner, tx3c);
                resCmd.Parameters.AddWithValue("resOp", Guid.NewGuid());
                resCmd.Parameters.AddWithValue("actor", manager.Staff.Id);
                resCmd.Parameters.AddWithValue("job", jobId);
                resCmd.Parameters.AddWithValue("req", reqId);
                resCmd.Parameters.AddWithValue("res", resId);
                resCmd.Parameters.AddWithValue("mat", mat.Material);
                await resCmd.ExecuteNonQueryAsync(ct);
                await tx3c.CommitAsync(ct);
            }

            // Apply the complete idempotent upgrade from IMS-020 twice.
            var sql = migrator.GenerateScript(ims020, options: MigrationsSqlGenerationOptions.Idempotent);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
            Assert.Empty(await context.Database.GetPendingMigrationsAsync(ct));

            // Legacy synthetic non-job issue backfilled to 'non_job'.
            await using var checkSrc = new NpgsqlCommand("SELECT issue_source FROM ims.stock_movements WHERE id = $1", owner);
            checkSrc.Parameters.AddWithValue(legacyIssueId);
            Assert.Equal("non_job", Assert.IsType<string>(await checkSrc.ExecuteScalarAsync(ct)));
        }

        // Release 0.500 then consume 0.750 via real ims_runtime API!
        await ReleaseOkAsync(manager, jobId, new ReleaseBody("1", "Trim legacy res", [new ReleaseLine(resId, reqId, mat.Material, "0.500", "0")]));
        await PostIssueOkAsync(manager, new IssueBody([ReservedLine(jobId, reqId, mat.Material, "0.750", new IssueAlloc(resId, "0.750", "1"))], Reference: "POST-UPG-1"));

        var reqSummary = Assert.Single((await ReadReservationsAsync(manager, jobId)).GetProperty("requirements").EnumerateArray());
        Assert.Equal("0.750", reqSummary.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("0.750", reqSummary.GetProperty("consumedTotal").GetString());
        Assert.Equal("0.500", reqSummary.GetProperty("releasedTotal").GetString());
        Assert.Equal("0.250", reqSummary.GetProperty("outstandingReserved").GetString());

        // StockIssues Down() refuses rollback when job-linked movement / consumed event / issue_reference exists!
        await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(ims020, ct));
        await migrator.MigrateAsync(cancellationToken: ct);
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(legacyIssueId, "0.125")]));
        Assert.Equal("0.000", (await GetAsync(manager, History(legacyIssueId))).GetProperty("remainingDispositionCapacity").GetString());
        Assert.Equal("0.750", (await RequirementAsync(manager, jobId)).GetProperty("effectiveNetIssued").GetString());
    }

    private async Task AssertMigratorErrorAsync(string sqlState, string sql, params object[] parameters)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync(sql, parameters));
        Assert.Equal(sqlState, ex.SqlState);
    }

    private async Task AssertRuntimeTxErrorAsync(string sqlState, string sql, Guid actorId, Item mat, Guid reqId, Guid resId)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var conn = new NpgsqlConnection(database.Runtime);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("op", Guid.NewGuid());
            cmd.Parameters.AddWithValue("actor", actorId);
            cmd.Parameters.AddWithValue("mat", mat.Material);
            cmd.Parameters.AddWithValue("unit", mat.Unit);
            cmd.Parameters.AddWithValue("req", reqId);
            cmd.Parameters.AddWithValue("res", resId);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        });
        Assert.Equal(sqlState, ex.SqlState);
    }
}
