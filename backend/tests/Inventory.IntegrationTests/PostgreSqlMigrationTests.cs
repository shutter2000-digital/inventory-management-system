using System.Net;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class PostgreSqlMigrationTests
{
    private const string StaffAuthenticationMigration = "20261203081357_StaffAuthentication";
    private const string AuthorizationMigration = "20261203134521_AuthorizationFoundation";
    private const string MaterialCatalogueMigration = "20261204090232_MaterialCatalogue";
    private const string StockKernelMigration = "20261204114132_StockTransactionKernel";
    private const string OpeningMigration = "20261204135603_OpeningStock";
    private const string SupplierMigration = "20261204151344_SupplierCatalogue";
    private const string StockReceiptMigration = "20261204200547_StockReceipts";
    private const string JobDraftMigration = "20261206070826_JobDraftFoundation";
    private const string StockReservationsMigration = "20261206082217_StockReservations";
    private const string StockIssuesMigration = "20261206093515_StockIssues";
    private const string JobActivationMigration = "20261206095045_JobActivationRuntime";
    private const string StockReturnsMigration = "20261206140859_StockReturns";
    private const string JobClosureMigration = "20261206155040_JobClosure";

    [Theory]
    [InlineData(null, 0)]
    [InlineData("20261201095933_FoundationSchemas", 1)]
    [InlineData("20261202153646_IdentityPersistence", 2)]
    [InlineData(StaffAuthenticationMigration, 3)]
    [InlineData(AuthorizationMigration, 4)]
    [InlineData(MaterialCatalogueMigration, 5)]
    [InlineData(StockKernelMigration, 6)]
    [InlineData(OpeningMigration, 7)]
    [InlineData(SupplierMigration, 8)]
    [InlineData(StockReceiptMigration, 9)]
    [InlineData(JobDraftMigration, 10)]
    [InlineData(StockReservationsMigration, 11)]
    [InlineData(StockIssuesMigration, 12)]
    [InlineData(JobActivationMigration, 13)]
    [InlineData(StockReturnsMigration, 14)]
    [InlineData("20261207200209_ControlledStockDispositions", 18)]
    [InlineData("20261208120000_StaffAccountReceipts", 19)]
    [InlineData("20261208143000_ReceiptCorrections", 20)]
    [InlineData("20261208154000_JobRequirementReductionRequests", 21)]
    [InlineData("20261208170000_JobRequirementReductionDecisions", 22)]
    [InlineData("20261208180000_JobWasteReplacement", 23)]
    [InlineData("20261208200000_ExceptionalJobClosures", 24)]
    [InlineData("20261208201000_JobOverruns", 25)]
    public async Task MigrationsSupportCleanDatabasesAndExistingSchemaUpgrades(string? previousMigration, int appliedCount)
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var cancellationToken = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, cancellationToken, previousMigration is not null);

        if (previousMigration is not null)
        {
            await using var previous = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
                .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public"))
                .Options);
            await previous.GetService<IMigrator>().MigrateAsync(previousMigration, cancellationToken);
            Assert.Equal(appliedCount, (await previous.Database.GetAppliedMigrationsAsync(cancellationToken)).Count());
            Assert.NotEmpty(await previous.Database.GetPendingMigrationsAsync(cancellationToken));
        }

        await using var factory = ApiHealthTests.CreateFactory("Production", runtime, bootstrapConfigured: true);
        using var client = factory.CreateClient();
        await ApiHealthTests.AssertHealthAsync(client, "/health/live", HttpStatusCode.OK, "Healthy");
        await ApiHealthTests.AssertHealthAsync(client, "/health/ready", HttpStatusCode.ServiceUnavailable, "Unhealthy");

        await InventoryPersistence.ApplyMigrationsAsync(migration, cancellationToken);
        await InventoryPersistence.ApplyMigrationsAsync(migration, cancellationToken);

        await using var scope = factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var roles = await context.Roles.OrderBy(role => role.Name).ToListAsync(cancellationToken);
        Assert.Equal(
            [
                (InventoryRoleCodes.FactoryManager, InventoryRoleCodes.FactoryManagerId),
                (InventoryRoleCodes.ManagementApprover, InventoryRoleCodes.ManagementApproverId),
                (InventoryRoleCodes.OperationalViewer, InventoryRoleCodes.OperationalViewerId),
                (InventoryRoleCodes.StaffViewer, InventoryRoleCodes.StaffViewerId),
                (InventoryRoleCodes.SystemAdmin, InventoryRoleCodes.SystemAdminId)
            ],
            roles.Select(role => (role.Name, role.Id)));
        Assert.Empty(await context.Users.ToListAsync(cancellationToken));
        Assert.Empty(await context.AdminBootstrapRecords.ToListAsync(cancellationToken));

        await using var runtimeConnection = new NpgsqlConnection(runtime);
        await runtimeConnection.OpenAsync(cancellationToken);
        await using var check = new NpgsqlCommand("""
            SELECT
                current_user,
                (SELECT count(*) FROM pg_catalog.pg_namespace WHERE nspname IN ('ims', 'identity', 'control')),
                (SELECT count(*) FROM public."__EFMigrationsHistory"),
                (SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname IN ('ims', 'control')),
                (SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname = 'identity'),
                (SELECT NOT (rolsuper OR rolcreatedb OR rolcreaterole) FROM pg_catalog.pg_roles WHERE rolname = current_user)
            """, runtimeConnection);
        await using (var reader = await check.ExecuteReaderAsync(cancellationToken))
        {
            Assert.True(await reader.ReadAsync(cancellationToken));
            Assert.Equal("ims_runtime", reader.GetString(0));
            Assert.Equal(3, reader.GetInt64(1));
            Assert.Equal(26, reader.GetInt64(2));
            Assert.Equal(34, reader.GetInt64(3));
            Assert.Equal(12, reader.GetInt64(4));
            Assert.True(reader.GetBoolean(5));
        }
        await AssertPermissionSeedsAsync(runtimeConnection, cancellationToken);

        await using var migratorConnection = new NpgsqlConnection(migration);
        await migratorConnection.OpenAsync(cancellationToken);
        await PostgreSqlTestDatabase.ExecuteAsync(migratorConnection,
            "CREATE TABLE public.future_table (id integer)", cancellationToken);
        foreach (var denied in new[]
        {
            "CREATE SCHEMA accidental_schema",
            "CREATE TABLE identity.accidental_table (id integer)",
            "DELETE FROM identity.users",
            "DELETE FROM identity.sessions",
            "UPDATE identity.sessions SET authorization_version = 1",
            "SELECT * FROM control.audit_events",
            "DELETE FROM control.audit_events",
            "UPDATE control.audit_events SET reason = 'changed'",
            "TRUNCATE TABLE control.audit_events",
            "INSERT INTO control.business_audit_events (id, action, target_type, recorded_at) VALUES (gen_random_uuid(), 'x', 'x', now())",
            "UPDATE control.business_audit_events SET reason = 'changed'",
            "DELETE FROM control.business_audit_events",
            "INSERT INTO control.security_audit_events (id, action, target_type, recorded_at) VALUES (gen_random_uuid(), 'x', 'x', now())",
            "UPDATE control.security_audit_events SET reason = 'changed'",
            "DELETE FROM control.security_audit_events",
            "SELECT * FROM identity.user_claims",
            "SELECT * FROM public.future_table",
            "INSERT INTO identity.permissions (key, description) VALUES ('unreviewed.permission', 'Denied')",
            "UPDATE identity.permissions SET description = 'Denied'",
            "DELETE FROM identity.permissions",
            "INSERT INTO identity.role_permissions (role_id, permission_key) VALUES (gen_random_uuid(), 'materials.read')",
            "UPDATE identity.role_permissions SET permission_key = 'materials.read'",
            "DELETE FROM identity.role_permissions",
            "TRUNCATE TABLE identity.role_permissions",
            "CREATE TABLE ims.accidental_table (id integer)",
            "DELETE FROM ims.materials",
            "DELETE FROM ims.material_categories",
            "DELETE FROM ims.units_of_measure",
            "DELETE FROM ims.stock_positions",
            "DELETE FROM ims.suppliers",
            "TRUNCATE TABLE ims.suppliers",
            "UPDATE ims.suppliers SET created_by = gen_random_uuid()",
            "UPDATE ims.jobs SET external_reference = 'hack'",
            "UPDATE ims.jobs SET title = 'hack'",
            "INSERT INTO ims.jobs (status) VALUES ('active')",
            "INSERT INTO ims.jobs (original_approved_revision) VALUES (1)",
            "INSERT INTO ims.jobs (current_approved_revision) VALUES (1)",
            "UPDATE ims.job_requirement_revisions SET reason = 'hack'",
            "UPDATE ims.job_requirement_revisions SET sign_off_reference = 'hack'",
            "DELETE FROM ims.job_requirement_revisions",
            "UPDATE ims.job_requirements SET quantity_precision = 0",
            "DELETE FROM ims.job_requirements",
            "DELETE FROM ims.jobs",
            "UPDATE ims.job_closures SET reason = 'changed'",
            "DELETE FROM ims.job_closures",
            "TRUNCATE TABLE ims.job_closures",
            "UPDATE ims.exceptional_job_closure_requests SET reason = 'changed'",
            "DELETE FROM ims.exceptional_job_closure_requests",
            "TRUNCATE TABLE ims.exceptional_job_closure_requests",
            "UPDATE ims.exceptional_job_closure_decisions SET reason = 'changed'",
            "DELETE FROM ims.exceptional_job_closure_decisions",
            "TRUNCATE TABLE ims.exceptional_job_closure_decisions",
            "UPDATE ims.job_requirement_reduction_requests SET reason = 'changed'",
            "DELETE FROM ims.job_requirement_reduction_requests",
            "TRUNCATE TABLE ims.job_requirement_reduction_requests",
            "UPDATE ims.job_requirement_reduction_decisions SET reason = 'changed'",
            "DELETE FROM ims.job_requirement_reduction_decisions",
            "TRUNCATE TABLE ims.job_requirement_reduction_decisions",
            "DELETE FROM ims.reservations",
            "TRUNCATE TABLE ims.reservations",
            "UPDATE ims.reservations SET allocated_quantity = 99",
            "UPDATE ims.reservations SET requirement_id = gen_random_uuid()",
            "UPDATE ims.reservations SET job_id = gen_random_uuid()",
            "UPDATE ims.reservations SET material_id = gen_random_uuid()",
            "UPDATE ims.reservations SET created_by = gen_random_uuid()",
            "UPDATE ims.reservation_events SET quantity = 99",
            "DELETE FROM ims.reservation_events",
            "TRUNCATE TABLE ims.reservation_events",
            "UPDATE ims.opening_batches SET prepared_by = gen_random_uuid()",
            "DELETE FROM ims.opening_batches",
            "UPDATE ims.opening_establishments SET established_at = now()",
            "DELETE FROM ims.opening_establishments",
            "UPDATE ims.stock_postings SET reason = 'changed'",
            "DELETE FROM ims.stock_postings",
            "UPDATE ims.stock_movements SET quantity_delta = 12",
            "DELETE FROM ims.stock_movements",
            "TRUNCATE TABLE ims.stock_movements",
            "UPDATE ims.issue_dispositions SET quantity_delta = 12",
            "DELETE FROM ims.issue_dispositions",
            "TRUNCATE TABLE ims.issue_dispositions",
            "UPDATE ims.receipt_correction_requests SET quantity = 12",
            "DELETE FROM ims.receipt_correction_requests",
            "UPDATE ims.receipt_correction_decisions SET reason = 'changed'",
            "DELETE FROM ims.receipt_correction_decisions",
            "TRUNCATE TABLE ims.receipt_correction_decisions",
            "DELETE FROM control.operation_receipts",
            "UPDATE control.operation_receipts SET payload_hash = repeat('f', 64)",
            "INSERT INTO control.operation_receipts (result_metadata) VALUES ('{}')"
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                PostgreSqlTestDatabase.ExecuteAsync(runtimeConnection, denied, cancellationToken));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }

        // The runtime reads audit history only through the scope views, which expose no scope or receipt column.
        foreach (var view in new[] { "control.business_audit_events", "control.security_audit_events" })
        {
            await PostgreSqlTestDatabase.ExecuteAsync(runtimeConnection, $"SELECT id, action FROM {view} LIMIT 1", cancellationToken);
            var hidden = await Assert.ThrowsAsync<PostgresException>(() =>
                PostgreSqlTestDatabase.ExecuteAsync(runtimeConnection, $"SELECT operation_receipt_id FROM {view}", cancellationToken));
            Assert.Equal(PostgresErrorCodes.UndefinedColumn, hidden.SqlState);
        }

        await ApiHealthTests.AssertHealthAsync(client, "/health/ready", HttpStatusCode.OK, "Healthy");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(StaffAuthenticationMigration)]
    [InlineData(AuthorizationMigration)]
    [InlineData(MaterialCatalogueMigration)]
    [InlineData(StockKernelMigration)]
    [InlineData(OpeningMigration)]
    [InlineData(SupplierMigration)]
    [InlineData(StockReceiptMigration)]
    [InlineData(JobDraftMigration)]
    [InlineData(StockReservationsMigration)]
    [InlineData(StockIssuesMigration)]
    [InlineData(JobActivationMigration)]
    [InlineData(StockReturnsMigration)]
    [InlineData(JobClosureMigration)]
    public async Task IdempotentSqlAppliesTwiceAndEnforcesMappingConstraints(string? fromMigration)
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        if (fromMigration is not null)
        {
            await migrator.MigrateAsync(fromMigration, ct);
        }

        var sql = migrator.GenerateScript(fromMigration, options: MigrationsSqlGenerationOptions.Idempotent);
        await using var owner = new NpgsqlConnection(migration);
        await owner.OpenAsync(ct);
        await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
        await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(ct));
        await using var reader = new NpgsqlConnection(runtime);
        await reader.OpenAsync(ct);
        await AssertPermissionSeedsAsync(reader, ct);

        await RequireConstraintAsync(owner, ct, PostgresErrorCodes.UniqueViolation, """
            INSERT INTO identity.permissions SELECT * FROM identity.permissions WHERE key = 'materials.read'
            """);
        await RequireConstraintAsync(owner, ct, PostgresErrorCodes.UniqueViolation, """
            INSERT INTO identity.role_permissions SELECT * FROM identity.role_permissions LIMIT 1
            """);
        await RequireConstraintAsync(owner, ct, PostgresErrorCodes.ForeignKeyViolation, """
            INSERT INTO identity.role_permissions (role_id, permission_key) VALUES (gen_random_uuid(), 'materials.read')
            """);
        await RequireConstraintAsync(owner, ct, PostgresErrorCodes.ForeignKeyViolation, """
            INSERT INTO identity.role_permissions (role_id, permission_key)
            SELECT id, 'absent.permission' FROM identity.roles WHERE code = 'SYSTEM_ADMIN'
            """);
    }

    [Fact]
    public async Task UpgradePreservesLegacyCatalogueReceiptForReplayAndRecovery()
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        await context.GetService<IMigrator>().MigrateAsync(MaterialCatalogueMigration, ct);

        var key = Guid.NewGuid();
        const string path = "/api/v1/categories";
        var input = new { code = "synthetic-legacy-category", name = "Synthetic legacy category" };
        await using var host = new InventoryTestHost("Development", runtime);
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        using var original = await WriteAsync(staff, HttpMethod.Post, path, input, key);
        Assert.Equal(HttpStatusCode.Created, original.StatusCode);
        var body = await ReadJsonAsync(original);

        // Restore the exact IMS-011 receipt envelope on the disposable pre-upgrade schema.
        await using var owner = new NpgsqlConnection(migration);
        await owner.OpenAsync(ct);
        await PostgreSqlTestDatabase.ExecuteAsync(owner,
            "ALTER TABLE control.operation_receipts DISABLE TRIGGER protect_committed_operation_receipt", ct);
        try
        {
            await PostgreSqlTestDatabase.ExecuteAsync(owner,
                $"UPDATE control.operation_receipts SET result_metadata = result_metadata - 'resultReferences' WHERE client_operation_id = '{key}'", ct);
        }
        finally
        {
            await PostgreSqlTestDatabase.ExecuteAsync(owner,
                "ALTER TABLE control.operation_receipts ENABLE TRIGGER protect_committed_operation_receipt", ct);
        }

        await InventoryPersistence.ApplyMigrationsAsync(migration, ct);
        using var retry = await WriteAsync(staff, HttpMethod.Post, path, input, key);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal("true", Assert.Single(retry.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(original.Headers.Location, retry.Headers.Location);
        Assert.Equal(body.GetRawText(), (await ReadJsonAsync(retry)).GetRawText());

        using var recovery = await staff.Client.GetAsync($"/api/v1/operations/{key}", ct);
        Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
        var reference = Assert.Single((await ReadJsonAsync(recovery)).GetProperty("resultReferences").EnumerateArray());
        Assert.Equal("material_category", reference.GetProperty("type").GetString());
        Assert.Equal(Id(body), reference.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task UpgradeKeepsExistingStockKernelHistoryAndReceipt()
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        await context.GetService<IMigrator>().MigrateAsync(StockKernelMigration, ct);
        await using var host = new InventoryTestHost("Development", runtime, configureServices: services =>
            services.AddSingleton(new BusinessAction("LegacySyntheticStock", PermissionKeys.StockReceiptPost, "stock_posting",
                BusinessResponseScope.StandardMaterial)));
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await OpeningTestSupport.CreateItemAsync(staff);
        var key = Guid.NewGuid();
        await using var owner = new NpgsqlConnection(migration);
        await owner.OpenAsync(ct);

        // Only the disposable IMS-014 fixture has an initialized position without an opening-establishment row.
        await using (var seed = new NpgsqlCommand("""
            UPDATE ims.stock_positions SET opening_established = true WHERE material_id = $1
            """, owner))
        {
            seed.Parameters.AddWithValue(item.Material);
            Assert.Equal(1, await seed.ExecuteNonQueryAsync(ct));
        }
        await using (var transaction = await owner.BeginTransactionAsync(ct))
        {
            await using var seed = new NpgsqlCommand("""
                INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES (@key, @actor, @key, 'LegacySyntheticStock', repeat('a', 64), 1, transaction_timestamp());
                INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at, reason)
                VALUES (@key, @key, @actor, 'receipt', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date,
                    transaction_timestamp(), 'Synthetic prior history');
                INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta,
                    kind, position_physical_version)
                VALUES (@key, @key, 1, @material, @unit, 2.125, 'receipt', 1);
                UPDATE ims.stock_positions SET on_hand = 2.125, physical_version = 1, version = 1, updated_at = transaction_timestamp()
                WHERE material_id = @material;
                INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                VALUES (gen_random_uuid(), @actor, @key, 'business', 'LegacySyntheticStock', 'stock_posting',
                    CAST(@key AS text), transaction_timestamp());
                UPDATE control.operation_receipts
                SET result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', CAST(@key AS text)),
                    committed_at = transaction_timestamp()
                WHERE id = @key;
                """, owner, transaction);
            seed.Parameters.AddWithValue("key", key);
            seed.Parameters.AddWithValue("actor", staff.Staff.Id);
            seed.Parameters.AddWithValue("material", item.Material);
            seed.Parameters.AddWithValue("unit", item.Unit);
            Assert.Equal(6, await seed.ExecuteNonQueryAsync(ct));
            await transaction.CommitAsync(ct);
        }

        await InventoryPersistence.ApplyMigrationsAsync(migration, ct);
        await using var check = new NpgsqlCommand("""
            SELECT movement.quantity_delta FROM ims.stock_movements AS movement
            JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
            JOIN ims.stock_positions AS position ON position.material_id = movement.material_id
            JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
            WHERE movement.id = $1 AND movement.opening_line_id IS NULL AND posting.opening_batch_id IS NULL
                AND position.on_hand = movement.quantity_delta AND position.physical_version = 1 AND position.version = 1
                AND receipt.committed_at IS NOT NULL AND position.opening_established
                AND NOT EXISTS (SELECT 1 FROM ims.opening_establishments WHERE material_id = position.material_id)
            """, owner);
        check.Parameters.AddWithValue(key);
        Assert.Equal(2.125m, Assert.IsType<decimal>(await check.ExecuteScalarAsync(ct)));
        using var recovered = await staff.Client.GetAsync($"/api/v1/operations/{key}", ct);
        var response = await OpeningTestSupport.RequireJsonAsync(recovered, HttpStatusCode.OK);
        var reference = Assert.Single(response.GetProperty("resultReferences").EnumerateArray());
        Assert.Equal(key, reference.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task UpgradeFromPopulatedOpeningSchemaKeepsMaterialsEvidenceLedgerAndReplay()
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        await context.GetService<IMigrator>().MigrateAsync(OpeningMigration, ct);
        await using var host = new InventoryTestHost("Development", runtime, configureServices: services =>
            services.AddSingleton(new BusinessAction(SyntheticReceiptHistory.Action, PermissionKeys.StockReceiptPost, "stock_posting",
                BusinessResponseScope.StandardMaterial)));
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await OpeningTestSupport.CreateItemAsync(preparer);
        var batch = Id(await OpeningTestSupport.CreateDraftAsync(preparer,
            OpeningTestSupport.OpeningDraft(OpeningTestSupport.OpeningLine(item, "0"))));
        await OpeningTestSupport.SubmitAsync(preparer, batch);
        var approvalKey = Guid.NewGuid();
        using var approval = await OpeningTestSupport.ApproveAsync(approver, batch, approvalKey);
        var approved = await OpeningTestSupport.RequireJsonAsync(approval, HttpStatusCode.OK);
        Assert.Equal("posted", approved.GetProperty("batch").GetProperty("status").GetString());
        using var preUpgradeReplay = await OpeningTestSupport.ApproveAsync(approver, batch, approvalKey);
        Assert.Equal("true", Assert.Single(preUpgradeReplay.Headers.GetValues("Idempotency-Replayed")));
        var priorReplay = await OpeningTestSupport.RequireJsonAsync(preUpgradeReplay, HttpStatusCode.OK);
        var posting = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(runtime);
        await connection.OpenAsync(ct);
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            await SyntheticReceiptHistory.StageAsync(connection, transaction, posting, preparer.Staff.Id, item, ct: ct);
            await transaction.CommitAsync(ct);
        }

        await InventoryPersistence.ApplyMigrationsAsync(migration, ct);
        await using var history = new NpgsqlCommand("""
            SELECT material.id FROM ims.stock_postings AS posting
            JOIN ims.stock_movements AS movement ON movement.posting_id = posting.id
            JOIN ims.materials AS material ON material.id = movement.material_id
            JOIN ims.stock_positions AS position ON position.material_id = material.id
            JOIN ims.opening_establishments AS evidence ON evidence.material_id = material.id
            JOIN ims.opening_lines AS line ON line.id = evidence.opening_line_id
            JOIN ims.opening_batches AS batch ON batch.id = line.batch_id
            JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
            WHERE posting.id = @posting AND posting.supplier_id IS NULL AND movement.quantity_delta = 2.125
                AND position.opening_established AND position.version = 2 AND position.physical_version = 1
                AND position.on_hand = 2.125 AND batch.id = @batch AND batch.status = 'posted'
                AND line.quantity = 0 AND evidence.opening_movement_id IS NULL AND receipt.committed_at IS NOT NULL
            """, connection);
        history.Parameters.AddWithValue("posting", posting);
        history.Parameters.AddWithValue("batch", batch);
        Assert.Equal(item.Material, await history.ExecuteScalarAsync(ct));
        using var replay = await OpeningTestSupport.ApproveAsync(approver, batch, approvalKey);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(priorReplay.GetRawText(), (await OpeningTestSupport.RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        var recovered = await GetAsync(preparer, $"/api/v1/operations/{posting}");
        Assert.Equal(posting, Id(Assert.Single(recovered.GetProperty("resultReferences").EnumerateArray())));

        var supplier = await SupplierCatalogueTests.CreateAsync(preparer, SupplierCatalogueTests.Sample("Synthetic-upgrade"));
        Assert.Equal("0", supplier.GetProperty("version").GetString());
    }

    [Fact]
    public async Task ReceiptMigrationPreservesPopulatedSupplierBaselineAndAllowsNewReceipts()
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(SupplierMigration, ct);
        await using var host = new InventoryTestHost("Development", runtime, configureServices: services =>
            services.AddSingleton(new BusinessAction(SyntheticReceiptHistory.Action, PermissionKeys.StockReceiptPost,
                "stock_posting", BusinessResponseScope.StandardMaterial)));
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await OpeningTestSupport.CreateItemAsync(manager);
        var batch = await EstablishAsync(manager, approver, OpeningTestSupport.OpeningLine(item, "0"));
        var supplier = Id(await SupplierCatalogueTests.CreateAsync(manager, SupplierCatalogueTests.Sample("Synthetic-receipt-upgrade")));
        var unlinked = Guid.NewGuid();
        var linked = Guid.NewGuid();
        await using (var connection = new NpgsqlConnection(runtime))
        {
            await connection.OpenAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await SyntheticReceiptHistory.StageAsync(connection, transaction, unlinked, manager.Staff.Id, item, ct: ct);
            await transaction.CommitAsync(ct);
            await using var next = await connection.BeginTransactionAsync(ct);
            await SyntheticReceiptHistory.StageAsync(connection, next, linked, manager.Staff.Id, item, supplier, ct);
            await next.CommitAsync(ct);
        }
        var sql = migrator.GenerateScript(SupplierMigration, options: MigrationsSqlGenerationOptions.Idempotent);
        await using (var owner = new NpgsqlConnection(migration))
        {
            await owner.OpenAsync(ct);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
        }
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(ct));
        Assert.False(context.Database.HasPendingModelChanges());
        var older = await GetAsync(manager, $"{Postings}/{unlinked}");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, older.GetProperty("deliveryReference").ValueKind);
        var related = await GetAsync(manager, $"{Postings}/{linked}");
        Assert.Equal(supplier, related.GetProperty("supplierId").GetGuid());
        Assert.Equal("Synthetic delivery reference", related.GetProperty("deliveryReference").GetString());
        var recovered = await GetAsync(manager, $"/api/v1/operations/{linked}");
        Assert.Equal(linked, Id(Assert.Single(recovered.GetProperty("resultReferences").EnumerateArray())));
        Assert.Equal("posted", (await OpeningTestSupport.ReadBatchAsync(approver, batch)).GetProperty("status").GetString());
        var current = await PostResultAsync(manager, Delivery(item, "0.75") with { SupplierId = supplier, Notes = null });
        var balance = Assert.Single(current.GetProperty("balances").EnumerateArray());
        Assert.Equal(5m, Quantity(balance, "onHand"));
        Assert.Equal("3", balance.GetProperty("physicalVersion").GetString());
    }

    [Fact]
    public async Task JobMigrationPreservesPopulatedGateOneReceiptsAndAccess()
    {
        await using var database = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migration, runtime) = await PostgreSqlTestDatabase.StartAsync(database, ct);
        await using var context = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migration, options => options.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(StockReceiptMigration, ct);
        await using var host = new InventoryTestHost("Development", runtime, configureServices: services =>
            services.AddSingleton(new BusinessAction(SyntheticReceiptHistory.Action, PermissionKeys.StockReceiptPost,
                "stock_posting", BusinessResponseScope.StandardMaterial)));
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await OpeningTestSupport.CreateItemAsync(manager, precision: 3);
        var batch = await EstablishAsync(manager, approver, OpeningTestSupport.OpeningLine(material, "0"));
        var supplier = Id(await SupplierCatalogueTests.CreateAsync(manager, SupplierCatalogueTests.Sample("Synthetic-ims019-upgrade")));
        var key = Guid.NewGuid();
        await using (var preConn = new NpgsqlConnection(runtime))
        {
            await preConn.OpenAsync(ct);
            await using var preTx = await preConn.BeginTransactionAsync(ct);
            await SyntheticReceiptHistory.StageAsync(preConn, preTx, key, manager.Staff.Id, material, supplier, ct);
            await preTx.CommitAsync(ct);
        }

        var sql = migrator.GenerateScript(StockReceiptMigration, options: MigrationsSqlGenerationOptions.Idempotent);
        await using (var owner = new NpgsqlConnection(migration))
        {
            await owner.OpenAsync(ct);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
            await PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct);
        }
        Assert.Empty(await context.Database.GetPendingMigrationsAsync(ct));
        Assert.False(context.Database.HasPendingModelChanges());

        var preserved = await GetAsync(manager, $"{Postings}/{key}");
        Assert.Equal(supplier, preserved.GetProperty("supplierId").GetGuid());
        Assert.Equal("Synthetic delivery reference", preserved.GetProperty("deliveryReference").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, preserved.GetProperty("issueReference").ValueKind);
        var recovered = await GetAsync(manager, $"/api/v1/operations/{key}");
        Assert.Equal(key, Id(Assert.Single(recovered.GetProperty("resultReferences").EnumerateArray())));
        Assert.Equal("posted", (await OpeningTestSupport.ReadBatchAsync(approver, batch)).GetProperty("status").GetString());
        Assert.Equal(supplier, Id(await GetAsync(manager, $"/api/v1/suppliers/{supplier}")));
        Assert.Equal(material.Material, Id(await GetAsync(manager, $"/api/v1/materials/{material.Material}")));
        await using var app = new NpgsqlConnection(runtime);
        await app.OpenAsync(ct);
        // Reserved and activation lifecycle columns allow UPDATE only when backed by matching committed operations.
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.CheckViolation, "UPDATE ims.stock_positions SET reserved = 1");
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.InsufficientPrivilege, "UPDATE ims.reservation_events SET quantity = 1");
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.InsufficientPrivilege, "UPDATE ims.jobs SET external_reference = 'hack'");
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.InsufficientPrivilege, "UPDATE ims.stock_postings SET issue_reference = 'hack'");
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.InsufficientPrivilege, "UPDATE ims.stock_movements SET issue_source = 'reserved'");
        var next = await PostResultAsync(manager, Delivery(material, "0.750"));
        Assert.Equal(2.875m, Quantity(Assert.Single(next.GetProperty("balances").EnumerateArray()), "onHand"));
        await JobDraftTestSupport.CreateDraftAsync(manager,
            JobDraftTestSupport.NewDraft(new JobDraftTestSupport.DraftLine(material.Material, "1.000")));
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.CheckViolation, "UPDATE ims.jobs SET status = 'active'");
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.CheckViolation, "UPDATE ims.jobs SET status = 'completed'");
        await RequireConstraintAsync(app, ct, PostgresErrorCodes.CheckViolation, "UPDATE ims.jobs SET status = 'cancelled'");
    }

    private static async Task RequireConstraintAsync(NpgsqlConnection owner, CancellationToken ct, string sqlState, string sql)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() => PostgreSqlTestDatabase.ExecuteAsync(owner, sql, ct));
        Assert.Equal(sqlState, exception.SqlState);
    }

    private static async Task AssertPermissionSeedsAsync(NpgsqlConnection runtime, CancellationToken ct)
    {
        var actualCatalogue = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand("SELECT key, description FROM identity.permissions", runtime))
        await using (var rows = await command.ExecuteReaderAsync(ct))
        {
            while (await rows.ReadAsync(ct))
            {
                actualCatalogue.Add(rows.GetString(0), rows.GetString(1));
            }
        }

        var expected = PermissionCatalogue.Definitions;
        Assert.Equal(expected.Select(definition => (definition.Key, definition.Description)).Order(),
            actualCatalogue.Select(entry => (entry.Key, entry.Value)).Order());

        var actualMappings = new List<(string, string)>();
        await using (var command = new NpgsqlCommand("""
            SELECT mapping.permission_key, role.code
            FROM identity.role_permissions mapping JOIN identity.roles role ON role.id = mapping.role_id
            """, runtime))
        await using (var rows = await command.ExecuteReaderAsync(ct))
        {
            while (await rows.ReadAsync(ct))
            {
                actualMappings.Add((rows.GetString(0), rows.GetString(1)));
            }
        }

        Assert.Equal(expected.SelectMany(definition => definition.RoleCodes.Select(role => (definition.Key, role))).Order(),
            actualMappings.Order());
    }
}
