using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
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

public sealed class JobClosureConcurrencyTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Positions = "ims.stock_positions";
    private const string JobsTable = "ims.jobs";
    private const string Accounts = "identity.users";

    [Theory]
    [InlineData("complete", "complete")]
    [InlineData("cancel", "cancel")]
    [InlineData("complete", "cancel")]
    public async Task CompetingClosuresCommitOnlyOneTerminalDecision(string firstVerb, string secondVerb)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, other, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "5");
        await PostResultAsync(manager, Delivery(item, "10"));
        if (firstVerb == "complete")
            await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(job, requirement, item.Material, "5")]));
        else
            await ReserveOkAsync(manager, job, new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")]));
        var review = await ReadinessAsync(manager, job);
        object Body(string verb) => verb == "complete" ? CompleteFrom(review) : CancelFrom(review);
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();

        var (winner, loser) = await RaceAsync(item.Material,
            () => CloseAsync(manager, job, firstVerb, Body(firstVerb), firstKey),
            () => CloseAsync(other, job, secondVerb, Body(secondVerb), secondKey));
        using (winner)
        using (loser)
        {
            var result = await RequireJsonAsync(winner, HttpStatusCode.OK);
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "job.invalidClosureState");
            Assert.Equal(firstVerb == "complete" ? "completed" : "cancelled", result.GetProperty("closure").GetProperty("status").GetString());
        }
        await AssertNoReceiptAsync(database, secondKey);
        await AssertOneClosureAsync(job);
    }

    [Theory]
    [InlineData("reserve", true)]
    [InlineData("reserve", false)]
    [InlineData("release", true)]
    [InlineData("release", false)]
    [InlineData("reallocate", true)]
    [InlineData("reallocate", false)]
    [InlineData("reserved-issue", true)]
    [InlineData("reserved-issue", false)]
    [InlineData("unreserved-issue", true)]
    [InlineData("unreserved-issue", false)]
    public async Task ClosureAndMaterialCommitmentsSerializeOnTheJobRoot(string competing, bool closureFirst)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, other, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "6");
        var (donor, donorRequirement) = await ActivateWithoutAllocationsAsync(manager, item, "6");
        await PostResultAsync(manager, Delivery(item, "10"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "2")])));
        var donorReservation = ReservationId(await ReserveOkAsync(manager, donor,
            new ReserveBody("1", "2", [new ReserveLine(donorRequirement, item.Material, "2")])));
        var cancel = CancelFrom(await ReadinessAsync(manager, job));
        var closureKey = Guid.NewGuid();
        var competitorKey = Guid.NewGuid();

        Task<HttpResponseMessage> Close() => CloseAsync(manager, job, "cancel", cancel, closureKey);
        Task<HttpResponseMessage> Compete() => competing switch
        {
            "reserve" => ReserveAsync(other, job, new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "1")]), competitorKey),
            "release" => ReleaseAsync(other, job, new ReleaseBody("1", "Synthetic release",
                [new ReleaseLine(reservation, requirement, item.Material, "1", "0")]), competitorKey),
            "reallocate" => ReallocateAsync(other, new ReallocateBody(donor, "1", job, "1", "2", "Synthetic transfer",
                [new ReallocateLine(donorReservation, donorRequirement, requirement, item.Material, "1", "0")]), competitorKey),
            "reserved-issue" => PostIssueAsync(other, new IssueBody([ReservedLine(job, requirement, item.Material, "1",
                new IssueAlloc(reservation, "1", "0"))]), competitorKey),
            _ => PostIssueAsync(other, new IssueBody([UnreservedJobLine(job, requirement, item.Material, "1")]), competitorKey)
        };

        var (first, second) = closureFirst
            ? await RaceAsync(item.Material, Close, Compete)
            : await RaceAsync(item.Material, Compete, Close);
        using (first)
        using (second)
        {
            if (closureFirst)
            {
                await RequireJsonAsync(first, HttpStatusCode.OK);
                Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
                await AssertNoReceiptAsync(database, competitorKey);
                await AssertOneClosureAsync(job);
                await AssertReconciledAsync(database, item.Material, 10m, 2m, 1, 5);
            }
            else
            {
                await RequireJsonAsync(first, competing is "release" or "reallocate" ? HttpStatusCode.OK : HttpStatusCode.Created);
                await AssertProblemAsync(second, HttpStatusCode.Conflict, "job.staleClosureReview");
                await AssertNoReceiptAsync(database, closureKey);
                Assert.Equal("active", (await ReadinessAsync(manager, job)).GetProperty("status").GetString());
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompletionAndReturnSerializeAndKeepHistoricalReturnAvailable(bool closureFirst)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, other, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "5");
        await PostResultAsync(manager, Delivery(item, "10"));
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(job, requirement, item.Material, "5")])));
        var complete = CompleteFrom(await ReadinessAsync(manager, job));
        Task<HttpResponseMessage> Close() => CloseAsync(manager, job, "complete", complete);
        Task<HttpResponseMessage> Return() => PostReturnAsync(other, new ReturnBody([new ReturnLine(issue, "1")]));

        var (first, second) = closureFirst
            ? await RaceAsync(item.Material, Close, Return)
            : await RaceAsync(item.Material, Return, Close);
        using (first)
        using (second)
        {
            await RequireJsonAsync(first, closureFirst ? HttpStatusCode.OK : HttpStatusCode.Created);
            if (closureFirst)
            {
                await RequireJsonAsync(second, HttpStatusCode.Created);
                await AssertOneClosureAsync(job);
            }
            else
            {
                await AssertProblemAsync(second, HttpStatusCode.Conflict, "job.staleClosureReview");
            }
        }
        var state = await ReadinessAsync(manager, job);
        Assert.Equal(closureFirst ? "completed" : "active", state.GetProperty("status").GetString());
        Assert.Equal("4", Assert.Single(state.GetProperty("requirements").EnumerateArray()).GetProperty("effectiveNetIssued").GetString());
        await AssertReconciledAsync(database, item.Material, 6m, 0m, 3, 4);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationAndFinalReturnRequireAFreshReview(bool cancellationFirst)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, other, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "5");
        await PostResultAsync(manager, Delivery(item, "10"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "2")])));
        var issue = IssueId(await PostIssueOkAsync(manager,
            new IssueBody([UnreservedJobLine(job, requirement, item.Material, "3")])));
        var before = await ReadinessAsync(manager, job);
        Assert.False(before.GetProperty("canCancel").GetBoolean());
        var cancel = CancelFrom(before);
        var key = Guid.NewGuid();

        Task<HttpResponseMessage> Cancel() => CloseAsync(manager, job, "cancel", cancel, key);
        Task<HttpResponseMessage> Return() => PostReturnAsync(other, new ReturnBody([new ReturnLine(issue, "3")]));

        var (first, second) = cancellationFirst
            ? await RaceAsync(item.Material, Cancel, Return)
            : await RaceAsync(item.Material, Return, Cancel);
        using (first)
        using (second)
        {
            await RequireJsonAsync(cancellationFirst ? second : first, HttpStatusCode.Created);
            await AssertProblemAsync(cancellationFirst ? first : second, HttpStatusCode.Conflict,
                cancellationFirst ? "job.closureReconciliation" : "job.staleClosureReview");
        }

        await AssertNoReceiptAsync(database, key);
        var refreshed = await ReadinessAsync(manager, job);
        Assert.Equal("active", refreshed.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, refreshed.GetProperty("closure").ValueKind);
        Assert.NotEqual(cancel.ReviewToken, refreshed.GetProperty("reviewToken").GetString());
        Assert.True(refreshed.GetProperty("canCancel").GetBoolean());
        var line = Assert.Single(refreshed.GetProperty("requirements").EnumerateArray());
        Assert.Equal("0", line.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("2", line.GetProperty("outstandingReserved").GetString());
        var history = (await GetAsync(manager, History(issue))).GetRawText();
        await AssertReconciledAsync(database, item.Material, 10m, 2m, 3, 5);

        var cancelled = await CloseOkAsync(manager, job, "cancel", CancelFrom(refreshed), key);
        var release = Assert.Single(cancelled.GetProperty("releasedReservations").EnumerateArray());
        Assert.Equal(reservation, release.GetProperty("reservationId").GetGuid());
        Assert.Equal("2", release.GetProperty("releasedQuantity").GetString());
        await AssertOneClosureAsync(job);
        Assert.Equal(history, (await GetAsync(manager, History(issue))).GetRawText());
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 3, 6);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task DraftCancellationSerializesWithActivationAndDraftEdits(bool activation, bool cancellationFirst)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, other, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(item.Material, "4")));
        var job = JobId(draft);
        var cancel = CancelFrom(await ReadinessAsync(manager, job));
        var plan = BuildPlanFromPreview(await PreviewAsync(other, job), signOffReference: null);

        Task<HttpResponseMessage> Cancel() => CloseAsync(manager, job, "cancel", cancel);
        Task<HttpResponseMessage> Change() => activation ? ActivateAsync(other, job, plan)
            : WriteAsync(other, HttpMethod.Put, $"{Jobs}/{job}/requirements/{item.Material}",
                new { expectedJobVersion = "0", expectedRequirementVersion = "1", requiredQuantity = "5", reason = "Synthetic draft edit" });

        var (first, second) = cancellationFirst
            ? await RaceAsync(item.Material, Cancel, Change)
            : await RaceAsync(item.Material, Change, Cancel);
        using (first)
        using (second)
        {
            await RequireJsonAsync(first, HttpStatusCode.OK);
            if (cancellationFirst)
            {
                Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
                await AssertOneClosureAsync(job);
            }
            else
            {
                await AssertProblemAsync(second, HttpStatusCode.Conflict, "job.staleClosureReview");
                Assert.Equal(activation ? "active" : "draft", (await ReadinessAsync(manager, job)).GetProperty("status").GetString());
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSameKeyReplaysOrRejectsChangedPayloadWithoutDuplicatingRelease(bool changed)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var sameActor = await SignInAsync(host, StaffRoles.FactoryManager, manager.Staff);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, other, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "5");
        await PostResultAsync(manager, Delivery(item, "10"));
        await ReserveOkAsync(manager, job, new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")]));
        var body = CancelFrom(await ReadinessAsync(manager, job));
        var key = Guid.NewGuid();
        await using var blocker = await HoldAsync(Positions, item.Material);
        var first = CloseAsync(manager, job, "cancel", body, key);
        Task<HttpResponseMessage> duplicate;
        try
        {
            await WaitForBlockedAsync(blocker.Pid, Positions);
            using var missing = await sameActor.Client.GetAsync(Operations + key);
            await AssertProblemAsync(missing, HttpStatusCode.NotFound, "resource.notFound");
            duplicate = CloseAsync(sameActor, job, "cancel", changed ? body with { Reason = "Other cancellation reason" } : body, key);
            await WaitForBlockedAsync(blocker.Pid, Accounts);
        }
        finally { await blocker.ReleaseAsync(); }
        using var committed = await first;
        using var replay = await duplicate;
        var original = await RequireJsonAsync(committed, HttpStatusCode.OK);
        if (changed)
            await AssertProblemAsync(replay, HttpStatusCode.Conflict, "operation.keyConflict");
        else
        {
            Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(original.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        }
        await AssertOneClosureAsync(job);
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 1, 4);
    }

    [Fact]
    public async Task AccountLockRevalidationRejectsClosureAfterPermissionRevocation()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var job = JobId(await CreateDraftAsync(manager, NewDraft()));
        var body = CancelFrom(await ReadinessAsync(manager, job));
        var key = Guid.NewGuid();
        await using var blocker = await HoldAsync(Accounts, manager.Staff.Id);
        var pending = CloseAsync(manager, job, "cancel", body, key);
        try
        {
            try
            {
                await WaitForBlockedAsync(blocker.Pid, Accounts);
                await database.ExecuteAsMigratorAsync("""
                    DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.close'
                        AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
                    """);
            }
            finally { await blocker.ReleaseAsync(); }
            using var response = await pending;
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertNoReceiptAsync(database, key);
            Assert.Equal("draft", (await ReadinessAsync(manager, job)).GetProperty("status").GetString());
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.close' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> RaceAsync(Guid material,
        Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        await using var blocker = await HoldAsync(Positions, material);
        var firstTask = first();
        Task<HttpResponseMessage> secondTask;
        try
        {
            await WaitForBlockedAsync(blocker.Pid, Positions);
            secondTask = second();
            await WaitForBlockedAsync(blocker.Pid, JobsTable);
        }
        finally { await blocker.ReleaseAsync(); }
        return (await firstTask, await secondTask);
    }

    private async Task AssertOneClosureAsync(Guid job)
    {
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT count(*) = 1 AND NOT EXISTS (SELECT 1 FROM ims.reservations WHERE job_id = $1 AND remaining_quantity > 0)
            FROM ims.job_closures WHERE job_id = $1
            """, job));
    }

    private async Task<HeldRow> HoldAsync(string table, Guid id)
    {
        var key = table == Positions ? "material_id" : "id";
        var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand($"SELECT {key} FROM {table} WHERE {key} = $1 FOR NO KEY UPDATE", connection, transaction);
        command.Parameters.AddWithValue(id);
        Assert.Equal(id, await command.ExecuteScalarAsync());
        return new HeldRow(connection, transaction);
    }

    private async Task WaitForBlockedAsync(int blockerPid, string queryFragment)
    {
        const string sql = """
            WITH RECURSIVE waits(pid) AS (
                SELECT $1::integer
                UNION
                SELECT activity.pid FROM waits JOIN pg_catalog.pg_stat_activity AS activity
                    ON waits.pid = ANY(pg_catalog.pg_blocking_pids(activity.pid))
                    WHERE activity.datname = current_database()
            )
            SELECT EXISTS (SELECT 1 FROM waits JOIN pg_catalog.pg_stat_activity USING (pid)
                WHERE pid <> $1 AND strpos(query, $2) > 0)
            """;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var monitor = new NpgsqlConnection(database.Runtime);
        await monitor.OpenAsync(timeout.Token);
        await using var command = new NpgsqlCommand(sql, monitor);
        command.Parameters.AddWithValue(blockerPid);
        command.Parameters.AddWithValue(queryFragment);
        while ((bool)(await command.ExecuteScalarAsync(timeout.Token))! == false)
            await Task.Delay(20, timeout.Token);
    }

    private sealed class HeldRow(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public int Pid { get; } = connection.ProcessID;
        public Task ReleaseAsync() => transaction.RollbackAsync();
        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
