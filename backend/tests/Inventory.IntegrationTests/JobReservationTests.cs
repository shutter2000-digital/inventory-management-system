using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobReservationTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task ScenarioA_BasicAllocationAndMultipleReservationsPreservePhysicalStockAndGateOneReads()
    {
        await using var runtimeHost = database.CreateHost();
        await using var candidateHost = CreateActivationCandidateHost(database);
        using var manager = await SignInAsync(runtimeHost, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(runtimeHost, StaffRoles.ManagementApprover);
        using var operational = await SignInAsync(runtimeHost, StaffRoles.OperationalViewer);
        using var activator = await SignInAsync(candidateHost, StaffRoles.FactoryManager, manager.Staff);

        // Establish H = 10 through real independent opening (6) + verified receipt (4), threshold = 7.
        var setup = await CreateOptionsAsync(manager, 0);
        var matJson = await CreateMaterialAsync(manager, new MaterialWrite($"{setup.Prefix}-mot", "Synthetic motor",
            setup.Category, setup.Unit, 0, LowStockThreshold: "7"));
        var motorCode = matJson.GetProperty("code").GetString()!;
        var motor = new Item(Id(matJson), setup.Unit);
        await EstablishAsync(manager, approver, OpeningLine(motor, "6"));
        await PostResultAsync(manager, Delivery(motor, "4"));
        await AssertReconciledAsync(database, motor.Material, onHand: 10m, reserved: 0m, physicalVersion: 2, version: 2);

        // Activate job with deliberate 0 initial allocation to test ordinary allocation H10/R0/A10 -> H10/R3/A7.
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(motor.Material, "8")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), motor.Material));
        await ActivateFromPreviewAsync(activator, jobId, overrideProposed: _ => "0");
        await AssertReconciledAsync(database, motor.Material, onHand: 10m, reserved: 0m, physicalVersion: 2, version: 2);

        var reserveKey = Guid.NewGuid();
        var reserved = await ReserveOkAsync(manager, jobId, new ReserveBody("1", "2",
            [new ReserveLine(reqId, motor.Material, "3", "2")], "Stage 1 shutter assembly"), reserveKey);
        var line = Assert.Single(reserved.GetProperty("reservations").EnumerateArray());
        var firstResId = line.GetProperty("reservationId").GetGuid();
        Assert.Equal("3", line.GetProperty("allocatedQuantity").GetString());
        Assert.Equal("0", line.GetProperty("previousRemainingQuantity").GetString());
        Assert.Equal("3", line.GetProperty("remainingQuantity").GetString());
        Assert.Equal("0", line.GetProperty("reservationVersion").GetString());
        Assert.Equal("allocated", line.GetProperty("eventKind").GetString());
        Assert.Equal("3", line.GetProperty("positionVersion").GetString());
        Assert.Equal("2", line.GetProperty("positionPhysicalVersion").GetString());
        Assert.Equal("5", line.GetProperty("requirementRemainingUnallocated").GetString());

        await AssertReconciledAsync(database, motor.Material, onHand: 10m, reserved: 3m, physicalVersion: 2, version: 3);
        await AssertReservationOperationEvidenceAsync(database, reserveKey, jobId, JobReservationCommands.Reserve, 1, "Stage 1 shutter assembly");
        Assert.Equal(2, (await GetAsync(manager, $"{Movements}?materialId={motor.Material}")).GetProperty("totalCount").GetInt32());

        // Balance reports H=10, R=3, A=7 (low at equality with threshold 7); restricted lookup discloses only A=7.
        var balance = await GetAsync(manager, $"{Balances}/{motor.Material}");
        Assert.Equal("10", balance.GetProperty("onHand").GetString());
        Assert.Equal("3", balance.GetProperty("reserved").GetString());
        Assert.Equal("7", balance.GetProperty("available").GetString());
        Assert.Equal("low", balance.GetProperty("lowStockStatus").GetString());
        Assert.Equal("2", balance.GetProperty("physicalVersion").GetString());
        Assert.Equal("3", balance.GetProperty("version").GetString());

        var lookup = await GetAsync(operational, $"{Stock}/lookup?code={Uri.EscapeDataString(motorCode)}");
        Assert.Equal("7", lookup.GetProperty("available").GetString());
        Assert.False(lookup.TryGetProperty("reserved", out _));
        Assert.False(lookup.TryGetProperty("onHand", out _));

        // Second allocation creates a distinct reservation row without overwriting the first.
        var second = await ReserveOkAsync(manager, jobId, new ReserveBody("1", "2",
            [new ReserveLine(reqId, motor.Material, "2")], "Stage 2 motors"));
        var secondResId = Assert.Single(second.GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        Assert.NotEqual(firstResId, secondResId);
        await AssertReconciledAsync(database, motor.Material, onHand: 10m, reserved: 5m, physicalVersion: 2, version: 4);

        // Receiving stock while reservations exist increases H and A while preserving R.
        await PostResultAsync(manager, Delivery(motor, "4"));
        await AssertReconciledAsync(database, motor.Material, onHand: 14m, reserved: 5m, physicalVersion: 3, version: 5);
        Assert.Equal("9", (await GetAsync(operational, $"{Stock}/lookup?code={Uri.EscapeDataString(motorCode)}")).GetProperty("available").GetString());

        // Job reservation read separates shortage (3) from free stock (9).
        var read = await ReadReservationsAsync(manager, jobId);
        Assert.True(read.GetProperty("hasApprovedRequirements").GetBoolean());
        var commitment = Assert.Single(read.GetProperty("requirements").EnumerateArray());
        Assert.Equal("8", commitment.GetProperty("approvedQuantity").GetString());
        Assert.Equal("0", commitment.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("5", commitment.GetProperty("allocatedTotal").GetString());
        Assert.Equal("0", commitment.GetProperty("releasedTotal").GetString());
        Assert.Equal("5", commitment.GetProperty("outstandingReserved").GetString());
        Assert.Equal("3", commitment.GetProperty("unallocatedDemand").GetString());
        Assert.Equal("3", commitment.GetProperty("shortage").GetString());
        Assert.Equal("9", commitment.GetProperty("currentAvailable").GetString());
        Assert.True(commitment.GetProperty("currentAvailableDisclosed").GetBoolean());
        Assert.Equal(2, read.GetProperty("reservations").GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task ScenarioB_PartialInitialAllocationOmitZeroReservationsPreservesOriginalBomAndStaysPubliclyGated()
    {
        await using var runtimeHost = database.CreateHost();
        await using var candidateHost = CreateActivationCandidateHost(database);
        using var manager = await SignInAsync(runtimeHost, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(runtimeHost, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidateHost, StaffRoles.FactoryManager, manager.Staff);

        var slat = await EstablishWithReceiptAsync(manager, approver, precision: 2, openingQty: "90.00");
        var zeroStock = await EstablishWithReceiptAsync(manager, approver, precision: 0, openingQty: "0");
        var pending = await CreateItemAsync(manager, precision: 2);
        var archived = await CreateItemAsync(manager, precision: 2);

        // Draft with 150.00 m slat (A = 90.00 m) and 5 pcs zero-stock motor (A = 0).
        var draft = await CreateDraftAsync(manager, NewDraft(
            new DraftLine(slat.Material, "150.00"),
            new DraftLine(zeroStock.Material, "5")));
        var jobId = JobId(draft);

        // Draft reservation read explicitly shows hasApprovedRequirements = false and empty requirements/reservations.
        var draftRes = await ReadReservationsAsync(manager, jobId);
        Assert.False(draftRes.GetProperty("hasApprovedRequirements").GetBoolean());
        Assert.Empty(draftRes.GetProperty("requirements").EnumerateArray());
        Assert.Empty(draftRes.GetProperty("reservations").GetProperty("items").EnumerateArray());

        // Read-only allocation preview does not create any stock change, reservation or receipt.
        var preview = await PreviewAsync(manager, jobId);
        Assert.False(preview.GetProperty("activationEnabled").GetBoolean());
        Assert.True(preview.GetProperty("canActivate").GetBoolean());
        Assert.False(preview.GetProperty("emptyBom").GetBoolean());
        Assert.Equal("0", preview.GetProperty("jobVersion").GetString());
        Assert.Equal("1", preview.GetProperty("requirementRevision").GetString());
        var slatPreview = Assert.Single(preview.GetProperty("lines").EnumerateArray(),
            l => l.GetProperty("material").GetProperty("materialId").GetGuid() == slat.Material);
        Assert.Equal("150.00", slatPreview.GetProperty("requiredQuantity").GetString());
        Assert.Equal("90.00", slatPreview.GetProperty("availableQuantity").GetString());
        Assert.Equal("90.00", slatPreview.GetProperty("proposedAllocation").GetString());
        Assert.Equal("60.00", slatPreview.GetProperty("proposedShortage").GetString());
        var zeroPreview = Assert.Single(preview.GetProperty("lines").EnumerateArray(),
            l => l.GetProperty("material").GetProperty("materialId").GetGuid() == zeroStock.Material);
        Assert.Equal("0", zeroPreview.GetProperty("availableQuantity").GetString());
        Assert.Equal("0", zeroPreview.GetProperty("proposedAllocation").GetString());
        Assert.Equal("5", zeroPreview.GetProperty("proposedShortage").GetString());
        await AssertReconciledAsync(database, slat.Material, 90.00m, 0m, 1, 1);
        await AssertReconciledAsync(database, zeroStock.Material, 0m, 0m, 0, 1);

        // Public activation endpoint remains unmapped (Q-05 review gate).
        using var publicActivate = await WriteAsync(manager, HttpMethod.Post, $"{Jobs}/{jobId}/activate",
            new { expectedJobVersion = "0", expectedRequirementRevision = "1" });
        await AssertProblemAsync(publicActivate, HttpStatusCode.NotFound, "resource.notFound");

        // Internal atomic activation candidate commits approved BOM, partial allocation (90.00) and shortage (60.00).
        var activateKey = Guid.NewGuid();
        var plan = BuildPlanFromPreview(preview, reason: "Approved initial BOM with partial slat stock", signOffReference: "FM-SO-2026-01");
        using var activatedResp = await CallCandidateActivateAsync(activator, jobId, plan, activateKey);
        var activated = await RequireJsonAsync(activatedResp, HttpStatusCode.OK);
        Assert.Equal("active", activated.GetProperty("job").GetProperty("status").GetString());
        Assert.Equal("2", activated.GetProperty("job").GetProperty("originalApprovedRevision").GetString());
        Assert.Equal("2", activated.GetProperty("job").GetProperty("currentApprovedRevision").GetString());
        var slatAlloc = Assert.Single(activated.GetProperty("allocations").EnumerateArray(),
            l => l.GetProperty("materialId").GetGuid() == slat.Material);
        Assert.Equal(90.00m, Quantity(slatAlloc, "allocatedQuantity"));
        Assert.Equal(60.00m, Quantity(slatAlloc, "shortage"));
        Assert.NotEqual(JsonValueKind.Null, slatAlloc.GetProperty("reservationId").ValueKind);
        var zeroAlloc = Assert.Single(activated.GetProperty("allocations").EnumerateArray(),
            l => l.GetProperty("materialId").GetGuid() == zeroStock.Material);
        Assert.Equal(0m, Quantity(zeroAlloc, "allocatedQuantity"));
        Assert.Equal(5m, Quantity(zeroAlloc, "shortage"));
        Assert.Equal(JsonValueKind.Null, zeroAlloc.GetProperty("reservationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, zeroAlloc.GetProperty("eventId").ValueKind);

        // Slat advanced version 1 -> 2 (physical unchanged at 1); zero-stock motor omitted reservation and kept version 1.
        await AssertReconciledAsync(database, slat.Material, 90.00m, 90.00m, physicalVersion: 1, version: 2);
        await AssertReconciledAsync(database, zeroStock.Material, 0m, 0m, physicalVersion: 0, version: 1);
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.reservations WHERE job_id = $1 AND material_id = $2", jobId, zeroStock.Material));
        await AssertReservationOperationEvidenceAsync(database, activateKey, jobId, JobActivationCandidate.ActionName,
            1, "Approved initial BOM with partial slat stock");

        // Preview on active job rejects with job.draftRequired; repeat activation with new key rejects with job.invalidState.
        using var activePreview = await manager.Client.GetAsync($"{Jobs}/{jobId}/allocation-plan");
        await AssertProblemAsync(activePreview, HttpStatusCode.Conflict, "job.draftRequired");
        using var repeat = await CallCandidateActivateAsync(activator, jobId, plan, Guid.NewGuid());
        await AssertProblemAsync(repeat, HttpStatusCode.Conflict, "job.invalidState");

        // Same-key replay of activation returns the exact original result.
        using var replay = await CallCandidateActivateAsync(activator, jobId, plan, activateKey);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(activated.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());

        // Empty BOM, pending opening (even with 0 allocation) and archived material (even with 0 allocation) are blocked.
        var emptyId = JobId(await CreateDraftAsync(manager, NewDraft()));
        var emptyPreview = await PreviewAsync(manager, emptyId);
        Assert.True(emptyPreview.GetProperty("emptyBom").GetBoolean());
        Assert.False(emptyPreview.GetProperty("canActivate").GetBoolean());
        using var emptyAct = await CallCandidateActivateAsync(activator, emptyId, BuildPlanFromPreview(emptyPreview));
        await AssertProblemAsync(emptyAct, HttpStatusCode.Conflict, "job.emptyBom");

        var pendingId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(pending.Material, "5.00"))));
        var pendingPreview = await PreviewAsync(manager, pendingId);
        Assert.False(pendingPreview.GetProperty("canActivate").GetBoolean());
        Assert.Equal("opening_required", Assert.Single(pendingPreview.GetProperty("lines").EnumerateArray())
            .GetProperty("ineligibilityReason").GetString());
        using var pendingAct = await CallCandidateActivateAsync(activator, pendingId, BuildPlanFromPreview(pendingPreview, _ => "0"));
        await AssertProblemAsync(pendingAct, HttpStatusCode.Conflict, "stock.openingRequired");

        var archivedId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(archived.Material, "2.00"))));
        using (var arch = await WriteAsync(manager, HttpMethod.Post, $"{Materials}/{archived.Material}/archive",
            new { reason = "Synthetic retire before activation", expectedVersion = "0" }))
            await RequireJsonAsync(arch, HttpStatusCode.OK);
        var archivedPreview = await PreviewAsync(manager, archivedId);
        Assert.Equal("material_inactive", Assert.Single(archivedPreview.GetProperty("lines").EnumerateArray())
            .GetProperty("ineligibilityReason").GetString());
        using var archivedAct = await CallCandidateActivateAsync(activator, archivedId, BuildPlanFromPreview(archivedPreview, _ => "0"));
        await AssertProblemAsync(archivedAct, HttpStatusCode.Conflict, "job.materialInactive");

        // Stale stock projection version between preview and activation rejects even when availability increased.
        var staleMat = await EstablishWithReceiptAsync(manager, approver, precision: 0, openingQty: "5");
        var staleId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(staleMat.Material, "10"))));
        var stalePreview = await PreviewAsync(manager, staleId);
        await PostResultAsync(manager, Delivery(staleMat, "3"));
        using var staleAct = await CallCandidateActivateAsync(activator, staleId, BuildPlanFromPreview(stalePreview));
        await AssertProblemAsync(staleAct, HttpStatusCode.Conflict, "job.staleAllocationPlan");
        Assert.Equal("draft", Summary(await GetAsync(manager, $"{Jobs}/{staleId}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ScenarioC_PartialAndCompleteReleaseRetainHistoryAndAggregateSameMaterialVersionOnce()
    {
        await using var runtimeHost = database.CreateHost();
        await using var candidateHost = CreateActivationCandidateHost(database);
        using var manager = await SignInAsync(runtimeHost, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(runtimeHost, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidateHost, StaffRoles.FactoryManager, manager.Staff);

        var mat = await EstablishWithReceiptAsync(manager, approver, precision: 0, openingQty: "10");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "10")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));
        await ActivateFromPreviewAsync(activator, jobId, _ => "0");

        var alloc1 = await ReserveOkAsync(manager, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "3")]));
        var res1 = Assert.Single(alloc1.GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        var alloc2 = await ReserveOkAsync(manager, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, mat.Material, "2")]));
        var res2 = Assert.Single(alloc2.GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        await AssertReconciledAsync(database, mat.Material, 10m, 5m, physicalVersion: 1, version: 3);

        // Partial release 1 of res1 -> remaining 2, H=10, R=4, A=6.
        var relKey1 = Guid.NewGuid();
        var partial = await ReleaseOkAsync(manager, jobId, new ReleaseBody("1", "Priority shifted to urgent repair",
            [new ReleaseLine(res1, reqId, mat.Material, "1", "0")]), relKey1);
        var relLine = Assert.Single(partial.GetProperty("reservations").EnumerateArray());
        Assert.Equal("3", relLine.GetProperty("previousRemainingQuantity").GetString());
        Assert.Equal("2", relLine.GetProperty("remainingQuantity").GetString());
        Assert.Equal("-1", relLine.GetProperty("deltaQuantity").GetString());
        Assert.Equal("1", relLine.GetProperty("reservationVersion").GetString());
        Assert.Equal("released", relLine.GetProperty("eventKind").GetString());
        await AssertReconciledAsync(database, mat.Material, 10m, 4m, physicalVersion: 1, version: 4);
        await AssertReservationOperationEvidenceAsync(database, relKey1, jobId, JobReservationCommands.Release, 1, "Priority shifted to urgent repair");

        // Release remaining 2 of res1 AND 2 of res2 together -> single stock projection version bump (4 -> 5).
        var relKey2 = Guid.NewGuid();
        await ReleaseOkAsync(manager, jobId, new ReleaseBody("1", "Customer deferred installation",
        [
            new ReleaseLine(res1, reqId, mat.Material, "2", "1"),
            new ReleaseLine(res2, reqId, mat.Material, "2", "0")
        ]), relKey2);
        await AssertReconciledAsync(database, mat.Material, 10m, 0m, physicalVersion: 1, version: 5);
        await AssertReservationOperationEvidenceAsync(database, relKey2, jobId, JobReservationCommands.Release, 2, "Customer deferred installation");

        // Zero-remaining rows remain retained history and filter cleanly.
        Assert.Equal(2, (await ReadReservationsAsync(manager, jobId)).GetProperty("reservations").GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await ReadReservationsAsync(manager, jobId, "?onlyOutstanding=true")).GetProperty("reservations").GetProperty("totalCount").GetInt32());
        Assert.Equal(2, (await ReadReservationsAsync(manager, jobId, "?onlyOutstanding=false")).GetProperty("reservations").GetProperty("totalCount").GetInt32());

        var eventsPage = await ReadEventsAsync(manager, jobId, res1, "?page=1&pageSize=2");
        Assert.Equal(3, eventsPage.GetProperty("totalCount").GetInt32());
        var firstTwo = eventsPage.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal("allocated", firstTwo[0].GetProperty("kind").GetString());
        Assert.Equal("3", firstTwo[0].GetProperty("quantity").GetString());
        Assert.Equal("released", firstTwo[1].GetProperty("kind").GetString());
        Assert.Equal("1", firstTwo[1].GetProperty("quantity").GetString());
        Assert.Equal("Priority shifted to urgent repair", firstTwo[1].GetProperty("reason").GetString());
        var secondPage = await ReadEventsAsync(manager, jobId, res1, "?page=2&pageSize=2");
        var lastEvent = Assert.Single(secondPage.GetProperty("items").EnumerateArray());
        Assert.Equal("2", lastEvent.GetProperty("quantity").GetString());
    }

    [Fact]
    public async Task ScenarioD_RejectsInvalidCommandsWithZeroPartialEffects()
    {
        await using var runtimeHost = database.CreateHost();
        await using var candidateHost = CreateActivationCandidateHost(database);
        using var manager = await SignInAsync(runtimeHost, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(runtimeHost, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidateHost, StaffRoles.FactoryManager, manager.Staff);

        var countMat = await EstablishWithReceiptAsync(manager, approver, precision: 0, openingQty: "10");
        var lengthMat = await EstablishWithReceiptAsync(manager, approver, precision: 2, openingQty: "5.00");
        var pendingMat = await CreateItemAsync(manager, precision: 2);

        var draftJob = await CreateDraftAsync(manager, NewDraft(new DraftLine(countMat.Material, "5")));
        var draftId = JobId(draftJob);
        var draftReq = Id(LineFor(Snapshot(draftJob), countMat.Material));

        var jobA = await CreateDraftAsync(manager, NewDraft(new DraftLine(countMat.Material, "4"), new DraftLine(lengthMat.Material, "10.00")));
        var jobAId = JobId(jobA);
        var reqACount = Id(LineFor(Snapshot(jobA), countMat.Material));
        var reqALength = Id(LineFor(Snapshot(jobA), lengthMat.Material));
        await ActivateFromPreviewAsync(activator, jobAId, _ => "0");

        var jobB = await CreateDraftAsync(manager, NewDraft(new DraftLine(countMat.Material, "5")));
        var jobBId = JobId(jobB);
        var reqBCount = Id(LineFor(Snapshot(jobB), countMat.Material));
        await ActivateFromPreviewAsync(activator, jobBId, _ => "0");
        var resB = Assert.Single((await ReserveOkAsync(manager, jobBId,
            new ReserveBody("1", "2", [new ReserveLine(reqBCount, countMat.Material, "2")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        foreach (var (targetJob, body, status, code) in new (Guid, object, HttpStatusCode, string)[]
        {
            (draftId, new ReserveBody("0", "1", [new ReserveLine(draftReq, countMat.Material, "1")]), HttpStatusCode.Conflict, "job.invalidState"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "0")]), HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "-1")]), HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "1.0")]), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqALength, lengthMat.Material, "1.250")]), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "1e1")]), HttpStatusCode.BadRequest, "request.invalid"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "NaN")]), HttpStatusCode.BadRequest, "request.invalid"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "5")]), HttpStatusCode.Conflict, "job.requirementConflict"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqALength, lengthMat.Material, "6.00")]), HttpStatusCode.Conflict, "stock.insufficientAvailable"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqBCount, countMat.Material, "1")]), HttpStatusCode.Conflict, "job.requirementConflict"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, lengthMat.Material, "1")]), HttpStatusCode.Conflict, "job.requirementConflict"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(Guid.NewGuid(), countMat.Material, "1")]), HttpStatusCode.NotFound, "resource.notFound"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "1"), new ReserveLine(reqACount, countMat.Material, "1")]), HttpStatusCode.UnprocessableEntity, "job.duplicateRequirement"),
            (jobAId, new ReserveBody("0", "2", [new ReserveLine(reqACount, countMat.Material, "1")]), HttpStatusCode.Conflict, "resource.staleVersion"),
            (jobAId, new ReserveBody("1", "1", [new ReserveLine(reqACount, countMat.Material, "1")]), HttpStatusCode.Conflict, "resource.staleVersion"),
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "1", "99")]), HttpStatusCode.Conflict, "resource.staleVersion"),
            // Multi-line all-or-none: line 0 valid, line 1 exceeds available -> neither commits!
            (jobAId, new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "2"), new ReserveLine(reqALength, lengthMat.Material, "9.00")]), HttpStatusCode.Conflict, "stock.insufficientAvailable"),
            (jobAId, new { expectedJobVersion = "1", expectedApprovedRevision = "2", lines = new[] { new ReserveLine(reqACount, countMat.Material, "1") }, extra = true }, HttpStatusCode.BadRequest, "request.invalid"),
            (Guid.NewGuid(), new ReserveBody("1", "2", [new ReserveLine(reqACount, countMat.Material, "1")]), HttpStatusCode.NotFound, "resource.notFound")
        })
        {
            var badKey = Guid.NewGuid();
            using var resp = await ReserveAsync(manager, targetJob, body, badKey);
            await AssertProblemAsync(resp, status, code);
            await AssertNoReceiptAsync(database, badKey);
        }

        // Invalid release paths: wrong job, excess over remaining, blank reason, unknown reservation, stale version, wrong requirement/material.
        foreach (var (targetJob, body, status, code) in new (Guid, object, HttpStatusCode, string)[]
        {
            (jobAId, new ReleaseBody("1", "Wrong job", [new ReleaseLine(resB, reqBCount, countMat.Material, "1", "0")]), HttpStatusCode.Conflict, "stock.reservationConflict"),
            (jobBId, new ReleaseBody("1", "Excess", [new ReleaseLine(resB, reqBCount, countMat.Material, "3", "0")]), HttpStatusCode.Conflict, "stock.reservationConflict"),
            (jobBId, new ReleaseBody("1", "   ", [new ReleaseLine(resB, reqBCount, countMat.Material, "1", "0")]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (jobBId, new ReleaseBody("1", "Unknown", [new ReleaseLine(Guid.NewGuid(), reqBCount, countMat.Material, "1", "0")]), HttpStatusCode.NotFound, "resource.notFound"),
            (jobBId, new ReleaseBody("1", "Stale res", [new ReleaseLine(resB, reqBCount, countMat.Material, "1", "1")]), HttpStatusCode.Conflict, "resource.staleVersion"),
            (jobBId, new ReleaseBody("1", "Wrong req", [new ReleaseLine(resB, reqACount, countMat.Material, "1", "0")]), HttpStatusCode.Conflict, "job.requirementConflict"),
            (jobBId, new ReleaseBody("1", "Wrong mat", [new ReleaseLine(resB, reqBCount, lengthMat.Material, "1", "0")]), HttpStatusCode.Conflict, "job.requirementConflict")
        })
        {
            var badKey = Guid.NewGuid();
            using var resp = await ReleaseAsync(manager, targetJob, body, badKey);
            await AssertProblemAsync(resp, status, code);
            await AssertNoReceiptAsync(database, badKey);
        }

        // Cross-job event read returns 404 without disclosing another job's events.
        using var foreignEvents = await manager.Client.GetAsync($"{Jobs}/{jobAId}/reservations/{resB}/events");
        await AssertProblemAsync(foreignEvents, HttpStatusCode.NotFound, "resource.notFound");

        // Terminal job states (completed and cancelled) deny ordinary reserve and release.
        await database.ExecuteAsMigratorAsync(
            "UPDATE ims.jobs SET status = 'completed', version = version + 1 WHERE id = $1", jobAId);
        using (var completedReserve = await ReserveAsync(manager, jobAId,
            new ReserveBody("2", "2", [new ReserveLine(reqACount, countMat.Material, "1")])))
            await AssertProblemAsync(completedReserve, HttpStatusCode.Conflict, "job.invalidState");

        await database.ExecuteAsMigratorAsync(
            "UPDATE ims.jobs SET status = 'cancelled', version = version + 1 WHERE id = $1", jobBId);
        using (var cancelledRelease = await ReleaseAsync(manager, jobBId,
            new ReleaseBody("2", "Attempt after cancel", [new ReleaseLine(resB, reqBCount, countMat.Material, "1", "0")])))
            await AssertProblemAsync(cancelledRelease, HttpStatusCode.Conflict, "job.invalidState");

        // Active owner-fixture job pointing to pending-opening and archived materials cannot reserve.
        var pendingJob = await CreateDraftAsync(manager, NewDraft(new DraftLine(pendingMat.Material, "3.00")));
        var pendingJobId = JobId(pendingJob);
        var pendingReqId = Id(LineFor(Snapshot(pendingJob), pendingMat.Material));
        var receiptId = Guid.NewGuid();
        var recordedAt = DateTimeOffset.UtcNow;
        var batch = new NpgsqlBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES ($1, $2, $3, 'SyntheticApprovedJobFixture', repeat('0', 64), 1, $4)
            """)
        {
            Parameters = { new() { Value = receiptId }, new() { Value = manager.Staff.Id }, new() { Value = Guid.NewGuid() }, new() { Value = recordedAt } }
        });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at)
            VALUES ($1, 2, $2, $3, $4, 'Synthetic', 1, $3, $4)
            """)
        {
            Parameters = { new() { Value = pendingJobId }, new() { Value = receiptId }, new() { Value = manager.Staff.Id }, new() { Value = recordedAt } }
        });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
            VALUES ($1, 2, $2, 3.00, 1)
            """)
        {
            Parameters = { new() { Value = pendingJobId }, new() { Value = pendingReqId } }
        });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            UPDATE ims.jobs SET status = 'active', version = 1, current_requirement_revision = 2,
                original_approved_revision = 2, current_approved_revision = 2, updated_by = $2, updated_at = $3
            WHERE id = $1
            """)
        {
            Parameters = { new() { Value = pendingJobId }, new() { Value = manager.Staff.Id }, new() { Value = recordedAt } }
        });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
            VALUES ($1, $2, $3, 'business', 'SyntheticApprovedJobFixture', 'job', $4, $5)
            """)
        {
            Parameters = { new() { Value = Guid.NewGuid() }, new() { Value = manager.Staff.Id }, new() { Value = receiptId }, new() { Value = pendingJobId.ToString() }, new() { Value = recordedAt } }
        });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("""
            UPDATE control.operation_receipts SET committed_at = $2, result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', $3)
            WHERE id = $1
            """)
        {
            Parameters = { new() { Value = receiptId }, new() { Value = recordedAt }, new() { Value = pendingJobId.ToString() } }
        });
        await database.ExecuteAsMigratorAsync(batch);
        using (var pendResp = await ReserveAsync(manager, pendingJobId,
            new ReserveBody("1", "2", [new ReserveLine(pendingReqId, pendingMat.Material, "1.00")])))
            await AssertProblemAsync(pendResp, HttpStatusCode.Conflict, "stock.openingRequired");

        await database.ExecuteAsMigratorAsync("UPDATE ims.materials SET is_active = false, version = version + 1 WHERE id = $1", pendingMat.Material);
        using (var inactResp = await ReserveAsync(manager, pendingJobId,
            new ReserveBody("1", "2", [new ReserveLine(pendingReqId, pendingMat.Material, "1.00")])))
            await AssertProblemAsync(inactResp, HttpStatusCode.Conflict, "job.materialInactive");

        // Confirm countMat retained only jobB's initial 2 reserved and lengthMat stayed untouched at 0.
        await AssertReconciledAsync(database, countMat.Material, 10m, 2m, physicalVersion: 1, version: 2);
        await AssertReconciledAsync(database, lengthMat.Material, 5.00m, 0m, physicalVersion: 1, version: 1);
    }

    [Fact]
    public async Task ScenarioE_AtomicReallocationConservesTotalStockAndAdvancesProjectionVersionOnce()
    {
        await using var runtimeHost = database.CreateHost();
        await using var candidateHost = CreateActivationCandidateHost(database);
        using var manager = await SignInAsync(runtimeHost, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(runtimeHost, StaffRoles.ManagementApprover);
        using var activator = await SignInAsync(candidateHost, StaffRoles.FactoryManager, manager.Staff);

        var slat = await EstablishWithReceiptAsync(manager, approver, precision: 2, openingQty: "10.00");
        var delayed = await CreateDraftAsync(manager, NewDraft(new DraftLine(slat.Material, "10.00")));
        var delayedId = JobId(delayed);
        var delayedReq = Id(LineFor(Snapshot(delayed), slat.Material));
        await ActivateFromPreviewAsync(activator, delayedId, _ => "0");

        var urgent = await CreateDraftAsync(manager, NewDraft(new DraftLine(slat.Material, "6.00")));
        var urgentId = JobId(urgent);
        var urgentReq = Id(LineFor(Snapshot(urgent), slat.Material));
        await ActivateFromPreviewAsync(activator, urgentId, _ => "0");

        var res1 = Assert.Single((await ReserveOkAsync(manager, delayedId,
            new ReserveBody("1", "2", [new ReserveLine(delayedReq, slat.Material, "4.00")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        var res2 = Assert.Single((await ReserveOkAsync(manager, delayedId,
            new ReserveBody("1", "2", [new ReserveLine(delayedReq, slat.Material, "3.00")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();
        await AssertReconciledAsync(database, slat.Material, 10.00m, 7.00m, physicalVersion: 1, version: 3);

        // Excess cumulative destination demand (4.00 + 3.00 = 7.00 > 6.00) rejects atomically with no changes.
        using (var over = await ReallocateAsync(manager, new ReallocateBody(delayedId, "1", urgentId, "1", "2",
            "Too much", [
                new ReallocateLine(res1, delayedReq, urgentReq, slat.Material, "4.00", "0"),
                new ReallocateLine(res2, delayedReq, urgentReq, slat.Material, "3.00", "0")
            ])))
            await AssertProblemAsync(over, HttpStatusCode.Conflict, "job.requirementConflict");

        // Same-job reallocation rejects with 422.
        using (var same = await ReallocateAsync(manager, new ReallocateBody(delayedId, "1", delayedId, "1", "2",
            "Self move", [new ReallocateLine(res1, delayedReq, delayedReq, slat.Material, "1.00", "0")])))
            await AssertProblemAsync(same, HttpStatusCode.UnprocessableEntity, "validation.failed");

        // Valid atomic reallocation of 2.50 + 1.50 = 4.00 from delayed -> urgent.
        var reallocKey = Guid.NewGuid();
        var result = await ReallocateOkAsync(manager, new ReallocateBody(delayedId, "1", urgentId, "1", "2",
            "Reprioritize urgent hospital shutter",
            [
                new ReallocateLine(res1, delayedReq, urgentReq, slat.Material, "2.50", "0"),
                new ReallocateLine(res2, delayedReq, urgentReq, slat.Material, "1.50", "0")
            ]), reallocKey);

        Assert.Equal(2, result.GetProperty("released").GetArrayLength());
        Assert.Equal(2, result.GetProperty("allocated").GetArrayLength());
        // Total H=10.00, total R=7.00 unchanged, physicalVersion=1 unchanged, projection version incremented once (3 -> 4)!
        await AssertReconciledAsync(database, slat.Material, 10.00m, 7.00m, physicalVersion: 1, version: 4);
        await AssertReservationOperationEvidenceAsync(database, reallocKey, delayedId, JobReservationCommands.Reallocate,
            4, "Reprioritize urgent hospital shutter");

        var delayedView = Assert.Single((await ReadReservationsAsync(manager, delayedId)).GetProperty("requirements").EnumerateArray());
        Assert.Equal(3.00m, Quantity(delayedView, "outstandingReserved"));
        var urgentView = Assert.Single((await ReadReservationsAsync(manager, urgentId)).GetProperty("requirements").EnumerateArray());
        Assert.Equal(4.00m, Quantity(urgentView, "outstandingReserved"));
        Assert.Equal(2.00m, Quantity(urgentView, "shortage"));

        // Separate release + reserve returns stock to general availability between requests (not an atomic transfer).
        await ReleaseOkAsync(manager, delayedId, new ReleaseBody("1", "Return to free stock",
            [new ReleaseLine(res1, delayedReq, slat.Material, "1.50", "1")]));
        await AssertReconciledAsync(database, slat.Material, 10.00m, 5.50m, physicalVersion: 1, version: 5);
        await ReserveOkAsync(manager, urgentId, new ReserveBody("1", "2",
            [new ReserveLine(urgentReq, slat.Material, "1.50")]));
        await AssertReconciledAsync(database, slat.Material, 10.00m, 7.00m, physicalVersion: 1, version: 6);
    }

    [Fact]
    public async Task ReplayPreservesOriginalSnapshotAcrossReleaseReceiptMidnightAndRestartAndEnforcesAuthorization()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 6, 18, 29, 55, TimeSpan.Zero));
        Guid jobId, reqId, resId;
        var reserveKey = Guid.NewGuid();
        var releaseKey = Guid.NewGuid();
        string originalReserveRaw, originalReleaseRaw;
        StaffFixture managerStaff, approverStaff;
        ReserveBody reserveBody;
        ReleaseBody releaseBody;
        Item item;

        await using (var runtimeHost = database.CreateHost(clock))
        await using (var candidateHost = CreateActivationCandidateHost(database, clock))
        {
            using var manager = await SignInAsync(runtimeHost, StaffRoles.FactoryManager);
            using var approver = await SignInAsync(runtimeHost, StaffRoles.ManagementApprover);
            using var viewer = await SignInAsync(runtimeHost, StaffRoles.StaffViewer);
            using var operational = await SignInAsync(runtimeHost, StaffRoles.OperationalViewer);
            using var admin = await SignInAsync(runtimeHost, StaffRoles.SystemAdmin);
            using var anonymous = runtimeHost.CreateClient();
            using var activator = await SignInAsync(candidateHost, StaffRoles.FactoryManager, manager.Staff);
            managerStaff = manager.Staff;
            approverStaff = approver.Staff;

            item = await EstablishWithReceiptAsync(manager, approver, precision: 2, openingQty: "10.00");
            var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(item.Material, "8.00")));
            jobId = JobId(draft);
            reqId = Id(LineFor(Snapshot(draft), item.Material));
            await ActivateFromPreviewAsync(activator, jobId, _ => "0");

            // Auth, CSRF, key checks
            using (var unauth = await anonymous.GetAsync($"{Jobs}/{jobId}/reservations"))
                await AssertProblemAsync(unauth, HttpStatusCode.Unauthorized, "auth.required");
            using (var noCsrf = await manager.Client.PostAsJsonAsync($"{Jobs}/{jobId}/reservations", new { }))
                await AssertProblemAsync(noCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
            using (var noKey = await ReserveAsync(manager, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, item.Material, "1.00")]), omitKey: true))
                await AssertProblemAsync(noKey, HttpStatusCode.BadRequest, "operation.keyRequired");
            using (var zeroKey = await ReserveAsync(manager, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, item.Material, "1.00")]), Guid.Empty))
                await AssertProblemAsync(zeroKey, HttpStatusCode.BadRequest, "operation.invalidKey");

            // Role checks: Staff Viewer reads only; Operational Viewer & System Admin denied all job reservation routes.
            Assert.Equal(jobId, (await ReadReservationsAsync(viewer, jobId)).GetProperty("jobId").GetGuid());
            using (var viewerWrite = await ReserveAsync(viewer, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, item.Material, "1.00")])))
                await AssertProblemAsync(viewerWrite, HttpStatusCode.Forbidden, "auth.forbidden");
            using (var viewerRelease = await ReleaseAsync(viewer, jobId, new ReleaseBody("1", "No", [new ReleaseLine(Guid.NewGuid(), reqId, item.Material, "1.00", "0")])))
                await AssertProblemAsync(viewerRelease, HttpStatusCode.Forbidden, "auth.forbidden");
            using (var viewerRealloc = await ReallocateAsync(viewer, new ReallocateBody(jobId, "1", Guid.NewGuid(), "1", "2", "No", [])))
                await AssertProblemAsync(viewerRealloc, HttpStatusCode.Forbidden, "auth.forbidden");
            foreach (var denied in new[] { operational, admin })
            {
                using var r1 = await denied.Client.GetAsync($"{Jobs}/{jobId}/reservations");
                await AssertProblemAsync(r1, HttpStatusCode.Forbidden, "auth.forbidden");
                using var r2 = await denied.Client.GetAsync($"{Jobs}/{jobId}/allocation-plan");
                await AssertProblemAsync(r2, HttpStatusCode.Forbidden, "auth.forbidden");
            }

            // Commit reserve 4.50 just before Colombo midnight (2026-12-06 23:59:55 +05:30).
            reserveBody = new ReserveBody("1", "2", [new ReserveLine(reqId, item.Material, "4.50")], "Before midnight");
            var resJson = await ReserveOkAsync(manager, jobId, reserveBody, reserveKey);
            Assert.Equal("2026-12-06", resJson.GetProperty("effectiveDate").GetString());
            originalReserveRaw = resJson.GetRawText();
            resId = Assert.Single(resJson.GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

            // Key conflict checks: changed quantity, changed action; cross-actor reuse allowed & isolated.
            using (var diffQty = await ReserveAsync(manager, jobId, reserveBody with { Lines = [new ReserveLine(reqId, item.Material, "2.00")] }, reserveKey))
                await AssertProblemAsync(diffQty, HttpStatusCode.Conflict, "operation.keyConflict");
            releaseBody = new ReleaseBody("1", "Partial release", [new ReleaseLine(resId, reqId, item.Material, "1.50", "0")]);
            using (var diffAction = await ReleaseAsync(manager, jobId, releaseBody, reserveKey))
                await AssertProblemAsync(diffAction, HttpStatusCode.Conflict, "operation.keyConflict");
            using (var foreignRecovery = await approver.Client.GetAsync(Operations + reserveKey))
                await AssertProblemAsync(foreignRecovery, HttpStatusCode.NotFound, "resource.notFound");
            await ReserveOkAsync(approver, jobId, new ReserveBody("1", "2", [new ReserveLine(reqId, item.Material, "1.00")]), reserveKey);

            // Advance past Colombo midnight (now 2026-12-07 00:00:05 +05:30), release 1.50, and receive +5.00.
            clock.Advance(TimeSpan.FromSeconds(10));
            var relJson = await ReleaseOkAsync(manager, jobId, releaseBody, releaseKey);
            Assert.Equal("2026-12-07", relJson.GetProperty("effectiveDate").GetString());
            originalReleaseRaw = relJson.GetRawText();
            await PostResultAsync(manager, Delivery(item, "5.00"));
        }

        // Restart host and verify original committed snapshot replays (remaining = 4.50, date = 2026-12-06), NOT live remaining (3.00)!
        await using var restarted = database.CreateHost(clock);
        using var renewed = await SignInAsync(restarted, StaffRoles.FactoryManager, managerStaff);
        using var otherRenewed = await SignInAsync(restarted, StaffRoles.ManagementApprover, approverStaff);

        using (var replay = await ReserveAsync(renewed, jobId,
            reserveBody with { Lines = [new ReserveLine(reqId, item.Material, "4.5")] }, reserveKey))
        {
            Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            var replayed = await RequireJsonAsync(replay, HttpStatusCode.Created);
            Assert.Equal(originalReserveRaw, replayed.GetRawText());
            Assert.Equal("4.50", Assert.Single(replayed.GetProperty("reservations").EnumerateArray())
                .GetProperty("remainingQuantity").GetString());
        }
        // Invalid precision still rejected BEFORE fingerprint canonicalization on replay!
        using (var badScaleReplay = await ReserveAsync(renewed, jobId,
            reserveBody with { Lines = [new ReserveLine(reqId, item.Material, "4.500")] }, reserveKey))
            await AssertProblemAsync(badScaleReplay, HttpStatusCode.UnprocessableEntity, "quantity.precision");

        using (var relReplay = await ReleaseAsync(renewed, jobId, releaseBody, releaseKey))
        {
            Assert.Equal("true", Assert.Single(relReplay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(originalReleaseRaw, (await RequireJsonAsync(relReplay, HttpStatusCode.OK)).GetRawText());
        }

        // Recovery returns safe references with Cache-Control: no-store and no raw fingerprint.
        using (var recResp = await renewed.Client.GetAsync(Operations + reserveKey))
        {
            Assert.True(recResp.Headers.CacheControl?.NoStore);
            var rec = await RequireJsonAsync(recResp, HttpStatusCode.OK);
            Assert.Equal(JobReservationCommands.Reserve, rec.GetProperty("operation").GetString());
            Assert.DoesNotContain("payloadHash", rec.GetRawText(), StringComparison.OrdinalIgnoreCase);
            var types = rec.GetProperty("resultReferences").EnumerateArray().Select(r => r.GetProperty("type").GetString()).ToArray();
            Assert.Contains("job", types);
            Assert.Contains("job_requirement", types);
            Assert.Contains("reservation", types);
            Assert.Contains("reservation_event", types);
        }

        // Revoking stock.balance.read redacts currentAvailable on GET /reservations while keeping minimal reserve/release working,
        // and blocks GET /allocation-plan!
        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'stock.balance.read'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            var redacted = await ReadReservationsAsync(renewed, jobId);
            var reqSummary = Assert.Single(redacted.GetProperty("requirements").EnumerateArray());
            Assert.False(reqSummary.GetProperty("currentAvailableDisclosed").GetBoolean());
            Assert.Equal(JsonValueKind.Null, reqSummary.GetProperty("currentAvailable").ValueKind);
            using var previewDenied = await renewed.Client.GetAsync($"{Jobs}/{jobId}/allocation-plan");
            await AssertProblemAsync(previewDenied, HttpStatusCode.Forbidden, "auth.forbidden");
            // Minimal reserve replay STILL succeeds without stock.balance.read!
            using var minimalReplay = await ReserveAsync(renewed, jobId, reserveBody, reserveKey);
            await RequireJsonAsync(minimalReplay, HttpStatusCode.Created);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'stock.balance.read' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }

        // Revoking jobs.reserve blocks reserve replay and recovery; revoking jobs.read blocks replay and recovery.
        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.reserve'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            using var deniedReplay = await ReserveAsync(renewed, jobId, reserveBody, reserveKey);
            await AssertProblemAsync(deniedReplay, HttpStatusCode.Forbidden, "auth.forbidden");
            using var deniedRecovery = await renewed.Client.GetAsync(Operations + reserveKey);
            await AssertProblemAsync(deniedRecovery, HttpStatusCode.NotFound, "resource.notFound");
            // Reallocate requires BOTH jobs.release AND jobs.reserve!
            using var deniedRealloc = await ReallocateAsync(renewed,
                new ReallocateBody(jobId, "1", Guid.NewGuid(), "1", "2", "Missing reserve grant",
                    [new ReallocateLine(resId, reqId, Guid.NewGuid(), item.Material, "1.00", "1")]));
            await AssertProblemAsync(deniedRealloc, HttpStatusCode.Forbidden, "auth.forbidden");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.reserve' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }

        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.read'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            using var deniedRelReplay = await ReleaseAsync(renewed, jobId, releaseBody, releaseKey);
            await AssertProblemAsync(deniedRelReplay, HttpStatusCode.Forbidden, "auth.forbidden");
            using var deniedRelRecovery = await renewed.Client.GetAsync(Operations + releaseKey);
            await AssertProblemAsync(deniedRelRecovery, HttpStatusCode.NotFound, "resource.notFound");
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
