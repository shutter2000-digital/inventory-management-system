using System.Net;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Opening;
using Inventory.Domain.Opening;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

public sealed class OpeningConcurrencyTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameBatchApprovalSerializesAcrossDatabaseConnections(bool repeatKey)
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var a = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover, repeatKey ? a.Staff : null);
        var item = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "4.125"))));
        await SubmitAsync(preparer, id);
        var key = Guid.NewGuid();
        var secondKey = repeatKey ? key : Guid.NewGuid();
        await using var blocker = await HoldAsync(item);
        var first = ApproveAsync(a, id, key);
        Task<HttpResponseMessage>? second = null;
        try
        {
            await WaitForBlockersAsync(blocker.Pid, 1);
            second = ApproveAsync(b, id, secondKey);
            await WaitForBlockersAsync(blocker.Pid, 2);
        }
        finally
        {
            await blocker.ReleaseAsync();
        }

        using var accepted = await first;
        using var other = await second!;
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        if (repeatKey)
        {
            Assert.True(other.Headers.Contains(IdempotentOperationContract.ReplayHeader));
            // A caller that discarded the first reply can recover its exact committed result.
            var replay = await RequireJsonAsync(other, HttpStatusCode.OK);
            Assert.Equal(id, Id(replay.GetProperty("batch")));
            using var recovery = await b.Client.GetAsync(Operations + key);
            Assert.Equal(HttpStatusCode.OK, recovery.StatusCode);
            Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM control.operation_receipts WHERE client_operation_id = $1", key));
        }
        else
        {
            await AssertProblemAsync(other, HttpStatusCode.Conflict, "resource.staleVersion");
            await AssertNoReceiptAsync(database, secondKey);
        }
        await AssertEvidenceAsync(database, id, 1, 1, 1);
        await AssertPositionAsync(database, item, 4.125m, opened: true, physical: 1, version: 1);
    }

    [Fact]
    public async Task OverlappingBatchesLeaveEveryLosingMaterialPending()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var a = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var shared = await CreateItemAsync(preparer);
        var firstOnly = await CreateItemAsync(preparer);
        var secondOnly = await CreateItemAsync(preparer);
        var one = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(shared, "2"), OpeningLine(firstOnly, "0"))));
        var two = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(secondOnly, "6"), OpeningLine(shared, "9"))));
        await SubmitAsync(preparer, one);
        await SubmitAsync(preparer, two);

        await using var blocker = await HoldAsync(shared);
        var first = ApproveAsync(a, one);
        Task<HttpResponseMessage>? second = null;
        var otherKey = Guid.NewGuid();
        try
        {
            await WaitForBlockersAsync(blocker.Pid, 1);
            second = ApproveAsync(b, two, otherKey);
            await WaitForBlockersAsync(blocker.Pid, 2);
        }
        finally
        {
            await blocker.ReleaseAsync();
        }

        using var posted = await first;
        using var denied = await second!;
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        await AssertProblemAsync(denied, HttpStatusCode.Conflict, "opening.alreadyEstablished");
        await AssertNoReceiptAsync(database, otherKey);
        await AssertPositionAsync(database, shared, 2m, opened: true, physical: 1, version: 1);
        await AssertPositionAsync(database, firstOnly, opened: true, version: 1);
        await AssertPositionAsync(database, secondOnly);
        await AssertEvidenceAsync(database, one, 2, 1, 1);
        await AssertEvidenceAsync(database, two, 0, 0, 0);
        Assert.Equal("pending", (await ReadBatchAsync(preparer, two)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ApprovalAndRejectionCannotBothDecideTheVersion()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var a = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "3"))));
        await SubmitAsync(preparer, id);
        var approvalKey = Guid.NewGuid();

        await using var blocker = await HoldAsync(item);
        var rejection = CommandAsync(a, id, "reject", new { expectedVersion = "1", reason = "Synthetic disputed count" });
        Task<HttpResponseMessage>? approval = null;
        try
        {
            await WaitForBlockersAsync(blocker.Pid, 1);
            approval = ApproveAsync(b, id, approvalKey);
            await WaitForBlockersAsync(blocker.Pid, 2);
        }
        finally
        {
            await blocker.ReleaseAsync();
        }

        using var rejected = await rejection;
        using var refused = await approval!;
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "resource.staleVersion");
        await AssertNoReceiptAsync(database, approvalKey);
        await AssertPositionAsync(database, item);
        await AssertEvidenceAsync(database, id, 0, 0, 0);
    }

    [Fact]
    public async Task CatalogueArchiveCannotPassAnUnresolvedOpeningWhileApprovalWaitsForStock()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "0"))));
        await SubmitAsync(preparer, id);

        await using var blocker = await HoldAsync(item);
        var archive = WriteAsync(preparer, HttpMethod.Post, $"/api/v1/materials/{item.Material}/archive",
            new { expectedVersion = "0", reason = "Synthetic simultaneous archive" });
        Task<HttpResponseMessage>? approval = null;
        try
        {
            await WaitForBlockersAsync(blocker.Pid, 1);
            approval = ApproveAsync(approver, id);
            await WaitForBlockersAsync(blocker.Pid, 2);
        }
        finally
        {
            await blocker.ReleaseAsync();
        }
        using var denied = await archive;
        using var posted = await approval!;
        await AssertProblemAsync(denied, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        await AssertPositionAsync(database, item, opened: true, version: 1);
        await AssertEvidenceAsync(database, id, 1, 0, 0);
    }

    [Fact]
    public async Task ConcurrentDraftReplacementAndSubmissionUseTheSameRevisionBoundary()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var otherSession = await SignInAsync(host, StaffRoles.FactoryManager, preparer.Staff);
        var old = await CreateItemAsync(preparer);
        var next = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(old, "4"))));

        await using var blocker = await HoldAsync(old);
        var edit = ReplaceAsync(preparer, id, next);
        Task<HttpResponseMessage>? submit = null;
        try
        {
            await WaitForBlockersAsync(blocker.Pid, 1);
            submit = CommandAsync(otherSession, id, "submit", new { expectedVersion = "0" });
            await WaitForBlockersAsync(blocker.Pid, 2);
        }
        finally
        {
            await blocker.ReleaseAsync();
        }
        using var changed = await edit;
        using var denied = await submit!;
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await AssertProblemAsync(denied, HttpStatusCode.Conflict, "resource.staleVersion");
        var batch = await ReadBatchAsync(preparer, id);
        Assert.Equal("draft", batch.GetProperty("status").GetString());
        Assert.Equal(next.Material, batch.GetProperty("lines")[0].GetProperty("materialId").GetGuid());
        await AssertPositionAsync(database, old);
        await AssertPositionAsync(database, next);
    }

    [Fact]
    public async Task ApprovalRecomputesWhenTheAffectedMaterialSetChangesAfterDiscovery()
    {
        var pause = new DiscoveryPause();
        await using var host = database.CreateHost(configureServices: services =>
        {
            var original = services.Single(service => service.ServiceType == typeof(IOpeningStore));
            services.Remove(original);
            services.AddScoped<IOpeningStore>(provider => new PausingOpeningStore(
                (IOpeningStore)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), pause));
        });
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var previous = await CreateItemAsync(preparer);
        var next = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(previous, "4"))));
        pause.BatchId = id;
        var approval = ApproveAsync(approver, id, revision: "2");
        try
        {
            await pause.Discovered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            using var changed = await ReplaceAsync(preparer, id, next);
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            await SubmitAsync(preparer, id, "1");
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        using var posted = await approval;
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        Assert.Equal(4, pause.Reads);
        await AssertPositionAsync(database, previous);
        await AssertPositionAsync(database, next, 8m, opened: true, physical: 1, version: 1);
        await AssertEvidenceAsync(database, id, 1, 1, 1);
    }

    [Fact]
    public async Task InFlightApprovalRechecksTheCurrentGrantBeforeAnyClaimOrStockChange()
    {
        var pause = new AuthorizationPause();
        await using var host = database.CreateHost(configureServices: services =>
        {
            var original = services.Single(service => service.ServiceType == typeof(IStaffActorContext));
            services.Remove(original);
            services.AddScoped<IStaffActorContext>(provider => new PausingActorContext(
                (IStaffActorContext)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), pause));
        });
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "7"))));
        await SubmitAsync(preparer, id);
        pause.Actor = approver.Staff.Id;
        var key = Guid.NewGuid();
        var approval = ApproveAsync(approver, id, key);
        try
        {
            await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await ChangeStaffAsync(host, approver.Staff, async (users, user) =>
            {
                Assert.True((await users.RemoveFromRoleAsync(user, StaffRoles.ManagementApprover)).Succeeded);
                Assert.True((await users.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded);
            });
        }
        finally
        {
            pause.Resume.TrySetResult();
        }
        using var denied = await approval;
        await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertNoReceiptAsync(database, key);
        await AssertPositionAsync(database, item);
        await AssertEvidenceAsync(database, id, 0, 0, 0);
    }

    private static Task<HttpResponseMessage> ReplaceAsync(SignedIn actor, Guid id, Item replacement) =>
        WriteAsync(actor, HttpMethod.Put, Batches + "/" + id, new
        {
            baselineDate = ObservationDate, sourceReference = "Synthetic corrected source", expectedVersion = "0",
            lines = new[] { OpeningLine(replacement, "8") }
        });

    private async Task<PositionBlock> HoldAsync(Item item)
    {
        var connection = new NpgsqlConnection(database.Runtime);
        try
        {
            await connection.OpenAsync();
            var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(
                "SELECT material_id FROM ims.stock_positions WHERE material_id = $1 FOR NO KEY UPDATE", connection, transaction);
            command.Parameters.AddWithValue(item.Material);
            Assert.Equal(item.Material, await command.ExecuteScalarAsync());
            return new PositionBlock(connection, transaction);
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
        {
            await Task.Delay(25, timeout.Token);
        }
    }

    private sealed class PositionBlock(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public int Pid => connection.ProcessID;
        public Task ReleaseAsync() => transaction.CommitAsync();
        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class DiscoveryPause
    {
        private int reads;
        public Guid BatchId { get; set; }
        public int Reads => Volatile.Read(ref reads);
        public TaskCompletionSource Discovered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task AfterDiscoveryAsync(Guid id, CancellationToken ct)
        {
            if (id != BatchId || Interlocked.Increment(ref reads) != 1) return;
            Discovered.TrySetResult();
            await Resume.Task.WaitAsync(ct);
        }
    }

    private sealed class PausingOpeningStore(IOpeningStore inner, DiscoveryPause pause) : IOpeningStore
    {
        public async Task<OpeningLockSet[]?> DiscoverAsync(Guid id, CancellationToken ct)
        {
            var found = await inner.DiscoverAsync(id, ct);
            await pause.AfterDiscoveryAsync(id, ct);
            return found;
        }
        public Task<OpeningBatchPage> ListAsync(int offset, int size, OpeningStatus? status, bool descending, CancellationToken ct) =>
            inner.ListAsync(offset, size, status, descending, ct);
        public Task<OpeningBatchView?> FindAsync(Guid id, CancellationToken ct) => inner.FindAsync(id, ct);
        public Task<IReadOnlySet<Guid>> LockActiveUnitsAsync(Guid[] unitIds, CancellationToken ct) => inner.LockActiveUnitsAsync(unitIds, ct);
        public Task<LockedOpeningBatch?> LockBatchAsync(Guid id, CancellationToken ct) => inner.LockBatchAsync(id, ct);
        public Task<IReadOnlyList<OpeningBalanceLabels>> BalanceLabelsAsync(Guid[] materialIds, CancellationToken ct) =>
            inner.BalanceLabelsAsync(materialIds, ct);
        public void Add(OpeningBatch batch) => inner.Add(batch);
        public void AddLines(IReadOnlyList<OpeningLine> lines) => inner.AddLines(lines);
        public Task RemoveDraftLinesAsync(Guid batchId, CancellationToken ct) => inner.RemoveDraftLinesAsync(batchId, ct);
    }

    private sealed class AuthorizationPause
    {
        public Guid Actor { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PausingActorContext(IStaffActorContext inner, AuthorizationPause pause) : IStaffActorContext
    {
        public StaffActor? Current => inner.Current;

        public async Task<StaffActor?> RevalidateForMutationAsync(CancellationToken cancellationToken)
        {
            if (Current?.UserId == pause.Actor)
            {
                pause.Entered.TrySetResult();
                await pause.Resume.Task.WaitAsync(cancellationToken);
            }
            return await inner.RevalidateForMutationAsync(cancellationToken);
        }
    }
}
