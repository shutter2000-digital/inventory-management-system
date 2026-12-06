using System.Net;
using System.Text.Json;
using Inventory.Application.Authorization;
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

public sealed class JobClosureTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task ReadinessSeparatesGrossNetReservationAndAvailableStockAndRedactsStockScope()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "10");
        await PostResultAsync(manager, Delivery(item, "10"));
        await ReserveOkAsync(manager, job, new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")]));
        var original = IssueId(await PostIssueOkAsync(manager,
            new IssueBody([UnreservedJobLine(job, requirement, item.Material, "6")])));
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(original, "1")]));

        var readiness = await ReadinessAsync(viewer, job);
        var line = SingleRequirement(readiness);
        Assert.Equal("10", line.GetProperty("originalApprovedQuantity").GetString());
        Assert.Equal("10", line.GetProperty("approvedQuantity").GetString());
        Assert.Equal("6", line.GetProperty("grossIssued").GetString());
        Assert.Equal("1", line.GetProperty("reusableReturned").GetString());
        Assert.Equal("5", line.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("3", line.GetProperty("outstandingReserved").GetString());
        Assert.Equal("2", line.GetProperty("unallocatedDemand").GetString());
        Assert.Equal("5", line.GetProperty("remainingIssueDemand").GetString());
        Assert.Equal("partiallyCovered", line.GetProperty("coverage").GetString());
        Assert.False(line.GetProperty("fullyNetIssued").GetBoolean());
        Assert.Equal("2", line.GetProperty("currentAvailable").GetString());
        Assert.Equal("2", line.GetProperty("currentlyCoverableShortage").GetString());
        Assert.Equal(item.Unit, line.GetProperty("material").GetProperty("baseUnitId").GetGuid());
        Assert.True(readiness.GetProperty("materialObligationsActionable").GetBoolean());
        Assert.False(readiness.GetProperty("postIssueWasteRecordingSupported").GetBoolean());
        Assert.False(readiness.GetProperty("replacementApprovalSupported").GetBoolean());
        Assert.False(readiness.GetProperty("actorCanClose").GetBoolean());

        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'stock.balance.read'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'STAFF_VIEWER')
            """);
        try
        {
            var scoped = await ReadinessAsync(viewer, job);
            var scopedLine = SingleRequirement(scoped);
            Assert.False(scoped.GetProperty("currentAvailabilityDisclosed").GetBoolean());
            Assert.Equal(readiness.GetProperty("reviewToken").GetString(), scoped.GetProperty("reviewToken").GetString());
            foreach (var field in new[] { "currentAvailable", "currentlyCoverableShortage", "stockVersion", "stockPhysicalVersion" })
                Assert.Equal(JsonValueKind.Null, scopedLine.GetProperty(field).ValueKind);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'stock.balance.read' FROM identity.roles WHERE code = 'STAFF_VIEWER'
                """);
        }
    }

    [Fact]
    public async Task CompletionCommitsDigitalHandoverAndHistoricalReturnPreservesTheDecision()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "5");
        await PostResultAsync(manager, Delivery(item, "10"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "5")])));
        var reservedCoverage = SingleRequirement(await ReadinessAsync(manager, job));
        Assert.Equal("covered", reservedCoverage.GetProperty("coverage").GetString());
        Assert.Equal("5", reservedCoverage.GetProperty("remainingIssueDemand").GetString());
        Assert.False(reservedCoverage.GetProperty("fullyNetIssued").GetBoolean());
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(job, requirement, item.Material, "5", new IssueAlloc(reservation, "5", "0"))])));
        var originalEvents = (await ReadEventsAsync(manager, job, reservation)).GetRawText();
        var originalBom = await GetAsync(manager, $"{Jobs}/{job}/requirement-revisions/2");
        var review = await ReadinessAsync(manager, job);
        Assert.True(review.GetProperty("canComplete").GetBoolean());
        var submission = CompleteFrom(review);
        var key = Guid.NewGuid();
        var completed = await CloseOkAsync(manager, job, "complete", submission, key);
        var evidence = completed.GetProperty("closure");
        Assert.Equal("completed", evidence.GetProperty("status").GetString());
        Assert.Equal("1", evidence.GetProperty("previousJobVersion").GetString());
        Assert.Equal("2", evidence.GetProperty("resultingJobVersion").GetString());
        Assert.Equal("2", evidence.GetProperty("approvedRevision").GetString());
        Assert.Equal(manager.Staff.Id, evidence.GetProperty("actorId").GetGuid());
        Assert.Equal(submission.SupervisorConfirmation, evidence.GetProperty("confirmation").GetProperty("supervisorConfirmation").GetString());
        Assert.Equal(JsonValueKind.Null, evidence.GetProperty("confirmation").GetProperty("externalHandoverReference").ValueKind);
        Assert.Empty(completed.GetProperty("releasedReservations").EnumerateArray());
        await AssertReconciledAsync(database, item.Material, 5m, 0m, 2, 4);
        Assert.Equal(originalEvents, (await ReadEventsAsync(manager, job, reservation)).GetRawText());
        Assert.Equal(originalBom.GetRawText(), (await GetAsync(manager, $"{Jobs}/{job}/requirement-revisions/2")).GetRawText());
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT EXISTS (
                SELECT 1 FROM ims.job_closures c
                JOIN control.operation_receipts r ON r.id = c.operation_receipt_id
                JOIN control.audit_events a ON a.operation_receipt_id = r.id
                WHERE c.id = $2 AND r.client_operation_id = $1 AND r.action = 'CompleteJob'
                    AND a.target_type = 'job' AND a.target_id = c.job_id::text
                    AND a.actor_id = c.actor_id AND a.reason = c.reason
                    AND NOT EXISTS (SELECT 1 FROM ims.stock_postings p WHERE p.operation_receipt_id = r.id)
            )
            """, key, Id(evidence)));

        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "1")]));
        var historical = await ReadinessAsync(manager, job);
        var line = SingleRequirement(historical);
        Assert.Equal("completed", historical.GetProperty("status").GetString());
        Assert.False(historical.GetProperty("materialObligationsActionable").GetBoolean());
        Assert.False(historical.GetProperty("canCancel").GetBoolean());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("currentlyCoverableShortage").ValueKind);
        Assert.Equal("4", line.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("0", line.GetProperty("outstandingReserved").GetString());
        Assert.Equal("1", line.GetProperty("unallocatedDemand").GetString());
        Assert.Equal(evidence.GetRawText(), historical.GetProperty("closure").GetRawText());
        using var replay = await CloseAsync(manager, job, "complete", submission, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(completed.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        using var change = await CloseAsync(manager, job, "complete",
            submission with { SupervisorConfirmation = "Different supervisor confirmation" }, key);
        await AssertProblemAsync(change, HttpStatusCode.Conflict, "operation.keyConflict");
        await AssertReconciledAsync(database, item.Material, 6m, 0m, 3, 5);
    }

    [Fact]
    public async Task CancellationReleasesEveryRemainingReservationAndAdvancesEachProjectionOnce()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var a = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var b = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(a.Material, "10"), new DraftLine(b.Material, "10.00")));
        var job = JobId(draft);
        var reqA = Id(LineFor(Snapshot(draft), a.Material));
        var reqB = Id(LineFor(Snapshot(draft), b.Material));
        await ActivateFromPreviewAsync(manager, job, signOffReference: null);
        await PostResultAsync(manager, Delivery(a, "10"));
        await PostResultAsync(manager, Delivery(b, "10.00"));
        var first = await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(reqA, a.Material, "1"), new ReserveLine(reqB, b.Material, "2.50")]));
        var oneMore = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(reqA, a.Material, "2")])));

        await AssertReconciledAsync(database, a.Material, 10m, 3m, 1, 4);
        await AssertReconciledAsync(database, b.Material, 10m, 2.50m, 1, 3);
        var jobReadiness = await ReadinessAsync(manager, job);
        var key = Guid.NewGuid();
        var result = await CloseOkAsync(manager, job, "cancel", CancelFrom(jobReadiness), key);
        var released = result.GetProperty("releasedReservations").EnumerateArray().ToArray();
        Assert.Equal([1, 2, 3], released.Select(row => row.GetProperty("eventNo").GetInt32()));
        Assert.Equal(first.GetProperty("reservations").EnumerateArray().Select(row => row.GetProperty("reservationId").GetGuid())
            .Append(oneMore).Order(), released.Select(row => row.GetProperty("reservationId").GetGuid()));
        Assert.All(released, row => Assert.Equal("1", row.GetProperty("reservationVersion").GetString()));
        var closure = result.GetProperty("closure");
        Assert.Equal("cancelled", closure.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, closure.GetProperty("confirmation").ValueKind);
        Assert.Equal("2", closure.GetProperty("approvedRevision").GetString());
        await AssertReconciledAsync(database, a.Material, 10m, 0m, 1, 5);
        await AssertReconciledAsync(database, b.Material, 10m, 0m, 1, 4);
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT count(*) = 3 AND bool_and(e.kind = 'released' AND e.issue_movement_id IS NULL)
            FROM ims.reservation_events e JOIN control.operation_receipts r ON r.id = e.operation_receipt_id
            WHERE r.client_operation_id = $1 AND r.action = 'CancelJob'
                AND NOT EXISTS (SELECT 1 FROM ims.stock_postings p WHERE p.operation_receipt_id = r.id)
            """, key));
        var state = await ReadinessAsync(manager, job);
        Assert.All(state.GetProperty("requirements").EnumerateArray(),
            row => Assert.Equal(0m, decimal.Parse(row.GetProperty("outstandingReserved").GetString()!, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task DraftCancellationPreservesUnapprovedHistoryAndNeverCreatesStockEffects()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var pending = await CreateItemAsync(manager, 0);
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(pending.Material, "5")));
        var job = JobId(draft);
        var readiness = await ReadinessAsync(manager, job);
        Assert.False(readiness.GetProperty("hasApprovedRequirements").GetBoolean());
        Assert.Empty(readiness.GetProperty("requirements").EnumerateArray());
        Assert.True(readiness.GetProperty("canCancel").GetBoolean());
        Assert.False(readiness.GetProperty("canComplete").GetBoolean());

        var key = Guid.NewGuid();
        var result = await CloseOkAsync(manager, job, "cancel", CancelFrom(readiness), key);
        Assert.Empty(result.GetProperty("releasedReservations").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("closure").GetProperty("approvedRevision").ValueKind);
        Assert.Equal("cancelled", result.GetProperty("closure").GetProperty("status").GetString());
        Assert.Equal(Snapshot(draft).GetRawText(), (await GetAsync(manager, $"{Jobs}/{job}/requirement-revisions/1")).GetRawText());
        await AssertReconciledAsync(database, pending.Material, 0m, 0m, 0, 0);
    }

    [Fact]
    public async Task FullyReturnedActiveJobCanCancelAndRetainsItsIssueDispositionHistory()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "4");
        await PostResultAsync(manager, Delivery(item, "10"));
        var issue = IssueId(await PostIssueOkAsync(manager,
            new IssueBody([UnreservedJobLine(job, requirement, item.Material, "4")])));
        using (var outstanding = await CloseAsync(manager, job, "cancel", CancelFrom(await ReadinessAsync(manager, job))))
            await AssertProblemAsync(outstanding, HttpStatusCode.Conflict, "job.closureReconciliation");
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "4")]));
        var history = (await GetAsync(manager, History(issue))).GetRawText();
        var closed = await CloseOkAsync(manager, job, "cancel", CancelFrom(await ReadinessAsync(manager, job)));
        Assert.Empty(closed.GetProperty("releasedReservations").EnumerateArray());
        Assert.Equal(history, (await GetAsync(manager, History(issue))).GetRawText());
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 3, 4);
        using var excess = await PostReturnAsync(manager, new ReturnBody([new ReturnLine(issue, "1")]));
        await AssertProblemAsync(excess, HttpStatusCode.Conflict, "stock.dispositionCapacity");
    }

    [Fact]
    public async Task ReviewDetectsReservationChurnAndSurvivesAnUnrelatedReceipt()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        var before = CancelFrom(await ReadinessAsync(manager, job));
        await PostResultAsync(manager, Delivery(item, "10"));
        Assert.Equal(before.ReviewToken, CancelFrom(await ReadinessAsync(manager, job)).ReviewToken);
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "2")])));
        await ReleaseOkAsync(manager, job, new ReleaseBody("1", "Synthetic priority change",
            [new ReleaseLine(reservation, requirement, item.Material, "2", "0")]));
        var key = Guid.NewGuid();
        using (var stale = await CloseAsync(manager, job, "cancel", before, key))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "job.staleClosureReview");
        await AssertNoReceiptAsync(database, key);
        var cancelled = await CloseOkAsync(manager, job, "cancel", CancelFrom(await ReadinessAsync(manager, job)), key);
        Assert.Empty(cancelled.GetProperty("releasedReservations").EnumerateArray());
        await AssertReconciledAsync(database, item.Material, 10m, 0m, 1, 4);
    }

    [Fact]
    public async Task LifetimeGrossIssueAndReturnTotalsCanExceedOnePositionQuantity()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        const string quantity = "999999999999";
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, quantity);
        await PostResultAsync(manager, Delivery(item, quantity));
        var issue = new IssueBody([UnreservedJobLine(job, requirement, item.Material, quantity)]);
        var first = IssueId(await PostIssueOkAsync(manager, issue));
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(first, quantity)]));
        await PostIssueOkAsync(manager, issue);
        var ready = await ReadinessAsync(manager, job);
        Assert.Equal("1999999999998", SingleRequirement(ready).GetProperty("grossIssued").GetString());
        await CloseOkAsync(manager, job, "complete", CompleteFrom(ready));
    }

    private static JsonElement SingleRequirement(JsonElement readiness) =>
        Assert.Single(readiness.GetProperty("requirements").EnumerateArray());
}
