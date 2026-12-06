using System.Net;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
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
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobReservationPersistenceTests(AuthenticationDatabaseFixture database)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    [Theory]
    [InlineData("control.operation_receipts", "action <> 'ReserveJobStock' OR committed_at IS NOT NULL")]
    [InlineData("ims.reservations", "false")]
    [InlineData("ims.reservation_events", "false")]
    [InlineData("ims.stock_positions", "reserved = 0")]
    [InlineData("control.audit_events", "action <> 'ReserveJobStock'")]
    [InlineData("control.operation_receipts", "action <> 'ReserveJobStock' OR committed_at IS NULL")]
    public async Task ReserveRollsBackAtEveryPersistenceStageAndSameKeyCanRetry(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "5")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(manager, jobId);
        await PostResultAsync(manager, Delivery(mat, "10"));

        var key = Guid.NewGuid();
        var body = new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")], "Rollback probe");
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_res_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var failed = await ReserveAsync(manager, jobId, body, key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, mat.Material, 10m, 0m, 1, 2);
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.reservations WHERE job_id = $1", jobId));
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM control.audit_events WHERE target_id = $1::text AND action = 'ReserveJobStock'", jobId));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_res_failure");
        }

        await ReserveOkAsync(manager, jobId, body, key);
        await AssertReconciledAsync(database, mat.Material, 10m, 3m, 1, 3);
        await AssertReservationOperationEvidenceAsync(database, key, jobId, JobReservationCommands.Reserve, 1, "Rollback probe");
    }

    [Theory]
    [InlineData("ims.reservations", "version = 0")]
    [InlineData("ims.reservation_events", "kind <> 'released'")]
    [InlineData("ims.stock_positions", "reserved <> 2")]
    [InlineData("control.audit_events", "action <> 'ReleaseJobReservation'")]
    [InlineData("control.operation_receipts", "action <> 'ReleaseJobReservation' OR committed_at IS NULL")]
    public async Task ReleaseRollsBackAtEveryPersistenceStageAndPreservesOutstandingReservation(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "5")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(manager, jobId);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var resId = Assert.Single((await ReserveOkAsync(manager, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        var key = Guid.NewGuid();
        var body = new ReleaseBody("1", "Rollback release probe", [new ReleaseLine(resId, reqId, mat.Material, "1", "0")]);
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_rel_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var failed = await ReleaseAsync(manager, jobId, body, key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, mat.Material, 10m, 3m, 1, 3);
            Assert.Equal(3m, await database.ReadScalarAsMigratorAsync<decimal>(
                "SELECT remaining_quantity FROM ims.reservations WHERE id = $1", resId));
            Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.reservation_events WHERE reservation_id = $1", resId));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_rel_failure");
        }

        await ReleaseOkAsync(manager, jobId, body, key);
        await AssertReconciledAsync(database, mat.Material, 10m, 2m, 1, 4);
    }

    [Theory]
    [InlineData("control.operation_receipts", "action <> 'ActivateJob' OR committed_at IS NOT NULL")]
    [InlineData("ims.job_requirement_revisions", "approved_by IS NULL")]
    [InlineData("ims.job_requirement_revision_lines", "revision = 1")]
    [InlineData("ims.jobs", "status = 'draft'")]
    [InlineData("ims.reservations", "false")]
    [InlineData("ims.reservation_events", "false")]
    [InlineData("ims.stock_positions", "reserved = 0")]
    [InlineData("control.audit_events", "action <> 'ActivateJob'")]
    [InlineData("control.operation_receipts", "action <> 'ActivateJob' OR committed_at IS NULL")]
    public async Task ActivationRollsBackCompletelyAtEveryStageLeavingJobDraft(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 2, "90.00");
        var jobId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "150.00"))));
        var plan = BuildPlanFromPreview(await PreviewAsync(manager, jobId));
        var key = Guid.NewGuid();

        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_act_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var failed = await ActivateAsync(manager, jobId, plan, key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, mat.Material, 90.00m, 0m, 1, 1);
            Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
                SELECT j.status = 'draft'
                    AND j.version = 0
                    AND j.current_requirement_revision = 1
                    AND j.original_approved_revision IS NULL
                    AND j.current_approved_revision IS NULL
                    AND (SELECT count(*) FROM ims.job_requirement_revisions r WHERE r.job_id = j.id) = 1
                    AND NOT EXISTS (SELECT 1 FROM ims.reservations r WHERE r.job_id = j.id)
                    AND NOT EXISTS (SELECT 1 FROM control.audit_events a WHERE a.target_id = j.id::text AND a.action = 'ActivateJob')
                FROM ims.jobs j WHERE j.id = $1
                """, jobId));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_act_failure");
        }

        using var ok = await ActivateAsync(manager, jobId, plan, key);
        await RequireJsonAsync(ok, HttpStatusCode.OK);
        await AssertReconciledAsync(database, mat.Material, 90.00m, 90.00m, 1, 2);
    }

    [Theory]
    [InlineData("ims.reservations", "version = 0")]
    [InlineData("ims.reservation_events", "kind <> 'allocated'")]
    [InlineData("ims.stock_positions", "version < 4")]
    [InlineData("control.audit_events", "action <> 'ReallocateJobStock'")]
    [InlineData("control.operation_receipts", "action <> 'ReallocateJobStock' OR committed_at IS NULL")]
    public async Task ReallocateRollsBackBothJobsAtomicallyOnPersistenceFailure(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var src = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "5")));
        var dst = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "5")));
        var srcId = JobId(src);
        var dstId = JobId(dst);
        var srcReq = Id(LineFor(Snapshot(src), mat.Material));
        var dstReq = Id(LineFor(Snapshot(dst), mat.Material));
        await ActivateFromPreviewAsync(manager, srcId);
        await ActivateFromPreviewAsync(manager, dstId);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var srcRes = Assert.Single((await ReserveOkAsync(manager, srcId,
            new ReserveBody("1", "2", [new ReserveLine(srcReq, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        var key = Guid.NewGuid();
        var body = new ReallocateBody(srcId, "1", dstId, "1", "2", "Rollback realloc",
            [new ReallocateLine(srcRes, srcReq, dstReq, mat.Material, "2", "0")]);
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_realloc_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var failed = await ReallocateAsync(manager, body, key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, mat.Material, 10m, 3m, 1, 3);
            Assert.Equal(3m, await database.ReadScalarAsMigratorAsync<decimal>(
                "SELECT remaining_quantity FROM ims.reservations WHERE id = $1", srcRes));
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.reservations WHERE job_id = $1", dstId));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_realloc_failure");
        }

        await ReallocateOkAsync(manager, body, key);
        await AssertReconciledAsync(database, mat.Material, 10m, 3m, 1, 4);
    }

    [Fact]
    public async Task DatabaseEnforcesImmutableEventsCompositeForeignKeysProjectionReconciliationAndArchiveGuards()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var otherMat = await EstablishWithReceiptAsync(manager, approver, 0, "10");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "5")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(manager, jobId);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var resJson = await ReserveOkAsync(manager, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")]));
        var resId = Assert.Single(resJson.GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        // Direct unbacked stock_positions.reserved write fails under runtime with CheckViolation (23514).
        await using var runtime = new NpgsqlConnection(database.Runtime);
        await runtime.OpenAsync();
        await AssertSqlErrorAsync(runtime, PostgresErrorCodes.CheckViolation,
            "UPDATE ims.stock_positions SET reserved = 4, version = version + 1 WHERE material_id = $1", mat.Material);
        await AssertSqlErrorAsync(runtime, PostgresErrorCodes.CheckViolation,
            "UPDATE ims.stock_positions SET reserved = 4 WHERE material_id = $1", mat.Material);
        // Unbacked approved revision insert fails trigger; revision UPDATE remains privilege-denied.
        await AssertSqlErrorAsync(runtime, PostgresErrorCodes.CheckViolation,
            "INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at) VALUES ($1, 9, gen_random_uuid(), $2, now(), 'x', 1, $2, now())",
            jobId, manager.Staff.Id);
        await AssertSqlErrorAsync(runtime, PostgresErrorCodes.InsufficientPrivilege,
            "UPDATE ims.job_requirement_revisions SET approved_by = $2 WHERE job_id = $1",
            jobId, manager.Staff.Id);

        // Even as database owner, immutable triggers and constraints reject corruption.
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "UPDATE ims.reservation_events SET quantity = 99 WHERE reservation_id = $1", resId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "DELETE FROM ims.reservation_events WHERE reservation_id = $1", resId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "DELETE FROM ims.reservations WHERE id = $1", resId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "UPDATE ims.reservations SET allocated_quantity = 99, version = version + 1 WHERE id = $1", resId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "UPDATE ims.reservations SET remaining_quantity = 2, version = version + 1 WHERE id = $1", resId);
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation,
            "UPDATE ims.materials SET is_active = false WHERE id = $1", mat.Material);

        // Mismatched (requirement_id, job_id, material_id) rejected by protect_reservation_identity BEFORE trigger
        // AND independently rejected by composite FK fk_reservations_requirement_scope when the trigger is disabled.
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO ims.reservations (id, requirement_id, job_id, material_id, allocated_quantity, remaining_quantity, created_by, created_at, version)
            VALUES (gen_random_uuid(), $1, $2, $3, 1, 1, $4, now(), 0)
            """, reqId, jobId, otherMat.Material, manager.Staff.Id);
        await using (var fkConn = new NpgsqlConnection(database.Migration))
        {
            await fkConn.OpenAsync();
            await using var fkTx = await fkConn.BeginTransactionAsync();
            await using (var disable = new NpgsqlCommand("ALTER TABLE ims.reservations DISABLE TRIGGER protect_reservation_identity", fkConn, fkTx))
                await disable.ExecuteNonQueryAsync();
            var fkEx = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var insert = new NpgsqlCommand("""
                    INSERT INTO ims.reservations (id, requirement_id, job_id, material_id, allocated_quantity, remaining_quantity, created_by, created_at, version)
                    VALUES (gen_random_uuid(), $1, $2, $3, 1, 1, $4, now(), 0)
                    """, fkConn, fkTx);
                insert.Parameters.AddWithValue(reqId);
                insert.Parameters.AddWithValue(jobId);
                insert.Parameters.AddWithValue(otherMat.Material);
                insert.Parameters.AddWithValue(manager.Staff.Id);
                await insert.ExecuteNonQueryAsync();
            });
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, fkEx.SqlState);
            Assert.Equal("fk_reservations_requirement_scope", fkEx.ConstraintName);
            await fkTx.RollbackAsync();
        }

        // Orphaned reservation without allocated event fails deferred consistency trigger.
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO ims.reservations (id, requirement_id, job_id, material_id, allocated_quantity, remaining_quantity, created_by, created_at, version)
            VALUES (gen_random_uuid(), $1, $2, $3, 1, 1, $4, now(), 0)
            """, reqId, jobId, mat.Material, manager.Staff.Id);

        // Unsupported future event kinds and unlinked consumed event fail CHECK constraints.
        foreach (var kind in new[] { "compensating_restore", "compensating_release" })
        {
            await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation, $"""
                INSERT INTO ims.reservation_events (id, reservation_id, operation_receipt_id, event_no, kind, quantity, position_version, actor_id, recorded_at, effective_date, reason)
                VALUES (gen_random_uuid(), $1, gen_random_uuid(), 1, '{kind}', 1, 3, $2, now(), CURRENT_DATE, 'unsupported')
                """, resId, manager.Staff.Id);
        }
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO ims.reservation_events (id, reservation_id, operation_receipt_id, event_no, kind, quantity, position_version, actor_id, recorded_at, effective_date, reason)
            VALUES (gen_random_uuid(), $1, gen_random_uuid(), 1, 'consumed', 1, 3, $2, now(), CURRENT_DATE, NULL)
            """, resId, manager.Staff.Id);

        // Draft-job reservation insert fails deferred trigger.
        var draftJob = await CreateDraftAsync(manager, NewDraft(new DraftLine(otherMat.Material, "5")));
        var draftJobId = JobId(draftJob);
        var draftReqId = Id(LineFor(Snapshot(draftJob), otherMat.Material));
        await AssertMigratorErrorAsync(PostgresErrorCodes.CheckViolation, """
            INSERT INTO ims.reservations (id, requirement_id, job_id, material_id, allocated_quantity, remaining_quantity, created_by, created_at, version)
            VALUES (gen_random_uuid(), $1, $2, $3, 1, 1, $4, now(), 0)
            """, draftReqId, draftJobId, otherMat.Material, manager.Staff.Id);

        await AssertReconciledAsync(database, mat.Material, 10m, 3m, 1, 3);
    }

    [Fact]
    public async Task UpgradeFromPopulatedIms019BaselinePreservesHistoryAndRefusesRollbackWithReservations()
    {
        const string ims019 = "20261206070826_JobDraftFoundation";
        await using var tempDb = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(tempDb, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(ims019, ct);

        await using var preHost = new InventoryTestHost("Development", runtime, configureServices: services =>
            services.AddSingleton(new BusinessAction(SyntheticReceiptHistory.Action, PermissionKeys.StockReceiptPost,
                "stock_posting", BusinessResponseScope.StandardMaterial)));
        using var manager = await SignInAsync(preHost, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(preHost, StaffRoles.ManagementApprover);
        var mat = await CreateItemAsync(manager, precision: 3);
        await EstablishAsync(manager, approver, OpeningLine(mat, "0"));
        var supplier = Id(await SupplierCatalogueTests.CreateAsync(manager, SupplierCatalogueTests.Sample("Synthetic-019-upg")));
        var receiptKey = Guid.NewGuid();
        var draftKey = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        await using (var preConn = new NpgsqlConnection(runtime))
        {
            await preConn.OpenAsync(ct);
            await using (var tx = await preConn.BeginTransactionAsync(ct))
            {
                await SyntheticReceiptHistory.StageAsync(preConn, tx, receiptKey, manager.Staff.Id, mat, supplier, ct: ct);
                await tx.CommitAsync(ct);
            }
            await using (var tx = await preConn.BeginTransactionAsync(ct))
            {
                await using var cmd = new NpgsqlCommand("""
                    SELECT id FROM identity.users WHERE id = @actor FOR NO KEY UPDATE;
                    INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                    VALUES (@op, @actor, @op, 'CreateJobDraft', repeat('b', 64), 1, transaction_timestamp());
                    INSERT INTO ims.jobs (id, external_reference, external_reference_key, title, created_by, created_at, updated_by, updated_at, version, current_requirement_revision)
                    VALUES (@job, 'SYN-UPG-019', 'SYN-UPG-019', 'Synthetic pre-upgrade draft', @actor, transaction_timestamp(), @actor, transaction_timestamp(), 0, 1);
                    INSERT INTO ims.job_requirements (id, job_id, material_id, base_unit_id, quantity_precision)
                    VALUES (@req, @job, @mat, @unit, 3);
                    INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count)
                    VALUES (@job, 1, @op, @actor, transaction_timestamp(), NULL, 1);
                    INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
                    VALUES (@job, 1, @req, 5.000, 1);
                    INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                    VALUES (gen_random_uuid(), @actor, @op, 'business', 'CreateJobDraft', 'job', @job::text, transaction_timestamp());
                    UPDATE control.operation_receipts
                    SET committed_at = transaction_timestamp(),
                        result_metadata = jsonb_build_object('status', 201, 'body', '{}'::jsonb, 'targetId', @job::text)
                    WHERE id = @op;
                    """, preConn, tx);
                cmd.Parameters.AddWithValue("op", draftKey);
                cmd.Parameters.AddWithValue("actor", manager.Staff.Id);
                cmd.Parameters.AddWithValue("job", jobId);
                cmd.Parameters.AddWithValue("req", reqId);
                cmd.Parameters.AddWithValue("mat", mat.Material);
                cmd.Parameters.AddWithValue("unit", mat.Unit);
                await cmd.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
            }
        }

        // Apply idempotent SQL upgrade script twice!
        var sql = migrator.GenerateScript(ims019, options: MigrationsSqlGenerationOptions.Idempotent);
        await using var owner = new NpgsqlConnection(migration);
        await owner.OpenAsync(ct);
        await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
        await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(ct));
        Assert.False(context.Database.HasPendingModelChanges());

        // Existing Gate 1 receipt and IMS-019 draft stay readable intact.
        Assert.Equal(receiptKey, Id(await GetAsync(manager, $"{Postings}/{receiptKey}")));
        var upgradedJob = await GetAsync(manager, $"{Jobs}/{jobId}");
        Assert.Equal("SYN-UPG-019", Summary(upgradedJob).GetProperty("jobCardReference").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, Snapshot(upgradedJob).GetProperty("signOffReference").ValueKind);

        // New preview route works immediately on the upgraded draft job with activation enabled!
        var preview = await PreviewAsync(manager, jobId);
        Assert.True(preview.GetProperty("activationEnabled").GetBoolean());
        Assert.True(preview.GetProperty("actorCanActivate").GetBoolean());
        Assert.True(preview.GetProperty("planEligible").GetBoolean());
        Assert.True(preview.GetProperty("canActivate").GetBoolean());
        var line = Assert.Single(preview.GetProperty("lines").EnumerateArray());
        Assert.Equal("2.125", line.GetProperty("proposedAllocation").GetString());
        Assert.Equal("2.875", line.GetProperty("proposedShortage").GetString());

        // Empty-history downgrade succeeds and clean re-upgrade succeeds.
        await migrator.MigrateAsync(ims019, ct);
        await migrator.MigrateAsync(null, ct);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(ct));

        // Activate via real public runtime endpoint, then verify rollback refuses to drop populated activation/reservation history.
        await ActivateFromPreviewAsync(manager, jobId, reason: "Upgrade sign-off", signOffReference: "UPG-01");
        await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(ims019, ct));
    }

    private async Task AssertMigratorErrorAsync(string sqlState, string sql, params object[] parameters)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync(sql, parameters));
        Assert.Equal(sqlState, ex.SqlState);
    }

    private static async Task AssertSqlErrorAsync(NpgsqlConnection connection, string sqlState, string sql, params object[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters) cmd.Parameters.AddWithValue(parameter);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal(sqlState, ex.SqlState);
    }
}
