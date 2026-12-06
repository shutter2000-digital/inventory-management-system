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
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobReservationConcurrencyTests(AuthenticationDatabaseFixture database)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string LockPosition = "SELECT material_id FROM ims.stock_positions WHERE material_id = $1 FOR NO KEY UPDATE";
    private const string LockJob = "SELECT id FROM ims.jobs WHERE id = $1 FOR NO KEY UPDATE";
    private const string LockAccount = "SELECT id FROM identity.users WHERE id = $1 FOR NO KEY UPDATE";

    [Fact]
    public async Task TwoJobsCompetingForTenUnitsCannotReserveThirteen()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a.Staff);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "10");
        var draftA = await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "10")));
        var draftB = await CreateDraftAsync(b, NewDraft(new DraftLine(mat.Material, "10")));
        var jobA = JobId(draftA);
        var jobB = JobId(draftB);
        var reqA = Id(LineFor(Snapshot(draftA), mat.Material));
        var reqB = Id(LineFor(Snapshot(draftB), mat.Material));
        await ActivateFromPreviewAsync(activator, jobA, _ => "0");
        await ActivateFromPreviewAsync(activator, jobB, _ => "0");

        var keyA = Guid.NewGuid();
        var keyB = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockPosition, mat.Material);
        var taskA = ReserveAsync(a, jobA, new ReserveBody("1", "2", [new ReserveLine(reqA, mat.Material, "7")]), keyA);
        var taskB = ReserveAsync(b, jobB, new ReserveBody("1", "2", [new ReserveLine(reqB, mat.Material, "6")]), keyB);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2);
            await AssertLockedAsync(LockJob, jobA);
            await AssertLockedAsync(LockJob, jobB);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var respA = await taskA;
        using var respB = await taskB;
        var winner = Assert.Single(new[] { respA, respB }, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(new[] { respA, respB }, r => r.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "stock.insufficientAvailable");

        var winnerIsA = ReferenceEquals(winner, respA);
        await AssertReconciledAsync(database, mat.Material, 10m, winnerIsA ? 7m : 6m, physicalVersion: 1, version: 2);
        await AssertNoReceiptAsync(database, winnerIsA ? keyB : keyA);
    }

    [Fact]
    public async Task ConcurrentInitialActivationPlansRejectStaleSecondPlanWithoutSilentlyChangingAllocation()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var setupManager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var setupApprover = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var actorA = await SignInAsync(candidate, StaffRoles.FactoryManager, setupManager.Staff);
        using var actorB = await SignInAsync(candidate, StaffRoles.ManagementApprover, setupApprover.Staff);

        var mat = await EstablishWithReceiptAsync(setupManager, setupApprover, 0, "10");
        var jobA = JobId(await CreateDraftAsync(setupManager, NewDraft(new DraftLine(mat.Material, "7"))));
        var jobB = JobId(await CreateDraftAsync(setupApprover, NewDraft(new DraftLine(mat.Material, "6"))));
        var planA = BuildPlanFromPreview(await PreviewAsync(actorA, jobA));
        var planB = BuildPlanFromPreview(await PreviewAsync(actorB, jobB));
        var keyA = Guid.NewGuid();
        var keyB = Guid.NewGuid();

        await using var barrier = await HoldAsync(LockPosition, mat.Material);
        var taskA = CallCandidateActivateAsync(actorA, jobA, planA, keyA);
        var taskB = CallCandidateActivateAsync(actorB, jobB, planB, keyB);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var respA = await taskA;
        using var respB = await taskB;
        var winner = Assert.Single(new[] { respA, respB }, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(new[] { respA, respB }, r => r.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "job.staleAllocationPlan");

        var winnerIsA = ReferenceEquals(winner, respA);
        var loserJob = winnerIsA ? jobB : jobA;
        Assert.Equal("draft", Summary(await GetAsync(setupManager, $"{Jobs}/{loserJob}")).GetProperty("status").GetString());
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.reservations WHERE job_id = $1", loserJob));
        await AssertReconciledAsync(database, mat.Material, 10m, winnerIsA ? 7m : 6m, physicalVersion: 1, version: 2);
        await AssertNoReceiptAsync(database, winnerIsA ? keyB : keyA);
    }

    [Fact]
    public async Task ConcurrentReserveAgainstOneRequirementNeverExceedsApprovedDemand()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a.Staff);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "20");
        var draft = await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "10")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");

        var key1 = Guid.NewGuid();
        var key2 = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockJob, jobId);
        var task1 = ReserveAsync(a, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "7")]), key1);
        var task2 = ReserveAsync(b, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "6")]), key2);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var r1 = await task1;
        using var r2 = await task2;
        var winner = Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Created);
        var loser = Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(loser, HttpStatusCode.Conflict, "job.requirementConflict");
        await AssertReconciledAsync(database, mat.Material, 20m, ReferenceEquals(winner, r1) ? 7m : 6m, 1, 2);
    }

    [Fact]
    public async Task ConcurrentReleaseAgainstSameReservationCommitsOnceAndRejectsStaleSecond()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a.Staff);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "10");
        var draft = await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "5")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");
        var resId = Assert.Single((await ReserveOkAsync(a, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        await using var barrier = await HoldAsync(LockJob, jobId);
        var t1 = ReleaseAsync(a, jobId, new ReleaseBody("1", "Release A", [new ReleaseLine(resId, reqId, mat.Material, "2", "0")]));
        var t2 = ReleaseAsync(b, jobId, new ReleaseBody("1", "Release B", [new ReleaseLine(resId, reqId, mat.Material, "2", "0")]));
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var r1 = await t1;
        using var r2 = await t2;
        Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.OK);
        var stale = Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "resource.staleVersion");
        await AssertReconciledAsync(database, mat.Material, 10m, 1m, 1, 3);
    }

    [Fact]
    public async Task ConcurrentAllocationAndReleaseOnSameJobSerializeCleanly()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a.Staff);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "10");
        var draft = await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "10")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");
        var resId = Assert.Single((await ReserveOkAsync(a, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "4")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        await using var barrier = await HoldAsync(LockJob, jobId);
        var allocate = ReserveAsync(a, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")]));
        var release = ReleaseAsync(b, jobId, new ReleaseBody("1", "Concurrent partial release",
            [new ReleaseLine(resId, reqId, mat.Material, "2", "0")]));
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var rAlloc = await allocate;
        using var rRel = await release;
        await RequireJsonAsync(rAlloc, HttpStatusCode.Created);
        await RequireJsonAsync(rRel, HttpStatusCode.OK);
        await AssertReconciledAsync(database, mat.Material, 10m, 5m, physicalVersion: 1, version: 4);
    }

    [Fact]
    public async Task ConcurrentArchiveAndReceiptCoordinateWithAllocationWithoutDeadlock()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a.Staff);

        // Receipt (+5) vs allocation (3 of 10) -> H=15, R=3, A=12, physicalVersion=2, version=3.
        var mat = await EstablishWithReceiptAsync(a, b, 0, "10");
        var draft = await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "8")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");

        await using (var barrier = await HoldAsync(LockPosition, mat.Material))
        {
            var reserve = ReserveAsync(a, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")]));
            var receipt = PostAsync(b, Delivery(mat, "5"));
            try
            {
                await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2);
            }
            finally
            {
                await barrier.ReleaseAsync();
            }

            using var rRes = await reserve;
            using var rRec = await receipt;
            await RequireJsonAsync(rRes, HttpStatusCode.Created);
            await RequireJsonAsync(rRec, HttpStatusCode.Created);
        }
        await AssertReconciledAsync(database, mat.Material, 15m, 3m, physicalVersion: 2, version: 3);

        // Archive vs allocation on active job: archive always blocked because of active demand + stock.
        await using (var barrier = await HoldAsync(LockPosition, mat.Material))
        {
            var reserve2 = ReserveAsync(a, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "2")]));
            var archive = WriteAsync(b, HttpMethod.Post, $"{Materials}/{mat.Material}/archive",
                new { expectedVersion = "0", reason = "Concurrent archive attempt" });
            try
            {
                await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2);
            }
            finally
            {
                await barrier.ReleaseAsync();
            }

            using var rRes2 = await reserve2;
            using var rArch = await archive;
            await RequireJsonAsync(rRes2, HttpStatusCode.Created);
            await AssertProblemAsync(rArch, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        }
        await AssertReconciledAsync(database, mat.Material, 15m, 5m, physicalVersion: 2, version: 4);

        // Concurrent archive of zero-stock draft material vs activation candidate: strictly one outcome, no deadlock.
        var zeroMat = await EstablishWithReceiptAsync(a, b, 0, "0");
        var zeroJob = JobId(await CreateDraftAsync(a, NewDraft(new DraftLine(zeroMat.Material, "2"))));
        var zeroPlan = BuildPlanFromPreview(await PreviewAsync(activator, zeroJob));
        await using (var barrier = await HoldAsync(LockPosition, zeroMat.Material))
        {
            var archiveFirst = WriteAsync(b, HttpMethod.Post, $"{Materials}/{zeroMat.Material}/archive",
                new { expectedVersion = "0", reason = "Retire before activation" });
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
            var actSecond = CallCandidateActivateAsync(activator, zeroJob, zeroPlan);
            try
            {
                await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 2);
            }
            finally
            {
                await barrier.ReleaseAsync();
            }

            using var archResp = await archiveFirst;
            using var actResp = await actSecond;
            if (archResp.StatusCode == HttpStatusCode.OK)
                await AssertProblemAsync(actResp, HttpStatusCode.Conflict, "job.materialInactive");
            else
            {
                await AssertProblemAsync(archResp, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
                await RequireJsonAsync(actResp, HttpStatusCode.OK);
            }
        }
    }

    [Fact]
    public async Task CompetingDraftEditAndActivationSerializeAtJobLock()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a.Staff);

        var mat = await EstablishWithReceiptAsync(a, b, 0, "10");
        var extra = await EstablishWithReceiptAsync(a, b, 0, "10");
        var jobId = JobId(await CreateDraftAsync(a, NewDraft(new DraftLine(mat.Material, "5"))));
        var plan = BuildPlanFromPreview(await PreviewAsync(activator, jobId));

        await using var barrier = await HoldAsync(LockJob, jobId);
        var edit = EditAsync(b, jobId, extra.Material, new Edit("4", "0", null));
        var activate = CallCandidateActivateAsync(activator, jobId, plan);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var editResp = await edit;
        using var actResp = await activate;
        Assert.Single(new[] { editResp, actResp }, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(new[] { editResp, actResp }, r => r.StatusCode == HttpStatusCode.Conflict);
        if (ReferenceEquals(loser, actResp))
        {
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "resource.staleVersion");
            await AssertReconciledAsync(database, mat.Material, 10m, 0m, 1, 1);
        }
        else
        {
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "job.draftRequired");
            await AssertReconciledAsync(database, mat.Material, 10m, 5m, 1, 2);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentDuplicateReservationKeysReplayOnceOrConflict(bool conflictPayload)
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a1 = await SignInAsync(host, StaffRoles.FactoryManager);
        using var a2 = await SignInAsync(host, StaffRoles.FactoryManager, a1.Staff);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a1.Staff);

        var mat = await EstablishWithReceiptAsync(a1, approver, 0, "10");
        var draft = await CreateDraftAsync(a1, NewDraft(new DraftLine(mat.Material, "10")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");

        var key = Guid.NewGuid();
        var body1 = new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")]);
        var body2 = conflictPayload ? new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "4")]) : body1;

        await using var barrier = await HoldAsync(LockPosition, mat.Material);
        var first = ReserveAsync(a1, jobId, body1, key);
        Task<HttpResponseMessage> second;
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
            second = ReserveAsync(a2, jobId, body2, key);
            await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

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
        await AssertReconciledAsync(database, mat.Material, 10m, 3m, 1, 2);
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.reservations WHERE job_id = $1", jobId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentDuplicateReleaseReplaysOrConflictsWithoutDoubleRelease(bool conflictPayload)
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a1 = await SignInAsync(host, StaffRoles.FactoryManager);
        using var a2 = await SignInAsync(host, StaffRoles.FactoryManager, a1.Staff);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a1.Staff);

        var mat = await EstablishWithReceiptAsync(a1, approver, 0, "10");
        var draft = await CreateDraftAsync(a1, NewDraft(new DraftLine(mat.Material, "5")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");
        var resId = Assert.Single((await ReserveOkAsync(a1, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "4")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        var key = Guid.NewGuid();
        var body1 = new ReleaseBody("1", "Trim allocation", [new ReleaseLine(resId, reqId, mat.Material, "2", "0")]);
        var body2 = conflictPayload
            ? new ReleaseBody("1", "Trim allocation", [new ReleaseLine(resId, reqId, mat.Material, "1", "0")])
            : body1;

        await using var barrier = await HoldAsync(LockPosition, mat.Material);
        var first = ReleaseAsync(a1, jobId, body1, key);
        Task<HttpResponseMessage> second;
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
            second = ReleaseAsync(a2, jobId, body2, key);
            await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var orig = await first;
        using var dup = await second;
        var origJson = await RequireJsonAsync(orig, HttpStatusCode.OK);
        if (conflictPayload)
            await AssertProblemAsync(dup, HttpStatusCode.Conflict, "operation.keyConflict");
        else
        {
            Assert.Equal("true", Assert.Single(dup.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(origJson.GetRawText(), (await RequireJsonAsync(dup, HttpStatusCode.OK)).GetRawText());
        }
        await AssertReconciledAsync(database, mat.Material, 10m, 2m, 1, 3);
        Assert.Equal(2L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.reservation_events WHERE reservation_id = $1", resId));
    }

    [Fact]
    public async Task ConcurrentOppositeOrderMultiJobReallocationsUseCanonicalUuidOrderWithoutDeadlock()
    {
        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var a = await SignInAsync(host, StaffRoles.FactoryManager);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, a.Staff);

        var mat1 = await EstablishWithReceiptAsync(a, b, 0, "10");
        var mat2 = await EstablishWithReceiptAsync(a, b, 0, "10");
        var draftA = await CreateDraftAsync(a, NewDraft(new DraftLine(mat1.Material, "8"), new DraftLine(mat2.Material, "8")));
        var draftB = await CreateDraftAsync(b, NewDraft(new DraftLine(mat1.Material, "8"), new DraftLine(mat2.Material, "8")));
        var jobA = JobId(draftA);
        var jobB = JobId(draftB);
        var reqA1 = Id(LineFor(Snapshot(draftA), mat1.Material));
        var reqA2 = Id(LineFor(Snapshot(draftA), mat2.Material));
        var reqB1 = Id(LineFor(Snapshot(draftB), mat1.Material));
        var reqB2 = Id(LineFor(Snapshot(draftB), mat2.Material));
        await ActivateFromPreviewAsync(activator, jobA, _ => "0");
        await ActivateFromPreviewAsync(activator, jobB, _ => "0");

        var resA1 = Assert.Single((await ReserveOkAsync(a, jobA,
            new ReserveBody("1", "2", [new ReserveLine(reqA1, mat1.Material, "4")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        var resB2 = Assert.Single((await ReserveOkAsync(b, jobB,
            new ReserveBody("1", "2", [new ReserveLine(reqB2, mat2.Material, "4")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        // Hold the LOWER canonical RFC 4122 UUID job (matching PostgreSQL uuid ORDER BY) so both A->B and B->A wait on the exact same first lock.
        var lowerJob = new StockLockPlan([], [jobA, jobB]).JobIds[0];
        await using var barrier = await HoldAsync(LockJob, lowerJob);
        var moveAB = ReallocateAsync(a, new ReallocateBody(jobA, "1", jobB, "1", "2", "A to B",
            [new ReallocateLine(resA1, reqA1, reqB1, mat1.Material, "2", "0")]));
        var moveBA = ReallocateAsync(b, new ReallocateBody(jobB, "1", jobA, "1", "2", "B to A",
            [new ReallocateLine(resB2, reqB2, reqA2, mat2.Material, "3", "0")]));
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }

        using var rAB = await moveAB;
        using var rBA = await moveBA;
        await RequireJsonAsync(rAB, HttpStatusCode.OK);
        await RequireJsonAsync(rBA, HttpStatusCode.OK);
        await AssertReconciledAsync(database, mat1.Material, 10m, 4m, physicalVersion: 1, version: 3);
        await AssertReconciledAsync(database, mat2.Material, 10m, 4m, physicalVersion: 1, version: 3);
    }

    [Fact]
    public async Task AuthorizationRevocationDuringWaitPreventsReservationAndDotNetUuidOrderMatchesPostgreSql()
    {
        // Confirm StockLockPlan ordering matches PostgreSQL uuid ORDER BY across sign-bit boundary UUIDs.
        Guid[] samples =
        [
            Guid.Parse("ffffffff-ffff-4fff-bfff-ffffffffffff"),
            Guid.Parse("80000000-0000-4000-8000-000000000001"),
            Guid.Parse("7fffffff-ffff-4fff-8fff-ffffffffffff"),
            Guid.Parse("00000000-8000-4000-8000-000000000001"),
            Guid.Parse("00000000-7fff-4000-8000-000000000001"),
            Guid.Parse("00000000-0000-4000-8000-000000000001")
        ];
        await using (var conn = new NpgsqlConnection(database.Runtime))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT id FROM unnest($1::uuid[]) AS id ORDER BY id", conn);
            cmd.Parameters.AddWithValue(samples);
            List<Guid> pgOrder = [];
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) pgOrder.Add(reader.GetGuid(0));
            var plan = new StockLockPlan(samples, samples);
            Assert.Equal(pgOrder, plan.JobIds);
            Assert.Equal(pgOrder, plan.MaterialIds);
        }

        await using var host = database.CreateHost();
        await using var candidate = CreateActivationCandidateHost(database);
        using var actor = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidate, StaffRoles.FactoryManager, actor.Staff);
        var mat = await EstablishWithReceiptAsync(actor, approver, 0, "10");
        var draft = await CreateDraftAsync(actor, NewDraft(new DraftLine(mat.Material, "5")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");

        var key = Guid.NewGuid();
        await using var barrier = await HoldAsync(LockAccount, actor.Staff.Id);
        var pending = ReserveAsync(actor, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "2")]), key);
        try
        {
            await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
            await database.ExecuteAsMigratorAsync("""
                DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.reserve'
                    AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
                """);
        }
        finally
        {
            await barrier.ReleaseAsync();
        }
        try
        {
            using var resp = await pending;
            await AssertProblemAsync(resp, HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertNoReceiptAsync(database, key);
            await AssertReconciledAsync(database, mat.Material, 10m, 0m, 1, 1);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.reserve' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    private async Task<HeldRow> HoldAsync(string sql, Guid id)
    {
        var connection = new NpgsqlConnection(database.Runtime);
        try
        {
            await connection.OpenAsync();
            var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand(sql, connection, transaction);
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

    private async Task AssertLockedAsync(string sql, Guid id)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var unexpected = await HoldAsync(sql + " NOWAIT", id);
        });
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
    }

    private async Task WaitForBlockedAsync(int blockerPid, string queryFragment, long minimum)
    {
        // PostgreSQL exposes pg_stat_activity.query only to the session's own role for non-superusers;
        // check both ims_runtime and ims_migrator (used by the owner-only activation candidate host) without granting extra privileges.
        const string sql = """
            WITH RECURSIVE waits(pid) AS (
                SELECT $1::integer
                UNION
                SELECT activity.pid FROM waits JOIN pg_catalog.pg_stat_activity AS activity
                    ON waits.pid = ANY(pg_catalog.pg_blocking_pids(activity.pid))
                    WHERE activity.datname = current_database()
            )
            SELECT pid FROM waits JOIN pg_catalog.pg_stat_activity USING (pid)
            WHERE pid <> $1 AND strpos(query, $2) > 0
            """;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var runtimeMonitor = new NpgsqlConnection(database.Runtime);
        await using var migrationMonitor = new NpgsqlConnection(database.Migration);
        await runtimeMonitor.OpenAsync(timeout.Token);
        await migrationMonitor.OpenAsync(timeout.Token);
        await using var runtimeCmd = new NpgsqlCommand(sql, runtimeMonitor);
        runtimeCmd.Parameters.AddWithValue(blockerPid);
        runtimeCmd.Parameters.AddWithValue(queryFragment);
        await using var migrationCmd = new NpgsqlCommand(sql, migrationMonitor);
        migrationCmd.Parameters.AddWithValue(blockerPid);
        migrationCmd.Parameters.AddWithValue(queryFragment);
        HashSet<int> blocked = [];
        while (true)
        {
            blocked.Clear();
            await CollectPidsAsync(runtimeCmd, blocked, timeout.Token);
            await CollectPidsAsync(migrationCmd, blocked, timeout.Token);
            if (blocked.Count >= minimum) return;
            await Task.Delay(20, timeout.Token);
        }

        static async Task CollectPidsAsync(NpgsqlCommand command, HashSet<int> pids, CancellationToken ct)
        {
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) pids.Add(reader.GetInt32(0));
        }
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
