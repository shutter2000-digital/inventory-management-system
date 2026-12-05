using System.Net;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.SupplierCatalogueTests;

namespace Inventory.IntegrationTests;

public sealed class StockReceiptConcurrencyTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task SerializesReceiptsInOppositeLineOrdersWithOneRevisionPerMaterial()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var a = await CreateItemAsync(manager);
        var b = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(a, "0"), OpeningLine(b, "0"));
        var earlier = new[] { a.Material, b.Material }.Order().First();
        var key = Guid.NewGuid();
        var otherKey = Guid.NewGuid();
        var input = Delivery(a) with { Lines = [new(a.Material, "1"), new(b.Material, "2"), new(a.Material, "0.125")] };
        var reversed = Delivery(b) with { Lines = [new(b.Material, "2.25"), new(a.Material, "1")] };
        await using var held = await HoldAsync("ims.stock_positions", "material_id", earlier);
        var first = PostAsync(manager, input, key);
        Task<HttpResponseMessage>? second = null;
        try
        {
            await WaitForBlockersAsync(held.Pid, 1);
            second = PostAsync(approver, reversed, otherKey);
            await WaitForBlockersAsync(held.Pid, 2);
        }
        finally
        {
            await held.ReleaseAsync();
        }
        using var firstReply = await first;
        using var secondReply = await second!;
        await RequireJsonAsync(firstReply, HttpStatusCode.Created);
        await RequireJsonAsync(secondReply, HttpStatusCode.Created);
        await AssertCommittedAsync(database, key, 3);
        await AssertCommittedAsync(database, otherKey, 2);
        await AssertPositionAsync(database, a, 2.125m, opened: true, physical: 2, version: 3);
        await AssertPositionAsync(database, b, 4.25m, opened: true, physical: 2, version: 3);
        var history = await GetAsync(manager, $"{Movements}?materialId={a.Material}&direction=asc");
        var revisions = Items(history).Select(line => line.GetProperty("physicalVersion").GetString()).ToArray();
        Assert.Equal(new[] { "1", "1", "2" }, revisions.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSameActorClaimsReplayTheSameReceiptOrRejectChangedPayload(bool conflict)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var sameActor = await SignInAsync(host, StaffRoles.FactoryManager, manager.Staff);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(item, "0"));
        var key = Guid.NewGuid();
        var input = Delivery(item);
        await using var held = await HoldAsync("identity.users", "id", manager.Staff.Id);
        var first = PostAsync(manager, input, key);
        Task<HttpResponseMessage>? second = null;
        try
        {
            await WaitForBlockersAsync(held.Pid, 1);
            second = PostAsync(sameActor, conflict ? input with { DeliveryReference = "Different document" } : input, key);
            await WaitForBlockersAsync(held.Pid, 2);
        }
        finally
        {
            await held.ReleaseAsync();
        }
        using var original = await first;
        using var next = await second!;
        var receipt = await RequireJsonAsync(original, HttpStatusCode.Created);
        if (conflict)
            await AssertProblemAsync(next, HttpStatusCode.Conflict, "operation.keyConflict");
        else
        {
            Assert.Equal("true", Assert.Single(next.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(receipt.GetRawText(), (await RequireJsonAsync(next, HttpStatusCode.Created)).GetRawText());
        }
        await AssertCommittedAsync(database, key, 1);
        await AssertPositionAsync(database, item, 1, opened: true, physical: 1, version: 2);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ReceiptAndArchiveSerializeInBothOrders(bool useSupplier, bool archiveFirst)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(item, "0"));
        var supplier = useSupplier ? Id(await CreateAsync(manager, Sample(Guid.NewGuid().ToString("N")))) : (Guid?)null;
        var input = Delivery(item) with { SupplierId = supplier };
        var key = Guid.NewGuid();
        await using var held = useSupplier
            ? await HoldAsync("ims.suppliers", "id", supplier!.Value)
            : await HoldAsync("ims.stock_positions", "material_id", item.Material);
        var first = archiveFirst ? Archive() : PostAsync(manager, input, key);
        Task<HttpResponseMessage>? second = null;
        try
        {
            await WaitForBlockersAsync(held.Pid, 1);
            second = archiveFirst ? PostAsync(manager, input, key) : Archive();
            await WaitForBlockersAsync(held.Pid, 2);
        }
        finally
        {
            await held.ReleaseAsync();
        }

        using var post = await (archiveFirst ? second! : first);
        using var archive = await (archiveFirst ? first : second!);
        if (archiveFirst)
        {
            await RequireJsonAsync(archive, HttpStatusCode.OK);
            await AssertProblemAsync(post, HttpStatusCode.Conflict, useSupplier ? "catalogue.inactive" : "stock.materialInactive");
            await AssertNoReceiptAsync(database, key);
            await AssertPositionAsync(database, item, opened: true, version: 1);
        }
        else
        {
            var receipt = await RequireJsonAsync(post, HttpStatusCode.Created);
            if (useSupplier)
            {
                await RequireJsonAsync(archive, HttpStatusCode.OK);
                var history = await GetAsync(approver, $"{Postings}/{PostingId(receipt)}");
                Assert.Equal(supplier, history.GetProperty("supplierId").GetGuid());
            }
            else
                await AssertProblemAsync(archive, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
            await AssertCommittedAsync(database, key, 1);
            await AssertPositionAsync(database, item, 1, opened: true, physical: 1, version: 2);
        }
        Task<HttpResponseMessage> Archive() => WriteAsync(approver, HttpMethod.Post,
            useSupplier ? $"{Suppliers}/{supplier}/archive" : $"/api/v1/materials/{item.Material}/archive", ArchiveAt("0"));
    }

    [Fact]
    public async Task PermissionLossWhileWaitingForTheAccountLockPreventsAnyBusinessEffects()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(item, "0"));
        var key = Guid.NewGuid();
        await using var held = await HoldAsync("identity.users", "id", manager.Staff.Id);
        var post = PostAsync(manager, Delivery(item), key);
        try
        {
            await WaitForBlockersAsync(held.Pid, 1);
            await database.ExecuteAsMigratorAsync("""
                DELETE FROM identity.role_permissions WHERE permission_key = 'stock.movements.read'
                    AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
                """);
        }
        finally
        {
            await held.ReleaseAsync();
        }
        try
        {
            using var denied = await post;
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertNoReceiptAsync(database, key);
            await AssertPositionAsync(database, item, opened: true, version: 1);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'stock.movements.read' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    [Theory]
    [InlineData("control.operation_receipts", "action <> 'PostStockReceipt' OR committed_at IS NOT NULL")]
    [InlineData("ims.stock_postings", "kind <> 'receipt'")]
    [InlineData("ims.stock_movements", "kind <> 'receipt'")]
    [InlineData("ims.stock_positions", "on_hand = 0")]
    [InlineData("control.audit_events", "action <> 'PostStockReceipt'")]
    [InlineData("control.operation_receipts", "action <> 'PostStockReceipt' OR committed_at IS NULL")]
    public async Task EachPersistenceFailureRollsBackAndAllowsTheOriginalOperationKey(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var a = await CreateItemAsync(manager);
        var b = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(a, "0"), OpeningLine(b, "0"));
        var input = Delivery(a) with { Lines = [new(a.Material, "1"), new(b.Material, "2")] };
        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_receipt_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var failed = await PostAsync(manager, input, key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            await AssertPositionAsync(database, a, opened: true, version: 1);
            await AssertPositionAsync(database, b, opened: true, version: 1);
            Assert.Empty(Items(await GetAsync(manager, $"{Movements}?materialId={a.Material}")));
            Assert.Empty(Items(await GetAsync(manager, $"{Movements}?materialId={b.Material}")));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_receipt_failure");
        }

        await PostResultAsync(manager, input, key);
        await AssertCommittedAsync(database, key, 2);
    }

    private async Task<HeldRow> HoldAsync(string table, string column, Guid id)
    {
        var connection = new NpgsqlConnection(database.Runtime);
        try
        {
            await connection.OpenAsync();
            var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand($"SELECT {column} FROM {table} WHERE {column} = $1 FOR NO KEY UPDATE",
                connection, transaction);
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

    private sealed class HeldRow(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        internal int Pid => connection.ProcessID;
        internal Task ReleaseAsync() => transaction.CommitAsync();

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
