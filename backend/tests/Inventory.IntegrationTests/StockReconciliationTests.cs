using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockReconciliationTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Counts = Stock + "/counts";
    private const string Adjustments = Stock + "/adjustments";
    private const string Reason = "Verified discrepancy on count sheet";
    private static readonly object Decision = new { expectedVersion = "0", reason = "Independent review of count sheet" };

    [Theory]
    [InlineData("8.25", -175)]
    [InlineData("11.75", 175)]
    [InlineData("0.00", -1000)]
    public async Task CountRequestAndApprovalPreserveEvidenceAndPostExactlyOnce(string observed, int deltaInHundredths)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        var item = await EstablishWithReceiptAsync(manager, director, 2, "10.00");
        var count = await RecordAsync(manager, item.Material, observed);
        var delta = deltaInHundredths / 100m;
        Assert.Equal(10m, Quantity(count, "expectedOnHand"));
        Assert.Equal(delta, Quantity(count, "difference"));
        Assert.Equal(manager.Staff.Id, count.GetProperty("countedBy").GetGuid());
        Assert.Equal("1", count.GetProperty("physicalVersionAtCount").GetString());
        var countId = Id(count);
        Assert.Equal(count.GetRawText(), (await GetAsync(viewer, $"{Counts}/{countId}")).GetRawText());
        Assert.Equal(countId, Id(Assert.Single(Items(await GetAsync(viewer, $"{Counts}?materialId={item.Material}")))));
        var request = await RequestAsync(manager, countId);
        Assert.Equal("pending", request.GetProperty("status").GetString());
        Assert.Equal(delta, Quantity(request, "quantityDelta"));
        Assert.Equal(manager.Staff.Id, request.GetProperty("requestedBy").GetGuid());
        Assert.Equal(JsonValueKind.Null, request.GetProperty("postingId").ValueKind);
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 1, 1);

        var key = Guid.NewGuid();
        var id = Id(request);
        using (var response = await DecideAsync(director, id, key: key))
        {
            var posted = await RequireJsonAsync(response, HttpStatusCode.OK);
            Assert.Equal("posted", posted.GetProperty("status").GetString());
            Assert.Equal("1", posted.GetProperty("version").GetString());
            Assert.Equal(director.Staff.Id, posted.GetProperty("decidedBy").GetGuid());
            var postingId = PostingId(posted);
            var posting = await GetAsync(viewer, $"{Postings}/{postingId}");
            Assert.Equal("adjustment", posting.GetProperty("kind").GetString());
            Assert.Equal(delta, Quantity(Assert.Single(posting.GetProperty("movements").EnumerateArray()), "quantityDelta"));
            Assert.Equal(postingId, Assert.Single(Items(await GetAsync(viewer,
                $"{Movements}?type=adjustment&materialId={item.Material}"))).GetProperty("postingId").GetGuid());
            using var replay = await DecideAsync(director, id, key: key);
            Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(posted.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
            Assert.Equal(posted.GetRawText(), (await GetAsync(viewer, $"{Adjustments}/{id}")).GetRawText());
        }

        using (var duplicate = await DecideAsync(director, id))
            await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "resource.staleVersion");
        Assert.Equal(id, Id(Assert.Single(Items(await GetAsync(viewer, $"{Adjustments}?status=posted&materialId={item.Material}")))));
        Assert.Equal(count.GetRawText(), (await GetAsync(viewer, $"{Counts}/{countId}")).GetRawText());
        await AssertReconciledAsync(database, item.Material, 10m + delta, 0m, 2, 2);
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM control.audit_events WHERE action = 'ApproveStockAdjustment'
                AND target_type = 'adjustment_request' AND target_id = $1::text AND actor_id = $2
            """, id, director.Staff.Id));
    }

    [Fact]
    public async Task RejectionsAndInvalidOrUnauthorizedRequestsDoNotMoveStock()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var restricted = await SignInAsync(host, StaffRoles.OperationalViewer);
        var item = await EstablishWithReceiptAsync(manager, director, 2, "10.00");

        using (var denied = await restricted.Client.GetAsync(Counts))
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        using (var denied = await PostCountAsync(viewer, item.Material, "9", "1"))
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        using (var negative = await PostCountAsync(manager, item.Material, "-1", "1"))
            await AssertProblemAsync(negative, HttpStatusCode.UnprocessableEntity, "quantity.invalid");
        using (var precision = await PostCountAsync(manager, item.Material, "9.001", "1"))
            await AssertProblemAsync(precision, HttpStatusCode.UnprocessableEntity, "quantity.precision");
        using (var missing = await PostCountAsync(manager, Guid.NewGuid(), "9", "1"))
            await AssertProblemAsync(missing, HttpStatusCode.NotFound, "resource.notFound");
        using (var stale = await PostCountAsync(manager, item.Material, "9", "0"))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "count.stale");

        var equal = Id(await RecordAsync(manager, item.Material, "10"));
        using (var zero = await WriteAsync(manager, HttpMethod.Post, Adjustments, new { countId = equal, reason = Reason }))
            await AssertProblemAsync(zero, HttpStatusCode.Conflict, "adjustment.noDiscrepancy");
        var countId = Id(await RecordAsync(manager, item.Material, "9"));
        using (var reason = await WriteAsync(manager, HttpMethod.Post, Adjustments, new { countId, reason = "  " }))
            await AssertProblemAsync(reason, HttpStatusCode.UnprocessableEntity, "validation.failed");
        var dualRole = await CreateStaffAsync(host, StaffRoles.ManagementApprover);
        await ChangeStaffAsync(host, dualRole, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded));
        using var requester = await SignInAsync(host, StaffRoles.ManagementApprover, dualRole);
        var id = Id(await RequestAsync(requester, countId));
        using (var duplicate = await WriteAsync(manager, HttpMethod.Post, Adjustments, new { countId, reason = Reason }))
            await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "adjustment.requestExists");
        using (var denied = await DecideAsync(manager, id))
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        using (var self = await DecideAsync(requester, id))
            await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");
        using (var self = await DecideAsync(requester, id, approve: false))
            await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");

        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var key = Guid.NewGuid();
        using var rejected = await DecideAsync(other, id, approve: false, key);
        var result = await RequireJsonAsync(rejected, HttpStatusCode.OK);
        Assert.Equal("rejected", result.GetProperty("status").GetString());
        Assert.Equal(other.Staff.Id, result.GetProperty("decidedBy").GetGuid());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("postingId").ValueKind);
        using var replay = await DecideAsync(other, id, approve: false, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(result.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 1, 1);
    }

    [Fact]
    public async Task OffsettingPhysicalMovementsRequireRecountDespiteTheSameOnHand()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, director, 0, "10");
        var countId = Id(await RecordAsync(manager, item.Material, "8"));
        var id = Id(await RequestAsync(manager, countId));
        await PostResultAsync(manager, Delivery(item, "2"));
        await PostIssueOkAsync(manager, new IssueBody([NonJobLine(item.Material, "2", "Synthetic workshop usage")]));
        var key = Guid.NewGuid();
        using var stale = await DecideAsync(director, id, key: key);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "count.stale");
        Assert.Equal("pending", (await GetAsync(manager, $"{Adjustments}/{id}")).GetProperty("status").GetString());
        await AssertNoReceiptAsync(database, key);
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 3, 3);
        using var reject = await DecideAsync(director, id, approve: false);
        await RequireJsonAsync(reject, HttpStatusCode.OK);
        using var staleRequest = await WriteAsync(manager, HttpMethod.Post, Adjustments, new { countId, reason = Reason });
        await AssertProblemAsync(staleRequest, HttpStatusCode.Conflict, "count.stale");
    }

    [Fact]
    public async Task ReservationOnlyChangesRequireLiveCapacityCheckAndAllowRetryAfterRelease()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, director, 0, "10");
        var jobDraft = await CreateDraftAsync(manager, NewDraft(new DraftLine(item.Material, "8")));
        var job = JobId(jobDraft);
        var requirement = Id(LineFor(Snapshot(jobDraft), item.Material));
        var count = await RecordAsync(manager, item.Material, "7");
        var id = Id(await RequestAsync(manager, Id(count)));
        await ActivateFromPreviewAsync(manager, job);
        var key = Guid.NewGuid();
        using (var conflict = await DecideAsync(director, id, key: key))
            await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "adjustment.reservedConflict");
        await AssertNoReceiptAsync(database, key);
        await AssertReconciledAsync(database, item.Material, 10m, 8m, 1, 2);

        var reservation = Assert.Single((await ReadReservationsAsync(manager, job)).GetProperty("reservations").GetProperty("items").EnumerateArray());
        await ReleaseOkAsync(manager, job, new ReleaseBody("1", "Approved reduction in factory allocation",
            [new ReleaseLine(Id(reservation), requirement, item.Material, "3", reservation.GetProperty("version").GetString()!)]));
        using var approval = await DecideAsync(director, id, key: key);
        await RequireJsonAsync(approval, HttpStatusCode.OK);
        await AssertReconciledAsync(database, item.Material, 7m, 5m, 2, 4);
    }

    [Fact]
    public async Task PendingAdjustmentBlocksOnlyItsMaterialFromArchive()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var counted = await EstablishWithReceiptAsync(manager, director, 0, "0");
        var unrelated = await EstablishWithReceiptAsync(manager, director, 0, "0");
        var count = await RecordAsync(manager, counted.Material, "1");
        var id = Id(await RequestAsync(manager, Id(count)));
        var countedVersion = (await GetAsync(manager, $"{Materials}/{counted.Material}")).GetProperty("version").GetString()!;
        var unrelatedVersion = (await GetAsync(manager, $"{Materials}/{unrelated.Material}")).GetProperty("version").GetString()!;
        using (var blocked = await WriteAsync(manager, HttpMethod.Post, $"{Materials}/{counted.Material}/archive", new { expectedVersion = countedVersion, reason = "Synthetic archive" }))
            await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        using (var archived = await WriteAsync(manager, HttpMethod.Post, $"{Materials}/{unrelated.Material}/archive", new { expectedVersion = unrelatedVersion, reason = "Synthetic archive" }))
            await RequireJsonAsync(archived, HttpStatusCode.OK);
        using (var rejected = await DecideAsync(director, id, approve: false))
            await RequireJsonAsync(rejected, HttpStatusCode.OK);
        using (var archived = await WriteAsync(manager, HttpMethod.Post, $"{Materials}/{counted.Material}/archive", new { expectedVersion = countedVersion, reason = "Synthetic archive" }))
            await RequireJsonAsync(archived, HttpStatusCode.OK);
        Assert.Equal(count.GetRawText(), (await GetAsync(manager, $"{Counts}/{Id(count)}")).GetRawText());
    }

    [Fact]
    public async Task ConcurrentDistinctDecisionsCommitOnePosting()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, director, 0, "10");
        var id = Id(await RequestAsync(manager, Id(await RecordAsync(manager, item.Material, "8"))));

        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand(
            "SELECT material_id FROM ims.stock_positions WHERE material_id = $1 FOR NO KEY UPDATE", connection, transaction))
        {
            hold.Parameters.AddWithValue(item.Material);
            Assert.Equal(item.Material, await hold.ExecuteScalarAsync());
        }

        var first = DecideAsync(director, id);
        var second = DecideAsync(other, id);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var monitor = new NpgsqlConnection(database.Runtime);
            await monitor.OpenAsync(timeout.Token);
            await using var waiting = new NpgsqlCommand("""
                WITH RECURSIVE wait_chain(pid) AS (
                    SELECT $1::integer
                    UNION
                    SELECT activity.pid FROM wait_chain JOIN pg_catalog.pg_stat_activity AS activity
                        ON wait_chain.pid = ANY(pg_catalog.pg_blocking_pids(activity.pid))
                        WHERE activity.datname = current_database()
                )
                SELECT count(*) FROM wait_chain WHERE pid <> $1
                """, monitor);
            waiting.Parameters.AddWithValue(connection.ProcessID);
            while (Convert.ToInt64(await waiting.ExecuteScalarAsync(timeout.Token)) < 2)
                await Task.Delay(20, timeout.Token);
        }
        finally
        {
            await transaction.RollbackAsync();
        }

        using var replyA = await first;
        using var replyB = await second;
        Assert.Single(new[] { replyA, replyB }, response => response.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(new[] { replyA, replyB }, response => response.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "resource.staleVersion");
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.stock_postings WHERE adjustment_request_id = $1", id));
        await AssertReconciledAsync(database, item.Material, 8m, 0m, 2, 2);
    }

    [Fact]
    public async Task FailedApprovalRollsBackEvidenceAndBalanceBeforeSameKeyRetry()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, director, 0, "10");
        var pending = await RequestAsync(manager, Id(await RecordAsync(manager, item.Material, "8")));
        var id = Id(pending);
        var key = Guid.NewGuid();

        await database.ExecuteAsMigratorAsync("""
            ALTER TABLE control.audit_events ADD CONSTRAINT synthetic_adjustment_failure
                CHECK (action <> 'ApproveStockAdjustment') NOT VALID
            """);
        try
        {
            using var failed = await DecideAsync(director, id, key: key);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            Assert.Equal(pending.GetRawText(), (await GetAsync(manager, $"{Adjustments}/{id}")).GetRawText());
            await AssertNoReceiptAsync(database, key);
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.stock_postings WHERE adjustment_request_id = $1", id));
            await AssertReconciledAsync(database, item.Material, 10m, 0m, 1, 1);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT synthetic_adjustment_failure");
        }

        using var committed = await DecideAsync(director, id, key: key);
        await RequireJsonAsync(committed, HttpStatusCode.OK);
        await AssertReconciledAsync(database, item.Material, 8m, 0m, 2, 2);
    }

    private static async Task<JsonElement> RecordAsync(SignedIn actor, Guid materialId, string observed)
    {
        var balance = await GetAsync(actor, $"{Balances}/{materialId}");
        using var result = await PostCountAsync(actor, materialId, observed, balance.GetProperty("physicalVersion").GetString()!);
        var count = await RequireJsonAsync(result, HttpStatusCode.Created);
        Assert.Equal($"{Counts}/{Id(count)}", result.Headers.Location?.OriginalString);
        return count;
    }

    private static Task<HttpResponseMessage> PostCountAsync(SignedIn actor, Guid materialId, string observedQuantity, string expectedPhysicalVersion) =>
        WriteAsync(actor, HttpMethod.Post, Counts, new { materialId, observedQuantity, expectedPhysicalVersion });

    private static async Task<JsonElement> RequestAsync(SignedIn actor, Guid countId)
    {
        using var response = await WriteAsync(actor, HttpMethod.Post, Adjustments, new { countId, reason = Reason });
        var request = await RequireJsonAsync(response, HttpStatusCode.Created);
        Assert.Equal($"{Adjustments}/{Id(request)}", response.Headers.Location?.OriginalString);
        return request;
    }

    private static Task<HttpResponseMessage> DecideAsync(SignedIn actor, Guid id, bool approve = true, Guid? key = null) =>
        WriteAsync(actor, HttpMethod.Post, $"{Adjustments}/{id}/{(approve ? "approve" : "reject")}", Decision, key);
}
