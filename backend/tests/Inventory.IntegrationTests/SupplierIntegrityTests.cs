using System.Net;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.SupplierCatalogueTests;

namespace Inventory.IntegrationTests;

public sealed class SupplierIntegrityTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task CompetingActorsCannotCreateOrUpdateToTheSameNormalizedReference()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var input = Sample(Guid.NewGuid().ToString("N"));
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var creates = await Task.WhenAll(WriteAsync(manager, HttpMethod.Post, Suppliers, input, firstKey),
            WriteAsync(approver, HttpMethod.Post, Suppliers, input with { Code = input.Code.ToUpperInvariant() }, secondKey));
        using var created = Assert.Single(creates, reply => reply.StatusCode == HttpStatusCode.Created);
        using var duplicate = Assert.Single(creates, reply => reply.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "catalogue.duplicateCode");
        await AssertNoReceiptAsync(database, creates[0] == duplicate ? firstKey : secondKey);
        var first = Id(await ReadJsonAsync(created));
        var second = Id(await CreateAsync(approver, input with { Code = Guid.NewGuid().ToString("N") }));

        var changed = input with { Code = Guid.NewGuid().ToString("N"), ExpectedVersion = "0" };
        var updates = await Task.WhenAll(
            WriteAsync(manager, HttpMethod.Put, $"{Suppliers}/{first}", changed),
            WriteAsync(approver, HttpMethod.Put, $"{Suppliers}/{second}", changed with { Code = changed.Code.ToUpperInvariant() }));
        using var accepted = Assert.Single(updates, reply => reply.StatusCode == HttpStatusCode.OK);
        using var conflicting = Assert.Single(updates, reply => reply.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(conflicting, HttpStatusCode.Conflict, "catalogue.duplicateCode");
        var winner = Id(await ReadJsonAsync(accepted));
        var loser = winner == first ? second : first;
        Assert.Equal("0", (await GetAsync(manager, $"{Suppliers}/{loser}")).GetProperty("version").GetString());
        Assert.Equal(2L, await BusinessEventsAsync(winner));
        Assert.Equal(1L, await BusinessEventsAsync(loser));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSupplierWritesSerializeOnTheCurrentRevision(bool archive)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var input = Sample(Guid.NewGuid().ToString("N"));
        var id = Id(await CreateAsync(manager, input));
        var path = $"{Suppliers}/{id}";
        await using var held = await HoldSupplierAsync(id);
        var edit = WriteAsync(manager, HttpMethod.Put, path, input with { Name = "First edit", ExpectedVersion = "0" });
        var decision = archive
            ? WriteAsync(approver, HttpMethod.Post, path + "/archive", ArchiveAt("0"))
            : WriteAsync(approver, HttpMethod.Put, path, input with { Name = "Second edit", ExpectedVersion = "0" });
        try
        {
            await WaitForBlockersAsync(held.Pid, 2);
        }
        finally
        {
            await held.ReleaseAsync();
        }

        var results = await Task.WhenAll(edit, decision);
        using var accepted = Assert.Single(results, reply => reply.StatusCode == HttpStatusCode.OK);
        using var stale = Assert.Single(results, reply => reply.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "resource.staleVersion");
        Assert.Equal("1", (await GetAsync(manager, path)).GetProperty("version").GetString());
        Assert.Equal(2L, await BusinessEventsAsync(id));
    }

    [Fact]
    public async Task ConcurrentIdenticalOperationsCommitOnlyOneSupplierAndBusinessEvent()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var sameActor = await SignInAsync(host, StaffRoles.FactoryManager, manager.Staff);
        var input = Sample(Guid.NewGuid().ToString("N"));
        var key = Guid.NewGuid();
        await using var held = await HoldAccountAsync(manager.Staff.Id);
        var first = WriteAsync(manager, HttpMethod.Post, Suppliers, input, key);
        var second = WriteAsync(sameActor, HttpMethod.Post, Suppliers, input, key);
        try
        {
            await WaitForBlockersAsync(held.Pid, 2);
        }
        finally
        {
            await held.ReleaseAsync();
        }

        var results = await Task.WhenAll(first, second);
        using var original = Assert.Single(results, reply => !reply.Headers.Contains(IdempotentOperationContract.ReplayHeader));
        using var replay = Assert.Single(results, reply => reply.Headers.Contains(IdempotentOperationContract.ReplayHeader));
        var body = await RequireJsonAsync(original, HttpStatusCode.Created);
        Assert.Equal(body.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.Created)).GetRawText());
        Assert.Equal(original.Headers.Location, replay.Headers.Location);
        Assert.Equal(1L, await BusinessEventsAsync(Id(body)));
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM control.operation_receipts WHERE client_operation_id = $1 AND committed_at IS NOT NULL", key));
    }

    [Fact]
    public async Task MutationRevalidatesContactScopeWhileWaitingOnTheActorLock()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var key = Guid.NewGuid();
        await using var held = await HoldAccountAsync(manager.Staff.Id);
        var mutation = WriteAsync(manager, HttpMethod.Post, Suppliers, Sample(key.ToString("D")), key);
        try
        {
            try
            {
                await WaitForBlockersAsync(held.Pid, 1);
                await RemoveManagerUpdateGrantAsync(database);
            }
            finally
            {
                await held.ReleaseAsync();
            }

            using var response = await mutation;
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertNoCreateEffectsAsync(key);
        }
        finally
        {
            await RestoreManagerUpdateGrantAsync(database);
        }
    }

    [Theory]
    [InlineData("ims.suppliers", "reference <> '{0}'")]
    [InlineData("control.audit_events", "action <> 'CreateSupplier'")]
    [InlineData("control.operation_receipts", "action <> 'CreateSupplier' OR committed_at IS NULL")]
    public async Task PersistenceFailureRollsBackSupplierAuditAndReceiptTogether(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var key = Guid.NewGuid();
        var input = Sample(key.ToString("D"));
        var check = condition.Replace("{0}", input.Code, StringComparison.Ordinal);
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_supplier_failure CHECK ({check}) NOT VALID");
        try
        {
            using var failed = await WriteAsync(manager, HttpMethod.Post, Suppliers, input, key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, ApiErrorCodes.Unexpected);
            await AssertNoCreateEffectsAsync(key);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_supplier_failure");
        }
        var created = await CreateAsync(manager, input, key);
        Assert.Equal(1L, await BusinessEventsAsync(Id(created)));
    }

    [Fact]
    public async Task DatabaseRejectsDuplicateReferencesUnversionedEditsAndArchivedChanges()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var id = Id(await CreateAsync(manager, Sample(Guid.NewGuid().ToString("N"))));
        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync();
        await using var duplicate = new NpgsqlCommand("""
            INSERT INTO ims.suppliers (id, reference, reference_key, name, is_active, version, created_by, created_at, updated_by, updated_at)
            SELECT gen_random_uuid(), reference, reference_key, name, true, 0, created_by, created_at, updated_by, updated_at
            FROM ims.suppliers WHERE id = $1
            """, connection);
        duplicate.Parameters.AddWithValue(id);
        var failure = await Assert.ThrowsAsync<PostgresException>(() => duplicate.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, failure.SqlState);
        Assert.Equal("ux_suppliers_reference_key", failure.ConstraintName);
        await AssertSqlErrorAsync(connection, id, "UPDATE ims.suppliers SET name = 'Unversioned edit' WHERE id = $1",
            PostgresErrorCodes.CheckViolation);

        await WriteJsonAsync(manager, HttpMethod.Post, $"{Suppliers}/{id}/archive", ArchiveAt("0"), HttpStatusCode.OK);
        await AssertSqlErrorAsync(connection, id, "UPDATE ims.suppliers SET is_active = true, version = version + 1 WHERE id = $1",
            PostgresErrorCodes.CheckViolation);
        await AssertSqlErrorAsync(connection, id, "UPDATE ims.suppliers SET reference_key = 'RELEASE-ARCHIVED', version = version + 1 WHERE id = $1",
            PostgresErrorCodes.CheckViolation);
        await AssertSqlErrorAsync(connection, id, "DELETE FROM ims.suppliers WHERE id = $1", PostgresErrorCodes.InsufficientPrivilege);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupplierWritesWaitForAReceiptReferenceAndPreserveCommittedHistory(bool archive)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var input = Sample(Guid.NewGuid().ToString("N"));
        var id = Id(await CreateAsync(manager, input));
        var item = await OpenAtZeroAsync(manager, approver);
        var posting = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await SyntheticReceiptHistory.StageAsync(connection, transaction, posting, manager.Staff.Id, item, id);
        var path = $"{Suppliers}/{id}";
        var mutation = archive
            ? WriteAsync(approver, HttpMethod.Post, path + "/archive", ArchiveAt("0"))
            : WriteAsync(approver, HttpMethod.Put, path, input with { Email = "renamed@example.test", ExpectedVersion = "0" });
        try
        {
            await WaitForBlockersAsync(connection.ProcessID, 1);
        }
        finally
        {
            await transaction.CommitAsync();
        }
        using var reply = await mutation;
        var updated = await RequireJsonAsync(reply, HttpStatusCode.OK);
        if (!archive)
        {
            Assert.Equal("renamed@example.test", updated.GetProperty("email").GetString());
            updated = await WriteJsonAsync(approver, HttpMethod.Post, path + "/archive", ArchiveAt("1"), HttpStatusCode.OK);
        }
        Assert.False(updated.GetProperty("active").GetBoolean());
        Assert.Equal(id, await database.ReadScalarAsMigratorAsync<Guid>("""
            SELECT posting.supplier_id FROM ims.stock_postings AS posting
            JOIN ims.stock_movements AS movement ON movement.posting_id = posting.id
            JOIN ims.suppliers AS supplier ON supplier.id = posting.supplier_id
            WHERE posting.id = $1 AND movement.quantity_delta = 2.125 AND posting.delivery_reference = 'Synthetic delivery reference'
                AND NOT supplier.is_active
            """, posting));
        var restricted = await Assert.ThrowsAsync<PostgresException>(() =>
            database.ExecuteAsMigratorAsync($"DELETE FROM ims.suppliers WHERE id = '{id:D}'"));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, restricted.SqlState);
        Assert.Equal("fk_stock_postings_supplier", restricted.ConstraintName);
    }

    [Fact]
    public async Task WaitingReceiptRechecksArchiveAndCannotReferenceMissingSuppliers()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var id = Id(await CreateAsync(approver, Sample(Guid.NewGuid().ToString("N"))));
        var item = await OpenAtZeroAsync(manager, approver);
        await using var archive = new NpgsqlConnection(database.Runtime);
        await archive.OpenAsync();
        await using var archiveTransaction = await archive.BeginTransactionAsync();
        await using var update = new NpgsqlCommand("""
            UPDATE ims.suppliers SET is_active = false, version = version + 1, updated_at = transaction_timestamp()
            WHERE id = $1
            """, archive, archiveTransaction);
        update.Parameters.AddWithValue(id);
        Assert.Equal(1, await update.ExecuteNonQueryAsync());

        var posting = Guid.NewGuid();
        await using var receipts = new NpgsqlConnection(database.Runtime);
        await receipts.OpenAsync();
        await using (var transaction = await receipts.BeginTransactionAsync())
        {
            var waiting = SyntheticReceiptHistory.StageAsync(receipts, transaction, posting, manager.Staff.Id, item, id);
            try
            {
                await WaitForBlockersAsync(archive.ProcessID, 1);
            }
            finally
            {
                await archiveTransaction.CommitAsync();
            }
            var inactive = await Assert.ThrowsAsync<PostgresException>(() => waiting);
            Assert.Equal(PostgresErrorCodes.CheckViolation, inactive.SqlState);
            Assert.Equal("A new receipt requires an active supplier", inactive.MessageText);
        }
        await AssertNoReceiptAsync(database, posting);
        await using var missingTransaction = await receipts.BeginTransactionAsync();
        var missing = await Assert.ThrowsAsync<PostgresException>(() =>
            SyntheticReceiptHistory.StageAsync(receipts, missingTransaction, Guid.NewGuid(), manager.Staff.Id, item, Guid.NewGuid()));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missing.SqlState);
        Assert.Equal("fk_stock_postings_supplier", missing.ConstraintName);
    }

    private static async Task<Item> OpenAtZeroAsync(SignedIn manager, SignedIn approver)
    {
        var item = await CreateItemAsync(manager);
        var batch = Id(await CreateDraftAsync(manager, OpeningDraft(OpeningLine(item, "0"))));
        await SubmitAsync(manager, batch);
        using var reply = await ApproveAsync(approver, batch);
        await RequireJsonAsync(reply, HttpStatusCode.OK);
        return item;
    }

    private async Task AssertNoCreateEffectsAsync(Guid key)
    {
        await AssertNoReceiptAsync(database, key);
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.suppliers WHERE reference = $1::text", key));
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM control.audit_events WHERE scope = 'business' AND after_data->>'code' = $1::text", key));
    }

    private Task<long> BusinessEventsAsync(Guid id) => database.ReadScalarAsMigratorAsync<long>(
        "SELECT count(*) FROM control.audit_events WHERE scope = 'business' AND target_type = 'supplier' AND target_id = $1::text", id);

    private Task<HeldRow> HoldSupplierAsync(Guid id) =>
        HoldAsync(id, "SELECT id FROM ims.suppliers WHERE id = $1 FOR NO KEY UPDATE");

    private Task<HeldRow> HoldAccountAsync(Guid id) =>
        HoldAsync(id, "SELECT id FROM identity.users WHERE id = $1 FOR NO KEY UPDATE");

    private async Task<HeldRow> HoldAsync(Guid id, string statement)
    {
        var connection = new NpgsqlConnection(database.Runtime);
        try
        {
            await connection.OpenAsync();
            var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(statement, connection, transaction);
            command.Parameters.AddWithValue(id);
            Assert.Equal(id, await command.ExecuteScalarAsync());
            return new HeldRow(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task WaitForBlockersAsync(int blocker, long minimum)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync(timeout.Token);
        await using var query = new NpgsqlCommand("""
            WITH RECURSIVE waits(pid) AS (
                SELECT $1::integer
                UNION
                SELECT activity.pid FROM waits
                JOIN pg_catalog.pg_stat_activity AS activity ON waits.pid = ANY(pg_catalog.pg_blocking_pids(activity.pid))
                WHERE activity.datname = current_database()
            )
            SELECT count(*) - 1 FROM waits
            """, connection);
        query.Parameters.AddWithValue(blocker);
        while ((long)(await query.ExecuteScalarAsync(timeout.Token))! < minimum)
            await Task.Delay(25, timeout.Token);
    }

    private static async Task AssertSqlErrorAsync(NpgsqlConnection connection, Guid supplier, string sql, string expected)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(supplier);
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(expected, error.SqlState);
    }

    private sealed class HeldRow(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public int Pid => connection.ProcessID;
        public Task ReleaseAsync() => transaction.CommitAsync();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
