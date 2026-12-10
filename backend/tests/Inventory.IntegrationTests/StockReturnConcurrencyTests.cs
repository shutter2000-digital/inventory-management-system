using System.Net;
using Inventory.Api.Contracts;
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

public sealed class StockReturnConcurrencyTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Positions = "ims.stock_positions";
    private const string JobsTable = "ims.jobs";
    private const string Accounts = "identity.users";

    [Fact]
    public async Task ConcurrentReturnsOfSixAgainstTenRestoreStockOnlyOnce()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(a, b, 0, "10");
        var issue = IssueId(await PostIssueOkAsync(a, new IssueBody([NonJobLine(material.Material, "10", "Workshop use")])));
        var keyA = Guid.NewGuid();
        var keyB = Guid.NewGuid();
        var body = new ReturnBody([new ReturnLine(issue, "6")]);

        await using var barrier = await HoldAsync(Positions, material.Material);
        var first = PostReturnAsync(a, body, keyA);
        var second = PostReturnAsync(b, body, keyB);
        try { await WaitForBlockedAsync(barrier.Pid, Positions, 2); }
        finally { await barrier.ReleaseAsync(); }

        using var responseA = await first;
        using var responseB = await second;
        var loser = Assert.Single(new[] { responseA, responseB }, response => response.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "stock.dispositionCapacity");
        Assert.Single(new[] { responseA, responseB }, response => response.StatusCode == HttpStatusCode.Created);
        await AssertNoReceiptAsync(database, ReferenceEquals(loser, responseA) ? keyA : keyB);
        await AssertReconciledAsync(database, material.Material, 6m, 0m, 3, 3);
        var history = await GetAsync(a, History(issue));
        Assert.Equal("6", history.GetProperty("effectiveReturnedQuantity").GetString());
        Assert.Equal("4", history.GetProperty("remainingDispositionCapacity").GetString());
        Assert.Single(Items(history.GetProperty("dispositions")));
    }

    [Fact]
    public async Task OppositeOrderMultiJobReturnsUseTheSameJobAndMaterialLockOrder()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var matA = await EstablishWithReceiptAsync(a, b, 0, "0");
        var matB = await EstablishWithReceiptAsync(a, b, 0, "0");
        var (jobA, reqA) = await ActivateWithoutAllocationsAsync(a, matA, "6");
        var (jobB, reqB) = await ActivateWithoutAllocationsAsync(a, matB, "6");
        await PostResultAsync(a, Delivery(matA, "10"));
        await PostResultAsync(a, Delivery(matB, "10"));
        var issue = await PostIssueOkAsync(a, new IssueBody([
            UnreservedJobLine(jobA, reqA, matA.Material, "6"), UnreservedJobLine(jobB, reqB, matB.Material, "6")
        ]));
        var sources = issue.GetProperty("movementIds").EnumerateArray().Select(row => row.GetGuid()).ToArray();

        await using var barrier = await HoldAsync(JobsTable, new[] { jobA, jobB }.Min());
        var taskA = PostReturnAsync(a, new ReturnBody([new ReturnLine(sources[0], "1"), new ReturnLine(sources[1], "2")]));
        var taskB = PostReturnAsync(b, new ReturnBody([new ReturnLine(sources[1], "1"), new ReturnLine(sources[0], "2")]));
        try { await WaitForBlockedAsync(barrier.Pid, JobsTable, 2); }
        finally { await barrier.ReleaseAsync(); }
        using var responseA = await taskA;
        using var responseB = await taskB;
        var resultA = await RequireJsonAsync(responseA, HttpStatusCode.Created);
        var resultB = await RequireJsonAsync(responseB, HttpStatusCode.Created);
        Assert.Equal(sources, resultA.GetProperty("lines").EnumerateArray().Select(row => row.GetProperty("issueMovementId").GetGuid()));
        Assert.Equal(sources.Reverse(), resultB.GetProperty("lines").EnumerateArray().Select(row => row.GetProperty("issueMovementId").GetGuid()));
        await AssertReconciledAsync(database, matA.Material, 7m, 0m, 4, 5);
        await AssertReconciledAsync(database, matB.Material, 7m, 0m, 4, 5);
        Assert.Equal("3", (await RequirementAsync(a, jobA)).GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("3", (await RequirementAsync(a, jobB)).GetProperty("effectiveNetIssued").GetString());
    }

    [Fact]
    public async Task ReturnSerializesWithReceiptIssueAllocationReallocationAndApprovedCommitmentChanges()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(a, b, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(a, material, "10");
        var (donor, donorRequirement) = await ActivateWithoutAllocationsAsync(a, material, "10");
        await PostResultAsync(a, Delivery(material, "20"));
        var issue = IssueId(await PostIssueOkAsync(a, new IssueBody([UnreservedJobLine(job, requirement, material.Material, "7")])));
        var reserve = ReservationId(await ReserveOkAsync(a, donor,
            new ReserveBody("1", "2", [new ReserveLine(donorRequirement, material.Material, "3")])));
        var returned = new ReturnBody([new ReturnLine(issue, "1")]);

        await using (var barrier = await HoldAsync(Positions, material.Material))
        {
            var returnTask = PostReturnAsync(a, returned);
            var receiptTask = PostAsync(b, Delivery(material, "2"));
            try { await WaitForBlockedAsync(barrier.Pid, Positions, 2); }
            finally { await barrier.ReleaseAsync(); }
            using var returnResponse = await returnTask;
            using var receiptResponse = await receiptTask;
            await RequireJsonAsync(returnResponse, HttpStatusCode.Created);
            await RequireJsonAsync(receiptResponse, HttpStatusCode.Created);
        }
        await using (var barrier = await HoldAsync(JobsTable, job))
        {
            var returnTask = PostReturnAsync(a, returned);
            var issueTask = PostIssueAsync(b, new IssueBody([UnreservedJobLine(job, requirement, material.Material, "1")]));
            try { await WaitForBlockedAsync(barrier.Pid, JobsTable, 2); }
            finally { await barrier.ReleaseAsync(); }
            using var returnResponse = await returnTask;
            using var issueResponse = await issueTask;
            await RequireJsonAsync(returnResponse, HttpStatusCode.Created);
            await RequireJsonAsync(issueResponse, HttpStatusCode.Created);
        }

        // Force the return to hold the target job before the second command waits for the capacity it opens.
        await ReturnBeforeCommitmentAsync(() => ReserveAsync(b, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, material.Material, "5")])), HttpStatusCode.Created);
        await ReturnBeforeCommitmentAsync(() => ReallocateAsync(b, new ReallocateBody(donor, "1", job, "1", "2",
            "Transfer spare allocation", [new ReallocateLine(reserve, donorRequirement, requirement, material.Material, "1", "0")])),
            HttpStatusCode.OK);

        // Active approved revisions remain gated in the public API. Stage a complete synthetic approved revision as migrator.
        await using (var owner = new NpgsqlConnection(database.Migration))
        {
            await owner.OpenAsync();
            await using var transaction = await owner.BeginTransactionAsync();
            await using var command = new NpgsqlCommand("""
                INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES (@id, @actor, @id, 'SyntheticApprovedCommitment', repeat('f', 64), 1, transaction_timestamp());
                INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, reason,
                    line_count, approved_by, approved_at)
                VALUES (@job, 3, @id, @actor, transaction_timestamp(), 'Controlled commitment fixture', 1, @actor, transaction_timestamp());
                INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
                VALUES (@job, 3, @requirement, 12, 3);
                UPDATE ims.jobs SET current_requirement_revision = 3, current_approved_revision = 3,
                    version = version + 1, updated_by = @actor, updated_at = transaction_timestamp() WHERE id = @job;
                INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                VALUES (gen_random_uuid(), @actor, @id, 'business', 'SyntheticApprovedCommitment', 'job', @job::text, transaction_timestamp());
                UPDATE control.operation_receipts SET committed_at = transaction_timestamp(),
                    result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', @job::text) WHERE id = @id;
                """, owner, transaction);
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("actor", b.Staff.Id);
            command.Parameters.AddWithValue("job", job);
            command.Parameters.AddWithValue("requirement", requirement);
            await command.ExecuteNonQueryAsync();

            var returnTask = PostReturnAsync(a, returned);
            await WaitForBlockedAsync(owner.ProcessID, JobsTable, 1);
            await transaction.CommitAsync();
            using var response = await returnTask;
            await RequireJsonAsync(response, HttpStatusCode.Created);
        }

        var summary = await RequirementAsync(a, job);
        Assert.Equal("12", summary.GetProperty("approvedQuantity").GetString());
        Assert.Equal("3", summary.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("6", summary.GetProperty("outstandingReserved").GetString());
        Assert.Equal("3", summary.GetProperty("unallocatedDemand").GetString());
        await AssertReconciledAsync(database, material.Material, 19m, 8m, 9, 13);

        async Task ReturnBeforeCommitmentAsync(Func<Task<HttpResponseMessage>> commitment, HttpStatusCode expected)
        {
            await using var barrier = await HoldAsync(Positions, material.Material);
            var returnTask = PostReturnAsync(a, returned);
            Task<HttpResponseMessage> commitmentTask;
            try
            {
                await WaitForBlockedAsync(barrier.Pid, Positions, 1);
                commitmentTask = commitment();
                await WaitForBlockedAsync(barrier.Pid, JobsTable, 1);
            }
            finally { await barrier.ReleaseAsync(); }
            using var returnResponse = await returnTask;
            using var commitmentResponse = await commitmentTask;
            await RequireJsonAsync(returnResponse, HttpStatusCode.Created);
            await RequireJsonAsync(commitmentResponse, expected);
        }
    }

    [Fact]
    public async Task ArchivingAndRestoringStockCannotBothCommit()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(a, b, 0, "2");
        var issue = IssueId(await PostIssueOkAsync(a, new IssueBody([NonJobLine(material.Material, "2", "Workshop use")])));

        await using var barrier = await HoldAsync(Positions, material.Material);
        var returnTask = PostReturnAsync(a, new ReturnBody([new ReturnLine(issue, "1")]));
        var archiveTask = WriteAsync(b, HttpMethod.Post, $"{Materials}/{material.Material}/archive",
            new { expectedVersion = "0", reason = "Retire material if stock remains zero" });
        try { await WaitForBlockedAsync(barrier.Pid, Positions, 2); }
        finally { await barrier.ReleaseAsync(); }
        using var returned = await returnTask;
        using var archived = await archiveTask;
        if (returned.StatusCode == HttpStatusCode.Created)
        {
            await AssertProblemAsync(archived, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
            await AssertReconciledAsync(database, material.Material, 1m, 0m, 3, 3);
        }
        else
        {
            await RequireJsonAsync(archived, HttpStatusCode.OK);
            await AssertProblemAsync(returned, HttpStatusCode.Conflict, "stock.returnSourceIneligible");
            await AssertReconciledAsync(database, material.Material, 0m, 0m, 2, 2);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSameKeyReplaysOneCommitOrReportsChangedPayload(bool changedPayload)
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var otherSession = await SignInAsync(host, StaffRoles.FactoryManager, a.Staff);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(a, b, 0, "8");
        var issue = IssueId(await PostIssueOkAsync(a, new IssueBody([NonJobLine(material.Material, "6", "Workshop use")])));
        var key = Guid.NewGuid();
        var body = new ReturnBody([new ReturnLine(issue, "2")]);
        var changed = changedPayload ? new ReturnBody([new ReturnLine(issue, "3")]) : body;

        await using var barrier = await HoldAsync(Positions, material.Material);
        var first = PostReturnAsync(a, body, key);
        Task<HttpResponseMessage> duplicate;
        try
        {
            await WaitForBlockedAsync(barrier.Pid, Positions, 1);
            using var pending = await otherSession.Client.GetAsync(Operations + key);
            await AssertProblemAsync(pending, HttpStatusCode.NotFound, "resource.notFound");
            duplicate = PostReturnAsync(otherSession, changed, key);
            await WaitForBlockedAsync(barrier.Pid, Accounts, 1);
        }
        finally { await barrier.ReleaseAsync(); }
        using var original = await first;
        using var replay = await duplicate;
        var committed = await RequireJsonAsync(original, HttpStatusCode.Created);
        if (changedPayload)
            await AssertProblemAsync(replay, HttpStatusCode.Conflict, "operation.keyConflict");
        else
        {
            Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(committed.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.Created)).GetRawText());
        }
        await AssertReconciledAsync(database, material.Material, 4m, 0m, 3, 3);
        Assert.Single(Items((await GetAsync(a, History(issue))).GetProperty("dispositions")));
    }

    [Theory]
    [InlineData(PermissionKeys.StockReturnPost, HttpStatusCode.Forbidden, "auth.forbidden")]
    [InlineData(PermissionKeys.JobsRead, HttpStatusCode.NotFound, "resource.notFound")]
    public async Task ActorRevalidationObservesActionAndJobPermissionRevocation(string permission, HttpStatusCode expected, string code)
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(a, b, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(a, material, "6");
        await PostResultAsync(a, Delivery(material, "10"));
        var issue = IssueId(await PostIssueOkAsync(a, new IssueBody([UnreservedJobLine(job, requirement, material.Material, "6")])));
        var key = Guid.NewGuid();

        try
        {
            await using var barrier = await HoldAsync(Accounts, a.Staff.Id);
            var pending = PostReturnAsync(a, new ReturnBody([new ReturnLine(issue, "2")]), key);
            try
            {
                await WaitForBlockedAsync(barrier.Pid, Accounts, 1);
                await database.ExecuteAsMigratorAsync("""
                    DELETE FROM identity.role_permissions WHERE permission_key = $1
                        AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
                    """, permission);
            }
            finally { await barrier.ReleaseAsync(); }
            using var response = await pending;
            await AssertProblemAsync(response, expected, code);
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, material.Material, 4m, 0m, 2, 3);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, $1 FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """, permission);
        }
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

    private async Task WaitForBlockedAsync(int blockerPid, string fragment, long minimum)
    {
        const string sql = """
            WITH RECURSIVE waits(pid) AS (
                SELECT $1::integer
                UNION
                SELECT activity.pid FROM waits JOIN pg_catalog.pg_stat_activity AS activity
                    ON waits.pid = ANY(pg_catalog.pg_blocking_pids(activity.pid))
                    WHERE activity.datname = current_database()
            )
            SELECT count(*) FROM waits JOIN pg_catalog.pg_stat_activity USING (pid)
            WHERE pid <> $1 AND strpos(query, $2) > 0
            """;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var monitor = new NpgsqlConnection(database.Runtime);
        await monitor.OpenAsync(timeout.Token);
        await using var command = new NpgsqlCommand(sql, monitor);
        command.Parameters.AddWithValue(blockerPid);
        command.Parameters.AddWithValue(fragment);
        while (Convert.ToInt64(await command.ExecuteScalarAsync(timeout.Token)) < minimum)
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
