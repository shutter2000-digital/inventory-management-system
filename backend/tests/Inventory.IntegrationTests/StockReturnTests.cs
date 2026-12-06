using System.Net;
using System.Text.Json;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockReturnTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task ReservedIssueReturnRestoresAvailableStockAndLeavesConsumptionIntact()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        var material = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, material, "5");
        await PostResultAsync(manager, Delivery(material, "10"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, material.Material, "3")])));
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(job, requirement, material.Material, "2", new IssueAlloc(reservation, "2", "0"))])));

        await AssertReconciledAsync(database, material.Material, 8m, 1m, physicalVersion: 2, version: 4);
        var events = (await ReadEventsAsync(manager, job, reservation)).GetRawText();
        Assert.Equal("2", (await RequirementAsync(manager, job)).GetProperty("effectiveNetIssued").GetString());
        var key = Guid.NewGuid();
        var result = await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "1")]), key);

        await AssertReconciledAsync(database, material.Material, 9m, 1m, physicalVersion: 3, version: 5);
        Assert.Equal(events, (await ReadEventsAsync(manager, job, reservation)).GetRawText());
        var summary = await RequirementAsync(manager, job);
        Assert.Equal("5", summary.GetProperty("approvedQuantity").GetString());
        Assert.Equal("1", summary.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("1", summary.GetProperty("outstandingReserved").GetString());
        Assert.Equal("3", summary.GetProperty("unallocatedDemand").GetString());
        Assert.Equal(job, Assert.Single(result.GetProperty("affectedJobs").EnumerateArray()).GetGuid());

        var line = Assert.Single(result.GetProperty("lines").EnumerateArray());
        var returnId = line.GetProperty("returnMovementId").GetGuid();
        var disposition = line.GetProperty("dispositionId").GetGuid();
        Assert.Equal(issue, line.GetProperty("issueMovementId").GetGuid());
        Assert.Equal(material.Unit, line.GetProperty("baseUnitId").GetGuid());
        Assert.Equal(requirement, line.GetProperty("requirementId").GetGuid());
        Assert.Equal("1", line.GetProperty("remainingDispositionCapacity").GetString());

        var history = await GetAsync(viewer, History(issue));
        Assert.Equal("2", history.GetProperty("issuedQuantity").GetString());
        Assert.Equal("1", history.GetProperty("effectiveReturnedQuantity").GetString());
        Assert.Equal("0", history.GetProperty("effectivePostIssueWasteQuantity").GetString());
        var eventItem = Assert.Single(Items(history.GetProperty("dispositions")));
        Assert.Equal(disposition, Id(eventItem));
        Assert.Equal(returnId, eventItem.GetProperty("returnMovementId").GetGuid());
        Assert.Equal(manager.Staff.Id, Id(eventItem.GetProperty("actor")));
        Assert.Equal("Verified reusable material", eventItem.GetProperty("reason").GetString());

        var movement = Assert.Single(Items(await GetAsync(viewer, $"{Movements}?jobId={job}&type=reusable_return")));
        Assert.Equal(issue, movement.GetProperty("originalMovementId").GetGuid());
        Assert.Equal(disposition, movement.GetProperty("dispositionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, movement.GetProperty("issueSource").ValueKind);
        Assert.Equal(JsonValueKind.Null, movement.GetProperty("consumedReservations").ValueKind);
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT EXISTS (
                SELECT 1 FROM ims.issue_dispositions d
                JOIN control.operation_receipts r ON r.id = d.operation_receipt_id
                JOIN control.audit_events a ON a.operation_receipt_id = r.id
                JOIN ims.stock_movements m ON m.id = d.return_movement_id
                JOIN ims.stock_postings p ON p.id = m.posting_id
                WHERE d.id = $3 AND d.issue_movement_id = $2 AND r.client_operation_id = $1
                    AND d.kind = 'reusable_return' AND d.quantity_delta = 1 AND d.quantity_delta = m.quantity_delta
                    AND d.event_no = m.line_no AND d.actor_id = p.actor_id AND d.recorded_at = p.recorded_at
                    AND a.action = 'PostStockReturn' AND (a.before_data->'sources'->0->'capacity'->>'remainingQuantity')::numeric = 2
                    AND (a.after_data->'commitments'->0->>'effectiveNetIssuedBefore')::numeric = 2
                    AND (a.after_data->'commitments'->0->>'effectiveNetIssuedAfter')::numeric = 1
                    AND NOT EXISTS (SELECT 1 FROM ims.reservation_events e WHERE e.operation_receipt_id = r.id)
            )
            """, key, issue, disposition));
    }

    [Fact]
    public async Task UnreservedJobReturnEnablesNewAllocationReallocationAndBothIssueModes()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (target, targetRequirement) = await ActivateWithoutAllocationsAsync(manager, material, "8");
        var (donor, donorRequirement) = await ActivateWithoutAllocationsAsync(manager, material, "8");
        await PostResultAsync(manager, Delivery(material, "20"));
        var donorReservation = ReservationId(await ReserveOkAsync(manager, donor,
            new ReserveBody("1", "2", [new ReserveLine(donorRequirement, material.Material, "2")])));
        var issue = IssueId(await PostIssueOkAsync(manager,
            new IssueBody([UnreservedJobLine(target, targetRequirement, material.Material, "8")])));
        var reserve = new ReserveBody("1", "2", [new ReserveLine(targetRequirement, material.Material, "1")]);
        var reallocate = new ReallocateBody(donor, "1", target, "1", "2", "Transfer spare allocation",
            [new ReallocateLine(donorReservation, donorRequirement, targetRequirement, material.Material, "1", "0")]);
        var unreserved = new IssueBody([UnreservedJobLine(target, targetRequirement, material.Material, "2")]);

        using (var response = await ReserveAsync(manager, target, reserve))
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "job.requirementConflict");
        using (var response = await ReallocateAsync(manager, reallocate))
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "job.requirementConflict");
        using (var response = await PostIssueAsync(manager, unreserved))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        await ReturnOkAsync(approver, new ReturnBody([new ReturnLine(issue, "4")]));
        Assert.Equal("4", (await RequirementAsync(manager, target)).GetProperty("unallocatedDemand").GetString());
        var newReservation = ReservationId(await ReserveOkAsync(manager, target, reserve));
        await ReallocateOkAsync(manager, reallocate);
        await PostIssueOkAsync(manager, unreserved);
        await PostIssueOkAsync(manager, new IssueBody(
            [ReservedLine(target, targetRequirement, material.Material, "1", new IssueAlloc(newReservation, "1", "0"))]));

        var summary = await RequirementAsync(manager, target);
        Assert.Equal("7", summary.GetProperty("effectiveNetIssued").GetString());
        Assert.Equal("1", summary.GetProperty("outstandingReserved").GetString());
        Assert.Equal("0", summary.GetProperty("unallocatedDemand").GetString());
        Assert.Equal(7m, await database.ReadScalarAsMigratorAsync<decimal>("SELECT ims.effective_net_issued($1)", targetRequirement));
    }

    [Fact]
    public async Task NonJobReturnSupportsOrderedRepeatedSourcesAndCannotExceedOriginalIssue()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, approver, 2, "10.00");
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody([NonJobLine(material.Material, "10.00", "Workshop use")])));
        var first = await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "3.00")]));
        Assert.Empty(first.GetProperty("affectedJobs").EnumerateArray());

        var rejectedKey = Guid.NewGuid();
        using (var over = await PostReturnAsync(manager, new ReturnBody([new ReturnLine(issue, "4.00"), new ReturnLine(issue, "3.50")]), rejectedKey))
            await AssertProblemAsync(over, HttpStatusCode.Conflict, "stock.dispositionCapacity");
        await AssertNoReceiptAsync(database, rejectedKey);
        await AssertReconciledAsync(database, material.Material, 3m, 0m, physicalVersion: 3, version: 3);

        var last = await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "4.00"), new ReturnLine(issue, "3.00")]));
        var lines = last.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2 }, lines.Select(line => line.GetProperty("lineNo").GetInt32()));
        Assert.Equal(new[] { "3.00", "0.00" }, lines.Select(line => line.GetProperty("remainingDispositionCapacity").GetString()));
        Assert.All(lines, line => Assert.Equal("4", line.GetProperty("positionPhysicalVersion").GetString()));
        Assert.Equal(last.GetProperty("movementIds").EnumerateArray().Select(row => row.GetGuid()),
            lines.Select(line => line.GetProperty("returnMovementId").GetGuid()));

        using (var exhausted = await PostReturnAsync(manager, new ReturnBody([new ReturnLine(issue, "0.01")])))
            await AssertProblemAsync(exhausted, HttpStatusCode.Conflict, "stock.dispositionCapacity");
        await AssertReconciledAsync(database, material.Material, 10m, 0m, physicalVersion: 4, version: 4);
        var page = await GetAsync(manager, History(issue) + "?pageSize=2&page=2");
        Assert.Equal("0.00", page.GetProperty("remainingDispositionCapacity").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("jobId").ValueKind);
        var events = page.GetProperty("dispositions");
        Assert.Equal(3, events.GetProperty("totalCount").GetInt32());
        Assert.Equal("3.00", Assert.Single(Items(events)).GetProperty("quantity").GetString());
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("cancelled")]
    public async Task HistoricalJobReturnPreservesTerminalStateAndApprovedRevision(string status)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, material, "6.00");
        await PostResultAsync(manager, Delivery(material, "6.00"));
        var issue = IssueId(await PostIssueOkAsync(manager,
            new IssueBody([UnreservedJobLine(job, requirement, material.Material, "6.00")])));
        // Model a reviewed terminal state that has no outstanding reservation. The runtime cannot perform this update.
        await database.ExecuteAsMigratorAsync("UPDATE ims.jobs SET status = $2, version = version + 1 WHERE id = $1", job, status);
        var before = await database.ReadScalarAsMigratorAsync<string>("SELECT to_jsonb(j)::text FROM ims.jobs j WHERE id = $1", job);

        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(issue, "0.25", "Verified offcut reusable for a shorter component")]));
        await AssertReconciledAsync(database, material.Material, 0.25m, 0m, physicalVersion: 3, version: 4);
        Assert.Equal(5.75m, await database.ReadScalarAsMigratorAsync<decimal>("SELECT ims.effective_net_issued($1)", requirement));
        Assert.Equal(before, await database.ReadScalarAsMigratorAsync<string>("SELECT to_jsonb(j)::text FROM ims.jobs j WHERE id = $1", job));
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>("SELECT count(*) FROM ims.reservations WHERE job_id = $1", job));
    }

    [Fact]
    public async Task AlreadyArchivedHistoricalSourceRemainsReadableAndCannotRestoreStock()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await EstablishWithReceiptAsync(manager, approver, 0, "2");
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody([NonJobLine(material.Material, "2", "Workshop use")])));
        using (var archive = await WriteAsync(manager, HttpMethod.Post, $"{Materials}/{material.Material}/archive",
            new { expectedVersion = "0", reason = "Retire unused catalogue entry" }))
            await RequireJsonAsync(archive, HttpStatusCode.OK);

        var key = Guid.NewGuid();
        using (var response = await PostReturnAsync(manager, new ReturnBody([new ReturnLine(issue, "1")]), key))
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "stock.returnSourceIneligible");
        await AssertNoReceiptAsync(database, key);
        Assert.Equal("2", (await GetAsync(manager, History(issue))).GetProperty("remainingDispositionCapacity").GetString());
        await AssertReconciledAsync(database, material.Material, 0m, 0m, physicalVersion: 2, version: 2);
    }
}
