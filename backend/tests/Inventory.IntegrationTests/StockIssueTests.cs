using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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

public sealed class StockIssueTests(AuthenticationDatabaseFixture database)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    internal const string Issues = Stock + "/issues";

    internal sealed record IssueAlloc(Guid ReservationId, string Quantity, string ExpectedReservationVersion);
    internal sealed record IssueLine(
        string Kind,
        Guid MaterialId,
        string Quantity,
        Guid? JobId = null,
        string? ExpectedJobVersion = null,
        string? ExpectedApprovedRevision = null,
        Guid? RequirementId = null,
        IssueAlloc[]? Allocations = null,
        string? Purpose = null,
        string? ExpectedStockVersion = null);
    internal sealed record IssueBody(IssueLine[] Lines, DateOnly? EffectiveDate = null, string? Reference = null, string? Notes = null);

    internal static Task<HttpResponseMessage> PostIssueAsync(SignedIn actor, object body, Guid? key = null, bool omitKey = false) =>
        WriteAsync(actor, HttpMethod.Post, Issues, body, key, omitKey: omitKey);

    internal static async Task<JsonElement> PostIssueOkAsync(SignedIn actor, IssueBody body, Guid? key = null)
    {
        using var resp = await PostIssueAsync(actor, body, key);
        var json = await RequireJsonAsync(resp, HttpStatusCode.Created);
        Assert.Equal($"{Postings}/{PostingId(json)}", resp.Headers.Location?.OriginalString);
        return json;
    }

    internal static IssueLine ReservedLine(Guid jobId, Guid reqId, Guid matId, string qty, params IssueAlloc[] allocs) =>
        new("reserved", matId, qty, jobId, "1", "2", reqId, allocs);

    internal static IssueLine UnreservedJobLine(Guid jobId, Guid reqId, Guid matId, string qty, string? stockVer = null) =>
        new("unreservedJob", matId, qty, jobId, "1", "2", reqId, ExpectedStockVersion: stockVer);

    internal static IssueLine NonJobLine(Guid matId, string qty, string purpose, string? stockVer = null) =>
        new("unreservedNonJob", matId, qty, Purpose: purpose, ExpectedStockVersion: stockVer);

    [Fact]
    public async Task ScenarioA_ReservedIssuesSupportSingleSplitAndSameReservationAcrossLines()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        // Open 0 -> activate req=12 -> receive 10 -> reserve 3 (res1) + 3 (res2).
        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "12")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(manager, jobId, signOffReference: null);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var res1 = Assert.Single((await ReserveOkAsync(manager, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        await AssertReconciledAsync(database, mat.Material, 10m, 3m, physicalVersion: 1, version: 3);

        // Single reserved issue of 2 from res1 -> H=8, R=1, A=7; physicalVersion 1->2, version 3->4.
        var key1 = Guid.NewGuid();
        var issued1 = await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(jobId, reqId, mat.Material, "2", new IssueAlloc(res1, "2", "0"))],
            Reference: "ISS-SYN-001", Notes: "Stage 1 fabrication"), key1);
        Assert.Equal("ISS-SYN-001", issued1.GetProperty("reference").GetString());
        var line1 = Assert.Single(issued1.GetProperty("lines").EnumerateArray());
        var mov1 = line1.GetProperty("movementId").GetGuid();
        Assert.Equal("reserved", line1.GetProperty("kind").GetString());
        Assert.Equal("2", line1.GetProperty("issuedQuantity").GetString());
        Assert.Equal("-2", line1.GetProperty("quantityDelta").GetString());
        Assert.Equal("2", line1.GetProperty("requirementEffectiveNetIssued").GetString());
        Assert.Equal("1", line1.GetProperty("requirementOutstandingReserved").GetString());
        Assert.Equal("9", line1.GetProperty("requirementRemainingUnallocated").GetString());
        var cons1 = Assert.Single(issued1.GetProperty("consumedReservations").EnumerateArray());
        Assert.Equal(res1, cons1.GetProperty("reservationId").GetGuid());
        Assert.Equal(mov1, cons1.GetProperty("movementId").GetGuid());
        Assert.Equal("2", cons1.GetProperty("consumedQuantity").GetString());
        Assert.Equal("3", cons1.GetProperty("previousRemainingQuantity").GetString());
        Assert.Equal("1", cons1.GetProperty("remainingQuantity").GetString());
        Assert.Equal("1", cons1.GetProperty("reservationVersion").GetString());
        await AssertReconciledAsync(database, mat.Material, 8m, 1m, physicalVersion: 2, version: 4);

        // Audit + receipt + event evidence check.
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT EXISTS (
                SELECT 1
                FROM control.operation_receipts r
                JOIN control.audit_events a ON a.operation_receipt_id = r.id
                JOIN ims.stock_postings p ON p.operation_receipt_id = r.id
                JOIN ims.stock_movements m ON m.posting_id = p.id
                JOIN ims.reservation_events e ON e.issue_movement_id = m.id
                WHERE r.client_operation_id = $1 AND r.action = 'PostStockIssue' AND r.committed_at IS NOT NULL
                  AND a.scope = 'business' AND a.action = 'PostStockIssue'
                  AND p.issue_reference = 'ISS-SYN-001' AND p.delivery_reference IS NULL
                  AND m.id = $2 AND m.issue_source = 'reserved' AND m.quantity_delta = -2
                  AND e.kind = 'consumed' AND e.quantity = 2 AND e.reservation_id = $3
            )
            """, key1, mov1, res1));

        // Multi-reservation split in ONE line: reserve res2=3 (H=8, R=4, A=4, ver=5), then issue 3 (1 from res1 + 2 from res2).
        var res2 = Assert.Single((await ReserveOkAsync(manager, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        var split = await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(jobId, reqId, mat.Material, "3",
                new IssueAlloc(res1, "1", "1"),
                new IssueAlloc(res2, "2", "0"))]));
        Assert.Equal(2, split.GetProperty("consumedReservations").GetArrayLength());
        await AssertReconciledAsync(database, mat.Material, 5m, 1m, physicalVersion: 3, version: 6);
        // Exhausted res1 retained as history with remaining=0 and consumedQuantity=3.
        var resRead = await ReadReservationsAsync(manager, jobId);
        var res1Row = Assert.Single(resRead.GetProperty("reservations").GetProperty("items").EnumerateArray(),
            r => r.GetProperty("id").GetGuid() == res1);
        Assert.Equal("0", res1Row.GetProperty("remainingQuantity").GetString());
        Assert.Equal("3", res1Row.GetProperty("consumedQuantity").GetString());
        var evs = await ReadEventsAsync(manager, jobId, res1);
        var evArr = evs.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, evArr.Length);
        Assert.Equal("allocated", evArr[0].GetProperty("kind").GetString());
        Assert.Equal("consumed", evArr[1].GetProperty("kind").GetString());
        Assert.Equal(mov1, evArr[1].GetProperty("issueMovementId").GetGuid());
        Assert.Equal("consumed", evArr[2].GetProperty("kind").GetString());

        // TWO separate reserved lines consuming the SAME reservation (res3=4) in ONE posting: res3.version advances 0 -> 1 ONCE!
        var res3 = Assert.Single((await ReserveOkAsync(manager, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "4")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        var sameRes = await PostIssueOkAsync(manager, new IssueBody(
        [
            ReservedLine(jobId, reqId, mat.Material, "1", new IssueAlloc(res3, "1", "0")),
            ReservedLine(jobId, reqId, mat.Material, "3", new IssueAlloc(res3, "3", "0"))
        ]));
        Assert.Equal(2, sameRes.GetProperty("lines").GetArrayLength());
        Assert.Equal(2, sameRes.GetProperty("consumedReservations").GetArrayLength());
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT version FROM ims.reservations WHERE id = $1", res3));
        Assert.Equal(0m, await database.ReadScalarAsMigratorAsync<decimal>(
            "SELECT remaining_quantity FROM ims.reservations WHERE id = $1", res3));
        await AssertReconciledAsync(database, mat.Material, 1m, 1m, physicalVersion: 4, version: 8);
    }

    [Fact]
    public async Task ScenarioBCDE_UnreservedJobMixedNonJobAndEffectiveNetIssuedCapacity()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        // Scenario B & C: H=10, R=3, A=7, Q=10.
        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "10")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(manager, jobId, signOffReference: null);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var resId = Assert.Single((await ReserveOkAsync(manager, jobId,
            new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        // Unreserved job issue 2 -> H=8, R=3, A=5, I=2, 0 consumed events.
        var unres = await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(jobId, reqId, mat.Material, "2")]));
        Assert.Empty(unres.GetProperty("consumedReservations").EnumerateArray());
        Assert.Equal("unreservedJob", Assert.Single(unres.GetProperty("lines").EnumerateArray()).GetProperty("kind").GetString());
        await AssertReconciledAsync(database, mat.Material, 8m, 3m, physicalVersion: 2, version: 4);

        // Mixed posting: 3 reserved + 2 unreservedJob -> H=3, R=0, A=3, I=7; BOTH physicalVersion & version advance ONCE!
        var mixed = await PostIssueOkAsync(manager, new IssueBody(
        [
            ReservedLine(jobId, reqId, mat.Material, "3", new IssueAlloc(resId, "3", "0")),
            UnreservedJobLine(jobId, reqId, mat.Material, "2")
        ], Reference: "MIX-001"));
        var mixedLines = mixed.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(2, mixedLines.Length);
        Assert.Equal(1, mixedLines[0].GetProperty("lineNo").GetInt32());
        Assert.Equal("reserved", mixedLines[0].GetProperty("kind").GetString());
        Assert.Equal(2, mixedLines[1].GetProperty("lineNo").GetInt32());
        Assert.Equal("unreservedJob", mixedLines[1].GetProperty("kind").GetString());
        Assert.Single(mixed.GetProperty("consumedReservations").EnumerateArray());
        await AssertReconciledAsync(database, mat.Material, 3m, 0m, physicalVersion: 3, version: 5);

        // Scenario E: Q=10, I=4, S=5 (U=1).
        var capMat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var capJob = await CreateDraftAsync(manager, NewDraft(new DraftLine(capMat.Material, "10")));
        var otherJob = await CreateDraftAsync(manager, NewDraft(new DraftLine(capMat.Material, "5")));
        var capJobId = JobId(capJob);
        var capReqId = Id(LineFor(Snapshot(capJob), capMat.Material));
        var otherJobId = JobId(otherJob);
        var otherReqId = Id(LineFor(Snapshot(otherJob), capMat.Material));
        await ActivateFromPreviewAsync(manager, capJobId, signOffReference: null);
        await ActivateFromPreviewAsync(manager, otherJobId, signOffReference: null);
        await PostResultAsync(manager, Delivery(capMat, "20"));
        await ReserveOkAsync(manager, capJobId, new ReserveBody("1", "2", [new ReserveLine(capReqId, capMat.Material, "5")]));
        var otherRes = Assert.Single((await ReserveOkAsync(manager, otherJobId,
            new ReserveBody("1", "2", [new ReserveLine(otherReqId, capMat.Material, "2")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(capJobId, capReqId, capMat.Material, "4")]));

        // U = 10 - 4 - 5 = 1: reject unreserved issue 2, accept 1 -> I=5, S=5, U=0.
        using (var over = await PostIssueAsync(manager, new IssueBody([UnreservedJobLine(capJobId, capReqId, capMat.Material, "2")])))
            await AssertProblemAsync(over, HttpStatusCode.Conflict, "job.requirementConflict");
        await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(capJobId, capReqId, capMat.Material, "1")]));

        // Both ReserveJobStock and ReallocateJobStock now respect real EffectiveNetIssued = 5 (I + S = 10 == Q)!
        using (var resOver = await ReserveAsync(manager, capJobId, new ReserveBody("1", "2", [new ReserveLine(capReqId, capMat.Material, "1")])))
            await AssertProblemAsync(resOver, HttpStatusCode.Conflict, "job.requirementConflict");
        using (var reallocOver = await ReallocateAsync(manager, new ReallocateBody(otherJobId, "1", capJobId, "1", "2", "Over capacity",
            [new ReallocateLine(otherRes, otherReqId, capReqId, capMat.Material, "1", "0")])))
            await AssertProblemAsync(reallocOver, HttpStatusCode.Conflict, "job.requirementConflict");

        var summary = Assert.Single((await ReadReservationsAsync(manager, capJobId)).GetProperty("requirements").EnumerateArray());
        Assert.Equal("10", summary.GetProperty("approvedQuantity").GetString());
        Assert.Equal("5", summary.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("5", summary.GetProperty("allocatedTotal").GetString());
        Assert.Equal("0", summary.GetProperty("releasedTotal").GetString());
        Assert.Equal("0", summary.GetProperty("consumedTotal").GetString());
        Assert.Equal("5", summary.GetProperty("outstandingReserved").GetString());
        Assert.Equal("0", summary.GetProperty("unallocatedDemand").GetString());
        Assert.Equal("0", summary.GetProperty("shortage").GetString());

        // Scenario D: Non-job issue works even without jobs.read!
        var njMat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var njJob = await CreateDraftAsync(manager, NewDraft(new DraftLine(njMat.Material, "3")));
        var njJobId = JobId(njJob);
        var njReqId = Id(LineFor(Snapshot(njJob), njMat.Material));
        await ActivateFromPreviewAsync(manager, njJobId, signOffReference: null);
        await PostResultAsync(manager, Delivery(njMat, "10"));
        await ReserveOkAsync(manager, njJobId, new ReserveBody("1", "2", [new ReserveLine(njReqId, njMat.Material, "3")]));

        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.read'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            var njKey = Guid.NewGuid();
            var njBody = new IssueBody([NonJobLine(njMat.Material, "4", "Workshop press maintenance")], Reference: "MNT-004");
            var njJson = await PostIssueOkAsync(manager, njBody, njKey);
            Assert.Empty(njJson.GetProperty("affectedJobs").EnumerateArray());
            await AssertReconciledAsync(database, njMat.Material, 6m, 3m, physicalVersion: 2, version: 4);
            var njPosting = await GetAsync(manager, $"{Postings}/{PostingId(njJson)}");
            Assert.Equal("MNT-004", njPosting.GetProperty("issueReference").GetString());
            // Replay and recovery succeed for pure non-job without jobs.read.
            using (var rep = await PostIssueAsync(manager, njBody, njKey))
                await RequireJsonAsync(rep, HttpStatusCode.Created);
            await GetAsync(manager, Operations + njKey);
            // Job-linked issue rejected 403 without jobs.read.
            using var jobDenied = await PostIssueAsync(manager, new IssueBody([UnreservedJobLine(njJobId, njReqId, njMat.Material, "1")]));
            await AssertProblemAsync(jobDenied, HttpStatusCode.Forbidden, "auth.forbidden");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.read' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    [Fact]
    public async Task ScenarioF_RejectsInvalidSourcesPrecisionDatesVersionsAndForeignReservationWithoutLockingForeignJob()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var countMat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var lenMat = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var pendingMat = await CreateItemAsync(manager, 0);
        var archivedMat = await EstablishWithReceiptAsync(manager, approver, 0, "0");

        var draftJob = await CreateDraftAsync(manager, NewDraft(new DraftLine(countMat.Material, "5")));
        var draftId = JobId(draftJob);
        var draftReq = Id(LineFor(Snapshot(draftJob), countMat.Material));

        var jobA = await CreateDraftAsync(manager, NewDraft(new DraftLine(countMat.Material, "8"), new DraftLine(lenMat.Material, "5.00")));
        var jobAId = JobId(jobA);
        var reqACount = Id(LineFor(Snapshot(jobA), countMat.Material));
        var reqALen = Id(LineFor(Snapshot(jobA), lenMat.Material));
        await ActivateFromPreviewAsync(manager, jobAId, signOffReference: null);

        var jobB = await CreateDraftAsync(manager, NewDraft(new DraftLine(countMat.Material, "5")));
        var jobBId = JobId(jobB);
        var reqBCount = Id(LineFor(Snapshot(jobB), countMat.Material));
        await ActivateFromPreviewAsync(manager, jobBId, signOffReference: null);

        await PostResultAsync(manager, Delivery(countMat, "10"));
        await PostResultAsync(manager, Delivery(lenMat, "4.00"));
        using (var arch = await WriteAsync(manager, HttpMethod.Post, $"{Materials}/{archivedMat.Material}/archive",
            new { expectedVersion = "0", reason = "Retire synthetic item" }))
            await RequireJsonAsync(arch, HttpStatusCode.OK);

        var resA = Assert.Single((await ReserveOkAsync(manager, jobAId,
            new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "2")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        var resB = Assert.Single((await ReserveOkAsync(manager, jobBId,
            new ReserveBody("1", "2", [new ReserveLine(reqBCount, countMat.Material, "3")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        // Hold FOR UPDATE on foreign jobB while jobA tries to consume resB -> proves jobB is NOT locked!
        await using (var foreignConn = new NpgsqlConnection(database.Runtime))
        {
            await foreignConn.OpenAsync();
            await using var foreignTx = await foreignConn.BeginTransactionAsync();
            await using (var lockCmd = new NpgsqlCommand("SELECT id FROM ims.jobs WHERE id = $1 FOR UPDATE", foreignConn, foreignTx))
            {
                lockCmd.Parameters.AddWithValue(jobBId);
                await lockCmd.ExecuteScalarAsync();
            }
            var fkKey = Guid.NewGuid();
            using var foreignResp = await PostIssueAsync(manager, new IssueBody(
                [ReservedLine(jobAId, reqACount, countMat.Material, "1", new IssueAlloc(resB, "1", "0"))]), fkKey);
            await AssertProblemAsync(foreignResp, HttpStatusCode.Conflict, "stock.reservationConflict");
            await AssertNoReceiptAsync(database, fkKey);
            await foreignTx.RollbackAsync();
        }

        // Exhaust a small reservation to verify exhausted rejection.
        var exhaustRes = Assert.Single((await ReserveOkAsync(manager, jobAId,
            new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "1")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        await PostIssueOkAsync(manager, new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "1", new IssueAlloc(exhaustRes, "1", "0"))]));
        // Now countMat: H=9, R=5 (resA=2, resB=3), A=4, phys=2, ver=6.

        var wrongDate = new DateOnly(2020, 1, 1);
        foreach (var (body, status, code) in new (object, HttpStatusCode, string)[]
        {
            (new IssueBody([UnreservedJobLine(draftId, draftReq, countMat.Material, "1")]), HttpStatusCode.Conflict, "job.invalidState"),
            (new IssueBody([ReservedLine(jobAId, reqBCount, countMat.Material, "1", new IssueAlloc(resA, "1", "0"))]), HttpStatusCode.Conflict, "job.requirementConflict"),
            (new IssueBody([ReservedLine(jobAId, reqACount, lenMat.Material, "1.00", new IssueAlloc(resA, "1.00", "0"))]), HttpStatusCode.Conflict, "job.requirementConflict"),
            (new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "1", new IssueAlloc(Guid.NewGuid(), "1", "0"))]), HttpStatusCode.NotFound, "resource.notFound"),
            (new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "1", new IssueAlloc(exhaustRes, "1", "1"))]), HttpStatusCode.Conflict, "stock.reservationConflict"),
            (new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "3", new IssueAlloc(resA, "3", "0"))]), HttpStatusCode.Conflict, "stock.reservationConflict"),
            (new IssueBody([UnreservedJobLine(jobAId, reqACount, countMat.Material, "5")]), HttpStatusCode.Conflict, "stock.insufficientAvailable"),
            // Cumulative across two unreserved lines exceeds A=4.
            (new IssueBody([UnreservedJobLine(jobAId, reqACount, countMat.Material, "3"), NonJobLine(countMat.Material, "2", "Tooling")]), HttpStatusCode.Conflict, "stock.insufficientAvailable"),
            (new IssueBody([NonJobLine(pendingMat.Material, "1", "Pending test")]), HttpStatusCode.Conflict, "stock.openingRequired"),
            (new IssueBody([NonJobLine(archivedMat.Material, "1", "Archived test")]), HttpStatusCode.Conflict, "stock.materialInactive"),
            (new IssueBody([NonJobLine(countMat.Material, "1.0", "Bad scale")]), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "1", new IssueAlloc(resA, "1.0", "0"))]), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (new IssueBody([NonJobLine(countMat.Material, "1", "   ")]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new IssueBody([NonJobLine(countMat.Material, "1", "---!!!")]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            // Ambiguous field combinations
            (new IssueBody([new IssueLine("reserved", countMat.Material, "1", jobAId, "1", "2", reqACount, [new IssueAlloc(resA, "1", "0")], Purpose: "Forbidden")]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new IssueBody([new IssueLine("unreservedJob", countMat.Material, "1", jobAId, "1", "2", reqACount, Allocations: [new IssueAlloc(resA, "1", "0")])]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new IssueBody([new IssueLine("unreservedNonJob", countMat.Material, "1", JobId: jobAId, Purpose: "Forbidden job")]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            // Mismatched allocation sum & duplicate reservation
            (new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "2", new IssueAlloc(resA, "1", "0"))]), HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "2", new IssueAlloc(resA, "1", "0"), new IssueAlloc(resA, "1", "0"))]), HttpStatusCode.UnprocessableEntity, "stock.duplicateReservation"),
            // Wrong effective date & stale versions & extra field
            (new IssueBody([NonJobLine(countMat.Material, "1", "Wrong date")], EffectiveDate: wrongDate), HttpStatusCode.UnprocessableEntity, "date.invalid"),
            (new IssueBody([new IssueLine("unreservedJob", countMat.Material, "1", jobAId, "99", "2", reqACount)]), HttpStatusCode.Conflict, "resource.staleVersion"),
            (new IssueBody([new IssueLine("unreservedJob", countMat.Material, "1", jobAId, "1", "99", reqACount)]), HttpStatusCode.Conflict, "resource.staleVersion"),
            (new IssueBody([ReservedLine(jobAId, reqACount, countMat.Material, "1", new IssueAlloc(resA, "1", "9"))]), HttpStatusCode.Conflict, "resource.staleVersion"),
            (new IssueBody([NonJobLine(countMat.Material, "1", "Stale stock", stockVer: "99")]), HttpStatusCode.Conflict, "resource.staleVersion"),
            (new { lines = new[] { NonJobLine(countMat.Material, "1", "Extra field") }, extra = true }, HttpStatusCode.BadRequest, "request.invalid")
        })
        {
            var badKey = Guid.NewGuid();
            using var resp = await PostIssueAsync(manager, body, badKey);
            await AssertProblemAsync(resp, status, code);
            await AssertNoReceiptAsync(database, badKey);
        }

        // Terminal job states deny issues.
        await database.ExecuteAsMigratorAsync("UPDATE ims.jobs SET status = 'completed', version = version + 1 WHERE id = $1", jobAId);
        using (var r = await PostIssueAsync(manager, new IssueBody([new IssueLine("unreservedJob", countMat.Material, "1", jobAId, "2", "2", reqACount)])))
            await AssertProblemAsync(r, HttpStatusCode.Conflict, "job.invalidState");

        await database.ExecuteAsMigratorAsync("UPDATE ims.jobs SET status = 'cancelled', version = version + 1 WHERE id = $1", jobBId);
        using (var r = await PostIssueAsync(manager, new IssueBody([new IssueLine("unreservedJob", countMat.Material, "1", jobBId, "2", "2", reqBCount)])))
            await AssertProblemAsync(r, HttpStatusCode.Conflict, "job.invalidState");

        await AssertReconciledAsync(database, countMat.Material, 9m, 5m, physicalVersion: 2, version: 6);
        await AssertReconciledAsync(database, lenMat.Material, 4.00m, 0m, physicalVersion: 1, version: 2);
    }

    [Fact]
    public async Task HistoryFilterRedactionAuthReplayAcrossMidnightAndRevocationWorkSafely()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 6, 18, 29, 55, TimeSpan.Zero));
        Guid jobId, reqId, resId, mixedPostingId, purePostingId;
        var omittedKey = Guid.NewGuid();
        var explicitDateKey = Guid.NewGuid();
        var pureNonJobKey = Guid.NewGuid();
        string omittedRaw, explicitRaw;
        IssueBody omittedBody, explicitBody, pureBody;
        StaffFixture managerStaff;
        Item mat;

        await using (var host = database.CreateHost(clock))
        {
            using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
            using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
            using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
            using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
            using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
            using var anon = host.CreateClient();
            managerStaff = manager.Staff;

            mat = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
            var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "10.00")));
            jobId = JobId(draft);
            reqId = Id(LineFor(Snapshot(draft), mat.Material));
            await ActivateFromPreviewAsync(manager, jobId, signOffReference: null);
            await PostResultAsync(manager, Delivery(mat, "20.00"));
            resId = Assert.Single((await ReserveOkAsync(manager, jobId,
                new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "5.00")])))
                .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

            // Auth, CSRF, key checks.
            var sample = new IssueBody([NonJobLine(mat.Material, "1.00", "Maintenance")]);
            using (var r = await anon.PostAsJsonAsync(Issues, sample))
                await AssertProblemAsync(r, HttpStatusCode.Unauthorized, "auth.required");
            using (var r = await manager.Client.PostAsJsonAsync(Issues, sample))
                await AssertProblemAsync(r, HttpStatusCode.BadRequest, "csrf.invalid");
            using (var r = await PostIssueAsync(manager, sample, omitKey: true))
                await AssertProblemAsync(r, HttpStatusCode.BadRequest, "operation.keyRequired");
            using (var r = await PostIssueAsync(manager, sample, Guid.Empty))
                await AssertProblemAsync(r, HttpStatusCode.BadRequest, "operation.invalidKey");
            foreach (var denied in new[] { viewer, operational, admin })
            {
                using var r = await PostIssueAsync(denied, sample);
                await AssertProblemAsync(r, HttpStatusCode.Forbidden, "auth.forbidden");
            }

            // Commit mixed job+non-job issue (omitted effectiveDate) & explicit Colombo date issue before midnight.
            omittedBody = new IssueBody(
            [
                ReservedLine(jobId, reqId, mat.Material, "2.50", new IssueAlloc(resId, "2.50", "0")),
                NonJobLine(mat.Material, "1.00", "Shop consumable")
            ], Reference: "JOB-MIX-REF");
            var omittedJson = await PostIssueOkAsync(manager, omittedBody, omittedKey);
            Assert.Equal("2026-12-06", omittedJson.GetProperty("effectiveDate").GetString());
            omittedRaw = omittedJson.GetRawText();
            mixedPostingId = PostingId(omittedJson);

            explicitBody = new IssueBody([UnreservedJobLine(jobId, reqId, mat.Material, "1.50")],
                EffectiveDate: new DateOnly(2026, 12, 6), Reference: "EXP-DATE-REF");
            var explicitJson = await PostIssueOkAsync(manager, explicitBody, explicitDateKey);
            explicitRaw = explicitJson.GetRawText();

            pureBody = new IssueBody([NonJobLine(mat.Material, "1.00", "Pure bench repair")], Reference: "PURE-NJ-REF");
            purePostingId = PostingId(await PostIssueOkAsync(manager, pureBody, pureNonJobKey));

            // Key conflict checks & cross-actor recovery 404.
            using (var r = await PostIssueAsync(manager, explicitBody with { Reference = "OTHER" }, explicitDateKey))
                await AssertProblemAsync(r, HttpStatusCode.Conflict, "operation.keyConflict");
            using (var r = await PostAsync(manager, Delivery(mat, "1.00"), explicitDateKey))
                await AssertProblemAsync(r, HttpStatusCode.Conflict, "operation.keyConflict");
            using (var r = await approver.Client.GetAsync(Operations + omittedKey))
                await AssertProblemAsync(r, HttpStatusCode.NotFound, "resource.notFound");

            // Filtered movement history with jobs.read shows only the 2 job-linked movements.
            var byJob = await GetAsync(viewer, $"{Movements}?jobId={jobId}");
            Assert.Equal(2, byJob.GetProperty("totalCount").GetInt32());
            var resMov = Assert.Single(Items(byJob), m => m.GetProperty("issueSource").GetString() == "reserved");
            Assert.Equal(jobId, resMov.GetProperty("jobId").GetGuid());
            Assert.Equal(reqId, resMov.GetProperty("requirementId").GetGuid());
            Assert.NotEqual(JsonValueKind.Null, resMov.GetProperty("jobCardReference").ValueKind);
            Assert.Single(resMov.GetProperty("consumedReservations").EnumerateArray());

            // Advance past Colombo midnight + post receipt + release remaining reservation.
            clock.Advance(TimeSpan.FromSeconds(10));
            await PostResultAsync(manager, Delivery(mat, "5.00"));
            await ReleaseOkAsync(manager, jobId, new ReleaseBody("1", "Release remainder",
                [new ReleaseLine(resId, reqId, mat.Material, "2.50", "1")]));
        }

        // Restart host & verify replay of BOTH omitted and explicit pre-midnight effectiveDate!
        await using var restarted = database.CreateHost(clock);
        using var renewed = await SignInAsync(restarted, StaffRoles.FactoryManager, managerStaff);

        using (var r1 = await PostIssueAsync(renewed, omittedBody, omittedKey))
        {
            Assert.Equal("true", Assert.Single(r1.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(omittedRaw, (await RequireJsonAsync(r1, HttpStatusCode.Created)).GetRawText());
        }
        using (var r2 = await PostIssueAsync(renewed, explicitBody, explicitDateKey))
        {
            Assert.Equal("true", Assert.Single(r2.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(explicitRaw, (await RequireJsonAsync(r2, HttpStatusCode.Created)).GetRawText());
        }

        // Revoking jobs.read: redacts job fields & job-bearing posting issueReference, keeps pure non-job reference,
        // rejects ?jobId filter (403), denies job-linked replay (403) & recovery (404), allows pure non-job replay & recovery!
        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.read'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            using (var filterDenied = await renewed.Client.GetAsync($"{Movements}?jobId={jobId}"))
                await AssertProblemAsync(filterDenied, HttpStatusCode.Forbidden, "auth.forbidden");

            var redactedMixed = await GetAsync(renewed, $"{Postings}/{mixedPostingId}");
            Assert.Equal(JsonValueKind.Null, redactedMixed.GetProperty("issueReference").ValueKind);
            foreach (var m in redactedMixed.GetProperty("movements").EnumerateArray())
            {
                Assert.Equal(JsonValueKind.Null, m.GetProperty("jobId").ValueKind);
                Assert.Equal(JsonValueKind.Null, m.GetProperty("requirementId").ValueKind);
                Assert.Equal(JsonValueKind.Null, m.GetProperty("jobCardReference").ValueKind);
                Assert.Equal(JsonValueKind.Null, m.GetProperty("consumedReservations").ValueKind);
            }

            var visiblePure = await GetAsync(renewed, $"{Postings}/{purePostingId}");
            Assert.Equal("PURE-NJ-REF", visiblePure.GetProperty("issueReference").GetString());

            using (var repDenied = await PostIssueAsync(renewed, omittedBody, omittedKey))
                await AssertProblemAsync(repDenied, HttpStatusCode.Forbidden, "auth.forbidden");
            using (var recDenied = await renewed.Client.GetAsync(Operations + omittedKey))
                await AssertProblemAsync(recDenied, HttpStatusCode.NotFound, "resource.notFound");

            using (var repPure = await PostIssueAsync(renewed, pureBody, pureNonJobKey))
                await RequireJsonAsync(repPure, HttpStatusCode.Created);
            await GetAsync(renewed, Operations + pureNonJobKey);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.read' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset current = start;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan delta) => current += delta;
    }
}
