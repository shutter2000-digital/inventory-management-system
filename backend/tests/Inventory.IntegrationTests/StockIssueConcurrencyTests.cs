using System.Net;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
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

public sealed class StockIssueConcurrencyTests(AuthenticationDatabaseFixture database)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string LockPosition = "SELECT material_id FROM ims.stock_positions WHERE material_id = $1 FOR NO KEY UPDATE";
    private const string LockJob = "SELECT id FROM ims.jobs WHERE id = $1 FOR NO KEY UPDATE";
    private const string LockAccount = "SELECT id FROM identity.users WHERE id = $1 FOR NO KEY UPDATE";

    [Fact]
    public async Task MandatoryTwoConcurrentUnreservedIssuesOfSixFromTenAllowExactlyOne()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "10");
        var keyA = Guid.NewGuid();
        var keyB = Guid.NewGuid();

        await using var barrier = await HoldAsync(LockPosition, mat.Material);
        var taskA = PostIssueAsync(a, new IssueBody([NonJobLine(mat.Material, "6", "Workshop job A")]), keyA);
        var taskB = PostIssueAsync(b, new IssueBody([NonJobLine(mat.Material, "6", "Workshop job B")]), keyB);
        try { await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2); }
        finally { await barrier.ReleaseAsync(); }

        using var respA = await taskA;
        using var respB = await taskB;
        var winner = Assert.Single(new[] { respA, respB }, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(new[] { respA, respB }, r => r.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "stock.insufficientAvailable");
        await AssertReconciledAsync(database, mat.Material, onHand: 4m, reserved: 0m, physicalVersion: 2, version: 2);
        await AssertNoReceiptAsync(database, ReferenceEquals(winner, respA) ? keyB : keyA);
    }

    [Fact]
    public async Task TwoJobsCompetingForFreeStockAndSameJobCapacityNeverOverspend()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "0");
        var jobA = await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "10")));
        var jobB = await CreateDraftAsync(b, NewDraft(new DraftLine(mat.Material, "10")));
        var jobAId = JobId(jobA);
        var jobBId = JobId(jobB);
        var reqA = Id(LineFor(Snapshot(jobA), mat.Material));
        var reqB = Id(LineFor(Snapshot(jobB), mat.Material));
        await ActivateFromPreviewAsync(a, jobAId, signOffReference: null);
        await ActivateFromPreviewAsync(a, jobBId, signOffReference: null);
        await PostResultAsync(a, Delivery(mat, "10"));

        await using (var barrier = await HoldAsync(LockPosition, mat.Material))
        {
            var tA = PostIssueAsync(a, new IssueBody([UnreservedJobLine(jobAId, reqA, mat.Material, "7")]));
            var tB = PostIssueAsync(b, new IssueBody([UnreservedJobLine(jobBId, reqB, mat.Material, "6")]));
            try { await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2); }
            finally { await barrier.ReleaseAsync(); }
            using var rA = await tA;
            using var rB = await tB;
            var w = Assert.Single(new[] { rA, rB }, r => r.StatusCode == HttpStatusCode.Created);
            var l = Assert.Single(new[] { rA, rB }, r => r.StatusCode == HttpStatusCode.Conflict);
            await AssertProblemAsync(l, HttpStatusCode.Conflict, "stock.insufficientAvailable");
            await AssertReconciledAsync(database, mat.Material, ReferenceEquals(w, rA) ? 3m : 4m, 0m, 2, 3);
        }

        // Same-job requirement capacity contention: Q=10, H=20, two concurrent unreservedJob issues of 6 -> only one succeeds!
        var capMat = await EstablishWithReceiptAsync(a, b, 0, "0");
        var capJob = await CreateDraftAsync(a, NewDraft(new DraftLine(capMat.Material, "10")));
        var capJobId = JobId(capJob);
        var capReq = Id(LineFor(Snapshot(capJob), capMat.Material));
        await ActivateFromPreviewAsync(a, capJobId, signOffReference: null);
        await PostResultAsync(a, Delivery(capMat, "20"));
        await using (var barrier = await HoldAsync(LockJob, capJobId))
        {
            var t1 = PostIssueAsync(a, new IssueBody([UnreservedJobLine(capJobId, capReq, capMat.Material, "6")]));
            var t2 = PostIssueAsync(b, new IssueBody([UnreservedJobLine(capJobId, capReq, capMat.Material, "6")]));
            try { await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2); }
            finally { await barrier.ReleaseAsync(); }
            using var r1 = await t1;
            using var r2 = await t2;
            Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Created);
            var loser = Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Conflict);
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "job.requirementConflict");
        }
        await AssertReconciledAsync(database, capMat.Material, 14m, 0m, 2, 3);
    }

    [Fact]
    public async Task ConcurrentConsumptionReleaseReallocationReserveAndReceiptSerializeCleanly()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "0");
        var jobA = await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "20")));
        var jobB = await CreateDraftAsync(b, NewDraft(new DraftLine(mat.Material, "10")));
        var jobAId = JobId(jobA);
        var jobBId = JobId(jobB);
        var reqA = Id(LineFor(Snapshot(jobA), mat.Material));
        var reqB = Id(LineFor(Snapshot(jobB), mat.Material));
        await ActivateFromPreviewAsync(a, jobAId, signOffReference: null);
        await ActivateFromPreviewAsync(a, jobBId, signOffReference: null);
        await PostResultAsync(a, Delivery(mat, "20"));

        // 1) Concurrent consumption of one reservation (res1=4): exactly one wins, second gets staleVersion.
        var res1 = Assert.Single((await ReserveOkAsync(a, jobAId,
            new ReserveBody("1", "2", [new ReserveLine(reqA, mat.Material, "4")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        await using (var barrier = await HoldAsync(LockJob, jobAId))
        {
            var t1 = PostIssueAsync(a, new IssueBody([ReservedLine(jobAId, reqA, mat.Material, "3", new IssueAlloc(res1, "3", "0"))]));
            var t2 = PostIssueAsync(b, new IssueBody([ReservedLine(jobAId, reqA, mat.Material, "2", new IssueAlloc(res1, "2", "0"))]));
            try { await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2); }
            finally { await barrier.ReleaseAsync(); }
            using var r1 = await t1;
            using var r2 = await t2;
            Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Created);
            await AssertProblemAsync(Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Conflict),
                HttpStatusCode.Conflict, "resource.staleVersion");
        }

        // 2) Issue vs release of same reservation (res2=3).
        var res2 = Assert.Single((await ReserveOkAsync(a, jobAId,
            new ReserveBody("1", "2", [new ReserveLine(reqA, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        await using (var barrier = await HoldAsync(LockJob, jobAId))
        {
            var iss = PostIssueAsync(a, new IssueBody([ReservedLine(jobAId, reqA, mat.Material, "2", new IssueAlloc(res2, "2", "0"))]));
            var rel = ReleaseAsync(b, jobAId, new ReleaseBody("1", "Concurrent release", [new ReleaseLine(res2, reqA, mat.Material, "2", "0")]));
            try { await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2); }
            finally { await barrier.ReleaseAsync(); }
            using var rIss = await iss;
            using var rRel = await rel;
            Assert.Single(new[] { rIss, rRel }, r => r.IsSuccessStatusCode);
            await AssertProblemAsync(Assert.Single(new[] { rIss, rRel }, r => r.StatusCode == HttpStatusCode.Conflict),
                HttpStatusCode.Conflict, "resource.staleVersion");
        }

        // 3) Issue vs atomic reallocation of same reservation (res3=3).
        var res3 = Assert.Single((await ReserveOkAsync(a, jobAId,
            new ReserveBody("1", "2", [new ReserveLine(reqA, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        var lowerJob = new StockLockPlan([], [jobAId, jobBId]).JobIds[0];
        await using (var barrier = await HoldAsync(LockPosition, mat.Material))
        {
            var iss = PostIssueAsync(a, new IssueBody([ReservedLine(jobAId, reqA, mat.Material, "2", new IssueAlloc(res3, "2", "0"))]));
            var realloc = ReallocateAsync(b, new ReallocateBody(jobAId, "1", jobBId, "1", "2", "Race realloc",
                [new ReallocateLine(res3, reqA, reqB, mat.Material, "2", "0")]));
            try { await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1); }
            finally { await barrier.ReleaseAsync(); }
            using var rIss = await iss;
            using var rRea = await realloc;
            Assert.Single(new[] { rIss, rRea }, r => r.IsSuccessStatusCode);
            await AssertProblemAsync(Assert.Single(new[] { rIss, rRea }, r => r.StatusCode == HttpStatusCode.Conflict),
                HttpStatusCode.Conflict, "resource.staleVersion");
        }
        _ = lowerJob;

        // 4) Unreserved issue (7) vs new reservation (6) on fresh material A=10 -> strictly one succeeds!
        var m2 = await EstablishWithReceiptAsync(a, b, 0, "0");
        var j2 = await CreateDraftAsync(a, NewDraft(new DraftLine(m2.Material, "10")));
        var j2Id = JobId(j2);
        var j2Req = Id(LineFor(Snapshot(j2), m2.Material));
        await ActivateFromPreviewAsync(a, j2Id, signOffReference: null);
        await PostResultAsync(a, Delivery(m2, "10"));
        await using (var barrier = await HoldAsync(LockPosition, m2.Material))
        {
            var iss = PostIssueAsync(a, new IssueBody([NonJobLine(m2.Material, "7", "Maintenance")]));
            var res = ReserveAsync(b, j2Id, new ReserveBody("1", "2", [new ReserveLine(j2Req, m2.Material, "6")]));
            try { await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2); }
            finally { await barrier.ReleaseAsync(); }
            using var rIss = await iss;
            using var rRes = await res;
            var w = Assert.Single(new[] { rIss, rRes }, r => r.StatusCode == HttpStatusCode.Created);
            await AssertProblemAsync(Assert.Single(new[] { rIss, rRes }, r => r.StatusCode == HttpStatusCode.Conflict),
                HttpStatusCode.Conflict, "stock.insufficientAvailable");
            if (ReferenceEquals(w, rIss))
                await AssertReconciledAsync(database, m2.Material, 3m, 0m, 2, 3);
            else
                await AssertReconciledAsync(database, m2.Material, 10m, 6m, 1, 3);
        }

        // 5) Issue (-3) vs receipt (+5) on fresh material H=10 -> both succeed, final H=12!
        var m3 = await EstablishWithReceiptAsync(a, b, 0, "10");
        await using (var barrier = await HoldAsync(LockPosition, m3.Material))
        {
            var iss = PostIssueAsync(a, new IssueBody([NonJobLine(m3.Material, "3", "Bench work")]));
            var rec = PostAsync(b, Delivery(m3, "5"));
            try { await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2); }
            finally { await barrier.ReleaseAsync(); }
            using var rIss = await iss;
            using var rRec = await rec;
            await RequireJsonAsync(rIss, HttpStatusCode.Created);
            await RequireJsonAsync(rRec, HttpStatusCode.Created);
        }
        await AssertReconciledAsync(database, m3.Material, 12m, 0m, 3, 3);
    }

    [Fact]
    public async Task ConcurrentOppositeOrderMultiMaterialIssuesUseCanonicalOrderWithoutDeadlock()
    {
        await using var host = database.CreateHost();
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);

        var m1 = await EstablishWithReceiptAsync(a, b, 0, "10");
        var m2 = await EstablishWithReceiptAsync(a, b, 0, "10");
        var lower = new StockLockPlan([m1.Material, m2.Material]).MaterialIds[0];

        await using var barrier = await HoldAsync(LockPosition, lower);
        var t1 = PostIssueAsync(a, new IssueBody([NonJobLine(m1.Material, "3", "Order AB"), NonJobLine(m2.Material, "4", "Order AB")]));
        var t2 = PostIssueAsync(b, new IssueBody([NonJobLine(m2.Material, "2", "Order BA"), NonJobLine(m1.Material, "5", "Order BA")]));
        try { await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2); }
        finally { await barrier.ReleaseAsync(); }

        using var r1 = await t1;
        using var r2 = await t2;
        await RequireJsonAsync(r1, HttpStatusCode.Created);
        await RequireJsonAsync(r2, HttpStatusCode.Created);
        await AssertReconciledAsync(database, m1.Material, 2m, 0m, 3, 3);
        await AssertReconciledAsync(database, m2.Material, 4m, 0m, 3, 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentDuplicateIssueKeysReplayOnceOrConflictAndRevocationBlocksWaiter(bool conflictPayload)
    {
        await using var host = database.CreateHost();
        using var a1 = await SignInAsync(host, StaffRoles.FactoryManager);
        using var a2 = await SignInAsync(host, StaffRoles.FactoryManager, a1.Staff);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(a1, approver, 0, "10");
        var key = Guid.NewGuid();
        var body1 = new IssueBody([NonJobLine(mat.Material, "3", "Dup test")]);
        var body2 = conflictPayload ? new IssueBody([NonJobLine(mat.Material, "4", "Dup test")]) : body1;

        await using (var barrier = await HoldAsync(LockPosition, mat.Material))
        {
            var first = PostIssueAsync(a1, body1, key);
            Task<HttpResponseMessage> second;
            try
            {
                await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
                second = PostIssueAsync(a2, body2, key);
                await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
            }
            finally { await barrier.ReleaseAsync(); }
            using var orig = await first;
            using var dup = await second;
            var origJson = await RequireJsonAsync(orig, HttpStatusCode.Created);
            if (conflictPayload)
                await AssertProblemAsync(dup, HttpStatusCode.Conflict, "operation.keyConflict");
            else
            {
                Assert.Equal("true", Assert.Single(dup.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
                Assert.Equal(origJson.GetRawText(), (await RequireJsonAsync(dup, HttpStatusCode.Created)).GetRawText());
            }
        }
        await AssertReconciledAsync(database, mat.Material, 7m, 0m, 2, 2);

        if (!conflictPayload)
        {
            var revKey = Guid.NewGuid();
            await using (var barrier = await HoldAsync(LockAccount, a1.Staff.Id))
            {
                var pending = PostIssueAsync(a1, new IssueBody([NonJobLine(mat.Material, "2", "Revoke race")]), revKey);
                try
                {
                    await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
                    await database.ExecuteAsMigratorAsync("""
                        DELETE FROM identity.role_permissions WHERE permission_key = 'stock.issue.post'
                            AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
                        """);
                }
                finally { await barrier.ReleaseAsync(); }
                try
                {
                    using var resp = await pending;
                    await AssertProblemAsync(resp, HttpStatusCode.Forbidden, "auth.forbidden");
                    await AssertNoReceiptAsync(database, revKey);
                }
                finally
                {
                    await database.ExecuteAsMigratorAsync("""
                        INSERT INTO identity.role_permissions (role_id, permission_key)
                        SELECT id, 'stock.issue.post' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                        """);
                }
            }
            await AssertReconciledAsync(database, mat.Material, 7m, 0m, 2, 2);

            // Archive vs issue draining final 7 units -> serialized cleanly.
            await using (var barrier = await HoldAsync(LockPosition, mat.Material))
            {
                var drain = PostIssueAsync(a1, new IssueBody([NonJobLine(mat.Material, "7", "Final issue")]));
                var arch = WriteAsync(approver, HttpMethod.Post, $"{Materials}/{mat.Material}/archive",
                    new { expectedVersion = "0", reason = "Concurrent archive" });
                try { await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2); }
                finally { await barrier.ReleaseAsync(); }
                using var rDrain = await drain;
                using var rArch = await arch;
                await RequireJsonAsync(rDrain, HttpStatusCode.Created);
                Assert.True(rArch.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict);
            }
            await AssertReconciledAsync(database, mat.Material, 0m, 0m, 3, 3);
        }
    }

    private async Task<HeldRow> HoldAsync(string sql, Guid id)
    {
        var conn = new NpgsqlConnection(database.Runtime);
        await conn.OpenAsync();
        var tx = await conn.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(id);
        Assert.Equal(id, await cmd.ExecuteScalarAsync());
        return new HeldRow(conn, tx);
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
        await using var cmd = new NpgsqlCommand(sql, monitor);
        cmd.Parameters.AddWithValue(blockerPid);
        cmd.Parameters.AddWithValue(fragment);
        while (true)
        {
            if (Convert.ToInt64(await cmd.ExecuteScalarAsync(timeout.Token)) >= minimum) return;
            await Task.Delay(20, timeout.Token);
        }
    }

    private sealed class HeldRow(NpgsqlConnection conn, NpgsqlTransaction tx) : IAsyncDisposable
    {
        public int Pid { get; } = conn.ProcessID;
        public Task ReleaseAsync() => tx.RollbackAsync();
        public async ValueTask DisposeAsync() { await tx.DisposeAsync(); await conn.DisposeAsync(); }
    }
}
