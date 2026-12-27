using System.Globalization;
using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobClosureTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class StockControlTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string WriteOffs = Stock + "/write-off-requests";
    private const string Waste = Stock + "/post-issue-waste-requests";
    private const string PrivateNote = "Verified physical evidence and segregated the affected stock at the workshop.";
    private const string PrivateReference = "Synthetic-private-inspection-sheet";
    private static readonly object Evidence = new { kind = "inspection", reference = PrivateReference };

    [Theory]
    [InlineData(0, "2", "1", "7", "5")]
    [InlineData(2, "2.25", "1.10", "6.90", "4.65")]
    public async Task WriteOffRequiresAppointmentAndPostsExactlyOneDeduction(int precision, string reserve, string quantity,
        string expectedOnHand, string expectedAvailable)
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockWriteOffRequest, PermissionKeys.DirectorDecide);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        using var unappointed = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var otherRequester = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockWriteOffRequest);
        var item = await EstablishWithReceiptAsync(operatorAccount, director, precision, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(operatorAccount, item, "3");
        await PostResultAsync(operatorAccount, Delivery(item, "8"));
        await ReserveOkAsync(operatorAccount, job, new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, reserve)]));
        var before = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");

        if (precision == 2)
        {
            using var invalid = await WriteAsync(operatorAccount, HttpMethod.Post, WriteOffs, WriteOffBody(item, before, "1.105"));
            await AssertProblemAsync(invalid, HttpStatusCode.UnprocessableEntity, "quantity.precision");
        }
        using (var noGrant = await WriteAsync(unappointed, HttpMethod.Post, WriteOffs, WriteOffBody(item, before, quantity)))
            await AssertProblemAsync(noGrant, HttpStatusCode.Forbidden, "auth.forbidden");

        var request = await CreateAsync(operatorAccount, WriteOffs, WriteOffBody(item, before, quantity));
        var path = $"{WriteOffs}/{RequestId(request)}";
        Assert.Equal("pending", Summary(request).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, request.GetProperty("reviewToken").ValueKind);
        await AssertReconciledAsync(database, item.Material, 8, Parse(reserve), physicalVersion: 1, version: 3);
        Assert.Contains(RequestId(request), Items(await GetAsync(operatorAccount, $"{WriteOffs}?scope=mine&status=pending"))
            .Select(Id));
        Assert.DoesNotContain(RequestId(request), Items(await GetAsync(otherRequester, $"{WriteOffs}?scope=mine")).Select(Id));
        using (var hidden = await otherRequester.Client.GetAsync(path))
            await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "resource.notFound");
        using (var noQueue = await otherRequester.Client.GetAsync($"{WriteOffs}?scope=review"))
            await AssertProblemAsync(noQueue, HttpStatusCode.Forbidden, "auth.forbidden");
        Assert.Contains(RequestId(request), Items(await GetAsync(director, $"{WriteOffs}?scope=review&materialId={item.Material}")).Select(Id));

        var body = Approval(await GetAsync(director, path));
        using (var self = await WriteAsync(operatorAccount, HttpMethod.Post, path + "/approve", body))
            await AssertProblemAsync(self, HttpStatusCode.Forbidden, "control.independentReviewerRequired");
        using (var noAppointment = await WriteAsync(unappointed, HttpMethod.Post, path + "/approve", body))
            await AssertProblemAsync(noAppointment, HttpStatusCode.Forbidden, "auth.forbidden");

        var key = Guid.NewGuid();
        using var approved = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
        var posted = await RequireJsonAsync(approved, HttpStatusCode.OK);
        var effect = posted.GetProperty("effect");
        Assert.Equal(Parse(expectedOnHand), Quantity(effect, "onHand"));
        Assert.Equal(Parse(reserve), Quantity(effect, "reserved"));
        Assert.Equal(Parse(expectedAvailable), Quantity(effect, "available"));
        Assert.Equal(-Parse(quantity), Quantity(effect, "quantityDelta"));
        Assert.Equal("posted", Summary(posted).GetProperty("status").GetString());
        var history = await GetAsync(unappointed, $"{Postings}/{effect.GetProperty("postingId").GetGuid()}");
        Assert.Equal("in_stock_waste", history.GetProperty("kind").GetString());
        Assert.DoesNotContain(PrivateNote, history.GetRawText());
        Assert.DoesNotContain(PrivateReference, history.GetRawText());
        Assert.Equal(-Parse(quantity), Quantity(Assert.Single(history.GetProperty("movements").EnumerateArray()), "quantityDelta"));
        await AssertReconciledAsync(database, item.Material, Parse(expectedOnHand), Parse(reserve), physicalVersion: 2, version: 4);

        using var replay = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(posted.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        Assert.Equal(posted.GetRawText(), (await GetAsync(director, path)).GetRawText());
        using (var changed = await WriteAsync(director, HttpMethod.Post, path + "/approve", body with { reason = "Changed decision." }, key))
            await AssertProblemAsync(changed, HttpStatusCode.Conflict, "operation.keyConflict");
        using (var decided = await WriteAsync(director, HttpMethod.Post, path + "/reject", Rejection))
            await AssertProblemAsync(decided, HttpStatusCode.Conflict, "control.requestDecided");
        Assert.Contains((await GetAsync(director, $"/api/v1/operations/{key}")).GetProperty("resultReferences").EnumerateArray(),
            row => row.GetProperty("type").GetString() == "write_off_request" && Id(row) == RequestId(request));
        using (var other = await operatorAccount.Client.GetAsync($"/api/v1/operations/{key}"))
            await AssertProblemAsync(other, HttpStatusCode.NotFound, "resource.notFound");

        await database.ExecuteAsMigratorAsync("""
            UPDATE identity.stock_control_appointments SET revoked_at = statement_timestamp(), revocation_reference = 'Synthetic revocation'
            WHERE user_id = $1 AND permission_key = 'controls.director.decide'
            """, director.Staff.Id);
        using var afterRevoke = await SignInAsync(host, StaffRoles.ManagementApprover, director.Staff);
        using (var denied = await WriteAsync(afterRevoke, HttpMethod.Post, path + "/approve", body, key))
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        using (var hiddenRecovery = await afterRevoke.Client.GetAsync($"/api/v1/operations/{key}"))
            await AssertProblemAsync(hiddenRecovery, HttpStatusCode.NotFound, "resource.notFound");
    }

    [Fact]
    public async Task ReservationReleaseRequiresFreshWriteOffEvidenceAndOutdatedRequestCanBeRejected()
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockWriteOffRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var item = await EstablishWithReceiptAsync(operatorAccount, director, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(operatorAccount, item, "2");
        await PostResultAsync(operatorAccount, Delivery(item, "8"));
        var reservation = ReservationId(await ReserveOkAsync(operatorAccount, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "2")])));
        var request = await CreateAsync(operatorAccount, WriteOffs, WriteOffBody(item, await GetAsync(operatorAccount, $"{Balances}/{item.Material}"), "7"));
        var path = $"{WriteOffs}/{RequestId(request)}";
        var reviewed = await GetAsync(director, path);
        Assert.Equal("stock.insufficientAvailable", reviewed.GetProperty("approvalBlocker").GetString());
        var key = Guid.NewGuid();
        using (var denied = await WriteAsync(director, HttpMethod.Post, path + "/approve", Approval(reviewed), key))
            await AssertProblemAsync(denied, HttpStatusCode.Conflict, "stock.insufficientAvailable");
        await AssertNoReceiptAsync(database, key);
        await AssertReconciledAsync(database, item.Material, 8, 2, 1, 3);

        await ReleaseOkAsync(operatorAccount, job, new ReleaseBody("1", "Synthetic authorized allocation release",
            [new ReleaseLine(reservation, requirement, item.Material, "1", "0")]));
        var now = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        Assert.Equal("1", now.GetProperty("physicalVersion").GetString());
        using (var stale = await WriteAsync(director, HttpMethod.Post, path + "/approve", Approval(reviewed)))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "control.staleReview");
        using (var reject = await WriteAsync(director, HttpMethod.Post, path + "/reject", Rejection))
        {
            var rejected = await RequireJsonAsync(reject, HttpStatusCode.OK);
            Assert.Equal("rejected", Summary(rejected).GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, rejected.GetProperty("effect").ValueKind);
        }
        await AssertReconciledAsync(database, item.Material, 8, 1, 1, 4);
        var successor = await CreateAsync(operatorAccount, WriteOffs,
            WriteOffBody(item, now, "7") with { supersedesRequestId = RequestId(request) });
        Assert.Equal(RequestId(request), successor.GetProperty("supersedesRequestId").GetGuid());
        var freshPath = $"{WriteOffs}/{RequestId(successor)}";
        using var posted = await WriteAsync(director, HttpMethod.Post, freshPath + "/approve", Approval(await GetAsync(director, freshPath)));
        await RequireJsonAsync(posted, HttpStatusCode.OK);
        await AssertReconciledAsync(database, item.Material, 1, 1, 2, 5);
    }

    [Fact]
    public async Task WasteAndReturnsShareOneSourceBudgetWithoutAnotherStockPosting()
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockPostIssueWasteRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        var (item, job, issue) = await IssueThreeAsync(operatorAccount, director);
        await ReturnOkAsync(operatorAccount, new ReturnBody([new ReturnLine(issue, "1")]));
        var initial = await GetAsync(operatorAccount, History(issue));
        Assert.Equal(2, Quantity(initial, "remainingDispositionCapacity"));
        var oldReadiness = await ReadinessAsync(operatorAccount, job);
        var before = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        var request = await CreateWasteAsync(operatorAccount, issue, "1");
        var path = $"{Waste}/{RequestId(request)}";
        Assert.Equal(initial.GetRawText(), (await GetAsync(operatorAccount, History(issue))).GetRawText());
        var body = Approval(await GetAsync(director, path));
        var key = Guid.NewGuid();
        using var approval = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
        var posted = await RequireJsonAsync(approval, HttpStatusCode.OK);
        Assert.Equal(posted.GetRawText(), (await GetAsync(director, path)).GetRawText());
        using var replay = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
        Assert.Equal(posted.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));

        var after = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        foreach (var field in new[] { "onHand", "reserved", "available", "version", "physicalVersion" })
            Assert.Equal(before.GetProperty(field).GetRawText(), after.GetProperty(field).GetRawText());
        await AssertReconciledAsync(database, item.Material, 8, 0, physicalVersion: 3, version: 5);
        var history = await GetAsync(viewer, History(issue));
        Assert.Equal(1, Quantity(history, "effectiveReturnedQuantity"));
        Assert.Equal(1, Quantity(history, "effectivePostIssueWasteQuantity"));
        Assert.Equal(1, Quantity(history, "remainingDispositionCapacity"));
        var wasteRow = Assert.Single(Items(history.GetProperty("dispositions")), row => row.GetProperty("kind").GetString() == "post_issue_waste");
        Assert.Equal(JsonValueKind.Null, wasteRow.GetProperty("returnMovementId").ValueKind);
        Assert.Equal(JsonValueKind.Null, wasteRow.GetProperty("reason").ValueKind);
        Assert.DoesNotContain(PrivateReference, history.GetRawText());
        var readiness = await ReadinessAsync(operatorAccount, job);
        Assert.NotEqual(oldReadiness.GetProperty("reviewToken").GetString(), readiness.GetProperty("reviewToken").GetString());
        Assert.Equal("job.wasteSettlementRequired", readiness.GetProperty("completionBlocker").GetString());
        Assert.Equal("job.wasteSettlementRequired", readiness.GetProperty("cancellationBlocker").GetString());
        var entry = Assert.Single(readiness.GetProperty("requirements").EnumerateArray());
        Assert.Equal(2, Quantity(entry, "effectiveNetIssued"));
        Assert.Equal(1, Quantity(entry, "effectivePostIssueWaste"));
        Assert.Equal(1, Quantity(entry, "nonWasteNetIssued"));
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM ims.stock_postings AS posting
            JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
            WHERE receipt.client_operation_id = $1
            """, key));

        var refusedKey = Guid.NewGuid();
        using (var refused = await PostReturnAsync(operatorAccount, new ReturnBody([new ReturnLine(issue, "2")]), refusedKey))
            await AssertProblemAsync(refused, HttpStatusCode.Conflict, "stock.dispositionCapacity");
        await AssertNoReceiptAsync(database, refusedKey);
        await ReturnOkAsync(operatorAccount, new ReturnBody([new ReturnLine(issue, "1")]));
        Assert.Equal(0, Quantity(await GetAsync(viewer, History(issue)), "remainingDispositionCapacity"));
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.issue_dispositions WHERE kind = 'post_issue_waste' AND issue_movement_id = $1", issue));
        using var hidden = await viewer.Client.GetAsync($"{Waste}/contexts/{issue}");
        await AssertProblemAsync(hidden, HttpStatusCode.Forbidden, "auth.forbidden");
    }

    [Fact]
    public async Task FullNetIssueStillRequiresWasteSettlementAndInvalidatesAnEarlierClosureReview()
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockPostIssueWasteRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var (_, job, issue) = await IssueThreeAsync(operatorAccount, director);
        var before = await ReadinessAsync(operatorAccount, job);
        Assert.True(before.GetProperty("canComplete").GetBoolean());
        var request = await CreateWasteAsync(operatorAccount, issue, "1");
        var path = $"{Waste}/{RequestId(request)}";
        Assert.Equal(before.GetProperty("reviewToken").GetString(), (await ReadinessAsync(operatorAccount, job)).GetProperty("reviewToken").GetString());
        using var posted = await WriteAsync(director, HttpMethod.Post, path + "/approve", Approval(await GetAsync(director, path)));
        await RequireJsonAsync(posted, HttpStatusCode.OK);

        using (var stale = await CloseAsync(operatorAccount, job, "complete", CompleteFrom(before)))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "job.staleClosureReview");
        var current = await ReadinessAsync(operatorAccount, job);
        Assert.False(current.GetProperty("canComplete").GetBoolean());
        var material = Assert.Single(current.GetProperty("requirements").EnumerateArray());
        Assert.Equal(Quantity(material, "approvedQuantity"), Quantity(material, "effectiveNetIssued"));
        Assert.Equal("job.wasteSettlementRequired", current.GetProperty("completionBlocker").GetString());
        using var blocked = await CloseAsync(operatorAccount, job, "complete", CompleteFrom(current));
        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "job.wasteSettlementRequired");
    }



    [Fact]
    public async Task ZeroAndPendingOpeningHaveNoWriteOffCapacityAndOffsettingMovementsInvalidateBasis()
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockWriteOffRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var item = await CreateItemAsync(operatorAccount);
        var pendingBalance = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        using (var pending = await WriteAsync(operatorAccount, HttpMethod.Post, WriteOffs, WriteOffBody(item, pendingBalance, "1")))
            await AssertProblemAsync(pending, HttpStatusCode.Conflict, "stock.openingRequired");
        await EstablishAsync(operatorAccount, director, OpeningLine(item, "0"));
        var zero = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        using (var unavailable = await WriteAsync(operatorAccount, HttpMethod.Post, WriteOffs, WriteOffBody(item, zero, "1")))
            await AssertProblemAsync(unavailable, HttpStatusCode.Conflict, "stock.insufficientOnHand");
        await PostResultAsync(operatorAccount, Delivery(item, "8"));

        var request = await CreateAsync(operatorAccount, WriteOffs, WriteOffBody(item, await GetAsync(operatorAccount, $"{Balances}/{item.Material}"), "1"));
        var path = $"{WriteOffs}/{RequestId(request)}";
        var decision = Approval(await GetAsync(director, path));
        await PostResultAsync(operatorAccount, Delivery(item, "1"));
        await PostIssueOkAsync(operatorAccount, new IssueBody([NonJobLine(item.Material, "1", "Synthetic workshop maintenance")]));
        using (var stale = await WriteAsync(director, HttpMethod.Post, path + "/approve", decision))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "control.staleReview");
        await AssertReconciledAsync(database, item.Material, 8, 0, 3, 4);
    }

    [Fact]
    public async Task WasteRejectsNonJobAndTerminalSourcesAndPreservesRejectedHistory()
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockPostIssueWasteRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var (item, job, issue) = await IssueThreeAsync(operatorAccount, director);
        var nonJobIssue = IssueId(await PostIssueOkAsync(operatorAccount,
            new IssueBody([NonJobLine(item.Material, "1", "Synthetic workshop maintenance")])));
        using (var hidden = await operatorAccount.Client.GetAsync($"{Waste}/contexts/{nonJobIssue}"))
            await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "resource.notFound");
        var request = await CreateWasteAsync(operatorAccount, issue, "1");
        var path = $"{Waste}/{RequestId(request)}";
        var approval = Approval(await GetAsync(director, path));
        await CloseOkAsync(operatorAccount, job, "complete", CompleteFrom(await ReadinessAsync(operatorAccount, job)));
        using (var denied = await WriteAsync(director, HttpMethod.Post, path + "/approve", approval))
            await AssertProblemAsync(denied, HttpStatusCode.Conflict, "control.variantUnavailable");
        using (var denied = await operatorAccount.Client.GetAsync($"{Waste}/contexts/{issue}"))
        {
            var context = await RequireJsonAsync(denied, HttpStatusCode.OK);
            Assert.False(context.GetProperty("eligible").GetBoolean());
            Assert.Equal("control.variantUnavailable", context.GetProperty("blocker").GetString());
        }
        using var reject = await WriteAsync(director, HttpMethod.Post, path + "/reject", Rejection);
        var result = await RequireJsonAsync(reject, HttpStatusCode.OK);
        Assert.Equal("rejected", Summary(result).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("effect").ValueKind);
        Assert.Equal(3, Quantity(await GetAsync(operatorAccount, History(issue)), "remainingDispositionCapacity"));
    }

    [Theory]
    [InlineData("same request")]
    [InlineData("same stock")]
    [InlineData("receipt")]
    [InlineData("issue")]
    [InlineData("release")]
    [InlineData("adjustment")]
    public async Task WriteOffSharesCanonicalPositionGateWithConcurrentEffects(string competitor)
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockWriteOffRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        using var otherReviewer = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var item = await EstablishWithReceiptAsync(operatorAccount, director, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(operatorAccount, item, "2");
        await PostResultAsync(operatorAccount, Delivery(item, "8"));
        var reservation = ReservationId(await ReserveOkAsync(operatorAccount, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "2")])));
        var before = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        var first = await CreateAsync(operatorAccount, WriteOffs, WriteOffBody(item, before, "1"));
        var path = $"{WriteOffs}/{RequestId(first)}";
        var firstBody = Approval(await GetAsync(director, path));
        Func<Task<HttpResponseMessage>> second;
        if (competitor is "same request" or "same stock")
        {
            var competingRequest = competitor == "same request" ? first
                : await CreateAsync(operatorAccount, WriteOffs, WriteOffBody(item, before, "2"));
            var otherPath = $"{WriteOffs}/{RequestId(competingRequest)}";
            var otherBody = Approval(await GetAsync(otherReviewer, otherPath));
            second = () => WriteAsync(otherReviewer, HttpMethod.Post, otherPath + "/approve", otherBody);
        }
        else if (competitor == "adjustment")
        {
            using var observed = await WriteAsync(operatorAccount, HttpMethod.Post, Stock + "/counts", new
            {
                materialId = item.Material, observedQuantity = "6",
                expectedPhysicalVersion = before.GetProperty("physicalVersion").GetString()
            });
            var count = Id(await RequireJsonAsync(observed, HttpStatusCode.Created));
            using var requested = await WriteAsync(operatorAccount, HttpMethod.Post, Stock + "/adjustments", new
            {
                countId = count, reason = "Synthetic physical discrepancy."
            });
            var adjustment = Id(await RequireJsonAsync(requested, HttpStatusCode.Created));
            second = () => WriteAsync(otherReviewer, HttpMethod.Post, $"{Stock}/adjustments/{adjustment}/approve",
                new { expectedVersion = "0", reason = "Synthetic independent adjustment review." });
        }
        else
        {
            second = competitor switch
            {
                "receipt" => () => WriteAsync(operatorAccount, HttpMethod.Post, Stock + "/receipts", Delivery(item, "1")),
                "issue" => () => PostIssueAsync(operatorAccount, new IssueBody([
                    NonJobLine(item.Material, "2", "Synthetic workshop maintenance", before.GetProperty("version").GetString())
                ])),
                "release" => () => ReleaseAsync(operatorAccount, job, new ReleaseBody("1", "Synthetic allocation release",
                    [new ReleaseLine(reservation, requirement, item.Material, "1", "0")])),
                _ => throw new ArgumentOutOfRangeException(nameof(competitor))
            };
        }

        var pair = await CompeteAsync(item.Material,
            () => WriteAsync(director, HttpMethod.Post, path + "/approve", firstBody), second);
        using var firstReply = pair.First;
        using var secondReply = pair.Second;
        Assert.True(firstReply.IsSuccessStatusCode || secondReply.IsSuccessStatusCode);
        if (competitor is "same request" or "same stock" or "issue" or "adjustment")
            Assert.NotEqual(firstReply.IsSuccessStatusCode, secondReply.IsSuccessStatusCode);
        if (!firstReply.IsSuccessStatusCode)
            await AssertProblemAsync(firstReply, HttpStatusCode.Conflict,
                competitor == "same request" ? "control.requestDecided" : "control.staleReview");
        if (competitor == "same request" && !secondReply.IsSuccessStatusCode)
            await AssertProblemAsync(secondReply, HttpStatusCode.Conflict, "control.requestDecided");

        var after = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        var secondDelta = secondReply.IsSuccessStatusCode ? competitor switch
        {
            "same request" => -1, "same stock" or "issue" or "adjustment" => -2, "receipt" => 1, _ => 0
        } : 0;
        var expectedH = 8 + (firstReply.IsSuccessStatusCode ? -1 : 0) + secondDelta;
        var expectedR = competitor == "release" && secondReply.IsSuccessStatusCode ? 1 : 2;
        Assert.Equal(expectedH, Quantity(after, "onHand"));
        Assert.Equal(expectedR, Quantity(after, "reserved"));
        Assert.Equal(expectedH - expectedR, Quantity(after, "available"));
    }

    [Theory]
    [InlineData("return")]
    [InlineData("waste")]
    [InlineData("close")]
    public async Task WasteSharesJobAndSourceGatesWithCompetingCommands(string competitor)
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockPostIssueWasteRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        using var secondDirector = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var (item, job, issue) = await IssueThreeAsync(operatorAccount, director);
        var first = await CreateWasteAsync(operatorAccount, issue, "2");
        var path = $"{Waste}/{RequestId(first)}";
        var body = Approval(await GetAsync(director, path));
        Func<Task<HttpResponseMessage>> second;
        if (competitor == "waste")
        {
            var other = await CreateWasteAsync(operatorAccount, issue, "2");
            var otherPath = $"{Waste}/{RequestId(other)}";
            var otherBody = Approval(await GetAsync(secondDirector, otherPath));
            second = () => WriteAsync(secondDirector, HttpMethod.Post, otherPath + "/approve", otherBody);
        }
        else if (competitor == "close")
        {
            var closure = CompleteFrom(await ReadinessAsync(operatorAccount, job));
            second = () => CloseAsync(operatorAccount, job, "complete", closure);
        }
        else
        {
            second = () => PostReturnAsync(operatorAccount, new ReturnBody([new ReturnLine(issue, "2")]));
        }

        var pair = await CompeteAsync(item.Material, () => WriteAsync(director, HttpMethod.Post, path + "/approve", body), second);
        using var firstReply = pair.First;
        using var secondReply = pair.Second;
        Assert.NotEqual(firstReply.IsSuccessStatusCode, secondReply.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, firstReply.IsSuccessStatusCode ? secondReply.StatusCode : firstReply.StatusCode);
        var history = await GetAsync(operatorAccount, History(issue));
        Assert.Equal(competitor == "close" && secondReply.IsSuccessStatusCode ? 3 : 1, Quantity(history, "remainingDispositionCapacity"));
        var balance = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        Assert.Equal(competitor == "return" && secondReply.IsSuccessStatusCode ? 9 : 7, Quantity(balance, "onHand"));
        Assert.Equal(0, Quantity(balance, "reserved"));
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestInsertFailureRollsBackTheClaimAndAllowsIdenticalRetry(bool waste)
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager,
            PermissionKeys.StockWriteOffRequest, PermissionKeys.StockPostIssueWasteRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var table = waste ? "ims.post_issue_waste_requests" : "ims.stock_write_off_requests";
        var collection = waste ? Waste : WriteOffs;
        object body;
        if (waste)
        {
            var (_, _, issue) = await IssueThreeAsync(operatorAccount, director);
            var source = await GetAsync(operatorAccount, $"{Waste}/contexts/{issue}");
            body = new
            {
                issueMovementId = issue, quantity = "1", expectedSourceToken = source.GetProperty("sourceToken").GetString(),
                expectedJobVersion = source.GetProperty("jobVersion").GetString(), verificationNote = PrivateNote,
                reason = "Verified damage after issue.", evidence = Evidence
            };
        }
        else
        {
            var item = await EstablishWithReceiptAsync(operatorAccount, director, 0, "8");
            body = WriteOffBody(item, await GetAsync(operatorAccount, $"{Balances}/{item.Material}"), "1");
        }
        var operation = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT synthetic_stock_control_failure CHECK (false) NOT VALID");
        try
        {
            using var failed = await WriteAsync(operatorAccount, HttpMethod.Post, collection, body, operation);
            await AssertProblemAsync(failed, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, operation);
            Assert.Empty(Items(await GetAsync(operatorAccount, collection)));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT synthetic_stock_control_failure");
        }
        using var retry = await WriteAsync(operatorAccount, HttpMethod.Post, collection, body, operation);
        var pending = await RequireJsonAsync(retry, HttpStatusCode.Created);
        Assert.Equal(RequestId(pending), Id(Assert.Single(Items(await GetAsync(operatorAccount, collection)))));
    }

    [Theory]
    [InlineData("control.operation_receipts", "action <> 'ApproveInStockWriteOffRequest'")]
    [InlineData("ims.stock_movements", "kind <> 'in_stock_waste'")]
    [InlineData("ims.stock_positions", "on_hand <> 9")]
    [InlineData("ims.stock_write_off_decisions", "outcome <> 'posted'")]
    [InlineData("control.audit_events", "action <> 'ApproveInStockWriteOffRequest'")]
    [InlineData("control.operation_receipts", "action <> 'ApproveInStockWriteOffRequest' OR committed_at IS NULL")]
    public async Task FailedWriteOffLeavesNoEffectAndTheSameKeyCanRetry(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockWriteOffRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var item = await EstablishWithReceiptAsync(operatorAccount, director, 0, "10");
        var balance = await GetAsync(operatorAccount, $"{Balances}/{item.Material}");
        var request = await CreateAsync(operatorAccount, WriteOffs, WriteOffBody(item, balance, "1"));
        var path = $"{WriteOffs}/{RequestId(request)}";
        var body = Approval(await GetAsync(director, path));
        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT synthetic_stock_control_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var fail = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
            await AssertProblemAsync(fail, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            Assert.Equal("pending", Summary(await GetAsync(operatorAccount, path)).GetProperty("status").GetString());
            await AssertReconciledAsync(database, item.Material, 10, 0, 1, 1);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT synthetic_stock_control_failure");
        }

        using var retry = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
        await RequireJsonAsync(retry, HttpStatusCode.OK);
        await AssertReconciledAsync(database, item.Material, 9, 0, 2, 2);
    }

    [Theory]
    [InlineData("ims.issue_dispositions", "kind <> 'post_issue_waste'")]
    [InlineData("control.audit_events", "action <> 'ApprovePostIssueWasteRequest'")]
    [InlineData("control.operation_receipts", "action <> 'ApprovePostIssueWasteRequest' OR committed_at IS NULL")]
    public async Task FailedWasteRetainsPriorJobReviewAndCanRetry(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.StockPostIssueWasteRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var (item, job, issue) = await IssueThreeAsync(operatorAccount, director);
        var prior = await ReadinessAsync(operatorAccount, job);
        var request = await CreateWasteAsync(operatorAccount, issue, "1");
        var path = $"{Waste}/{RequestId(request)}";
        var body = Approval(await GetAsync(director, path));
        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT synthetic_stock_control_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var fail = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
            await AssertProblemAsync(fail, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            Assert.Equal("pending", Summary(await GetAsync(operatorAccount, path)).GetProperty("status").GetString());
            Assert.Equal(3, Quantity(await GetAsync(operatorAccount, History(issue)), "remainingDispositionCapacity"));
            Assert.Equal(prior.GetProperty("reviewToken").GetString(), (await ReadinessAsync(operatorAccount, job)).GetProperty("reviewToken").GetString());
            await AssertReconciledAsync(database, item.Material, 7, 0, 2, 4);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT synthetic_stock_control_failure");
        }

        using var retry = await WriteAsync(director, HttpMethod.Post, path + "/approve", body, key);
        await RequireJsonAsync(retry, HttpStatusCode.OK);
        Assert.Equal(2, Quantity(await GetAsync(operatorAccount, History(issue)), "remainingDispositionCapacity"));
        Assert.NotEqual(prior.GetProperty("reviewToken").GetString(), (await ReadinessAsync(operatorAccount, job)).GetProperty("reviewToken").GetString());
    }

    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> CompeteAsync(Guid material,
        Func<Task<HttpResponseMessage>> startFirst, Func<Task<HttpResponseMessage>> startSecond)
    {
        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync();
        await using var held = await connection.BeginTransactionAsync();
        await using var hold = new NpgsqlCommand("SELECT material_id FROM ims.stock_positions WHERE material_id = $1 FOR NO KEY UPDATE", connection, held);
        hold.Parameters.AddWithValue(material);
        Assert.Equal(material, await hold.ExecuteScalarAsync());
        var first = startFirst();
        var second = startSecond();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var monitor = new NpgsqlConnection(database.Runtime);
            await monitor.OpenAsync(timeout.Token);
            await using var waiting = new NpgsqlCommand("""
                WITH RECURSIVE wait_chain(pid) AS (
                    SELECT $1::integer
                    UNION
                    SELECT activity.pid FROM wait_chain JOIN pg_catalog.pg_stat_activity activity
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
            await held.RollbackAsync();
        }
        return (await first, await second);
    }

    [Fact]
    public async Task ReturnsAndWastageReportListsEachApprovedEventOnceWithUnitTotals()
    {
        await using var host = database.CreateHost();
        using var operatorAccount = await AppointAsync(host, StaffRoles.FactoryManager,
            PermissionKeys.StockPostIssueWasteRequest, PermissionKeys.StockWriteOffRequest);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var (item, job, issue) = await IssueThreeAsync(operatorAccount, director);
        await ReturnOkAsync(operatorAccount, new ReturnBody([new ReturnLine(issue, "1")]));
        var waste = await CreateWasteAsync(operatorAccount, issue, "1");
        var wastePath = $"{Waste}/{RequestId(waste)}";
        using (var approved = await WriteAsync(director, HttpMethod.Post, wastePath + "/approve", Approval(await GetAsync(director, wastePath))))
            await RequireJsonAsync(approved, HttpStatusCode.OK);
        var writeOff = await CreateAsync(operatorAccount, WriteOffs,
            WriteOffBody(item, await GetAsync(operatorAccount, $"{Balances}/{item.Material}"), "2"));
        var writeOffPath = $"{WriteOffs}/{RequestId(writeOff)}";
        using (var approved = await WriteAsync(director, HttpMethod.Post, writeOffPath + "/approve", Approval(await GetAsync(director, writeOffPath))))
            await RequireJsonAsync(approved, HttpStatusCode.OK);
        // A pending request is not an event and must not appear in the report.
        await CreateAsync(operatorAccount, WriteOffs, WriteOffBody(item, await GetAsync(operatorAccount, $"{Balances}/{item.Material}"), "1"));

        const string report = "/api/v1/reports/returns-waste";
        var result = await GetAsync(director, $"{report}?materialId={item.Material}");
        Assert.Equal("range", result.GetProperty("basis").GetString());
        Assert.Equal(3, result.GetProperty("totalCount").GetInt32());
        var rows = Items(result).ToDictionary(row => row.GetProperty("kind").GetString()!);
        Assert.Equal(["in_stock_waste", "post_issue_waste", "reusable_return"], rows.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(1m, Quantity(rows["reusable_return"], "quantity"));
        Assert.Equal("increase", rows["reusable_return"].GetProperty("stockEffect").GetString());
        Assert.Equal(issue, rows["reusable_return"].GetProperty("issueMovementId").GetGuid());
        Assert.Equal(job, rows["reusable_return"].GetProperty("jobId").GetGuid());
        Assert.Equal(1m, Quantity(rows["post_issue_waste"], "quantity"));
        Assert.Equal("none", rows["post_issue_waste"].GetProperty("stockEffect").GetString());
        Assert.Equal(JsonValueKind.Null, rows["post_issue_waste"].GetProperty("postingId").ValueKind);
        Assert.Equal(job, rows["post_issue_waste"].GetProperty("jobId").GetGuid());
        Assert.Equal(2m, Quantity(rows["in_stock_waste"], "quantity"));
        Assert.Equal("decrease", rows["in_stock_waste"].GetProperty("stockEffect").GetString());
        Assert.Equal(JsonValueKind.Null, rows["in_stock_waste"].GetProperty("jobId").ValueKind);
        Assert.DoesNotContain(PrivateNote, result.GetRawText());
        Assert.DoesNotContain(PrivateReference, result.GetRawText());
        var total = Assert.Single(result.GetProperty("materialTotals").EnumerateArray());
        Assert.Equal(item.Unit, total.GetProperty("baseUnitId").GetGuid());
        Assert.Equal(1m, Quantity(total, "reusableReturned"));
        Assert.Equal(2m, Quantity(total, "inStockWaste"));
        Assert.Equal(1m, Quantity(total, "postIssueWaste"));

        // Totals describe the whole filtered set, not only the page.
        var paged = await GetAsync(director, $"{report}?materialId={item.Material}&pageSize=1&page=2");
        Assert.Single(Items(paged));
        Assert.Equal(total.GetRawText(), Assert.Single(paged.GetProperty("materialTotals").EnumerateArray()).GetRawText());
        var typed = Assert.Single(Items(await GetAsync(operatorAccount, $"{report}?materialId={item.Material}&type=post_issue_waste")));
        Assert.Equal(rows["post_issue_waste"].GetRawText(), typed.GetRawText());
        var date = rows["in_stock_waste"].GetProperty("effectiveDate").GetString();
        Assert.Equal(3, (await GetAsync(director, $"{report}?materialId={item.Material}&from={date}&to={date}")).GetProperty("totalCount").GetInt32());
        var tomorrow = DateOnly.Parse(date!, CultureInfo.InvariantCulture).AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Empty(Items(await GetAsync(director, $"{report}?materialId={item.Material}&from={tomorrow}")));

        var usage = Assert.Single(Items(await GetAsync(director, $"/api/v1/reports/job-usage?jobId={job}")));
        Assert.Equal(3m, Quantity(usage, "grossIssued"));
        Assert.Equal(1m, Quantity(usage, "reusableReturned"));
        Assert.Equal(2m, Quantity(usage, "netIssued"));
        Assert.Equal(1m, Quantity(usage, "postIssueWaste"));
    }

    private async Task<(Item Item, Guid Job, Guid Issue)> IssueThreeAsync(SignedIn operatorAccount, SignedIn director)
    {
        var item = await EstablishWithReceiptAsync(operatorAccount, director, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(operatorAccount, item, "3");
        await PostResultAsync(operatorAccount, Delivery(item, "10"));
        var reservation = ReservationId(await ReserveOkAsync(operatorAccount, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")])));
        var issued = await PostIssueOkAsync(operatorAccount,
            new IssueBody([ReservedLine(job, requirement, item.Material, "3", new IssueAlloc(reservation, "3", "0"))]));
        return (item, job, IssueId(issued));
    }

    [Fact]
    public async Task ApprovedWasteReplacementPostsOneBoundIssueAndKeepsItsSourceBudgetAfterReturn()
    {
        await using var host = database.CreateHost();
        using var originalSender = await AppointAsync(host, StaffRoles.FactoryManager,
            PermissionKeys.StockPostIssueWasteRequest, PermissionKeys.DirectorDecide);
        await ChangeStaffAsync(host, originalSender.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.ManagementApprover)).Succeeded));
        using var sender = await SignInAsync(host, StaffRoles.FactoryManager, originalSender.Staff);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        using var unappointed = await SignInAsync(host, StaffRoles.ManagementApprover);
        var (item, job, issue) = await IssueThreeAsync(sender, director);
        var wasteRequest = await CreateWasteAsync(sender, issue, "1");
        var wastePath = $"{Waste}/{RequestId(wasteRequest)}";
        using var wasteDecision = await WriteAsync(director, HttpMethod.Post, wastePath + "/approve",
            Approval(await GetAsync(director, wastePath)));
        var waste = (await RequireJsonAsync(wasteDecision, HttpStatusCode.OK)).GetProperty("effect").GetProperty("dispositionId").GetGuid();
        var collection = $"/api/v1/jobs/{job}/waste-replacement-requests";
        var sourcePath = $"{collection}/sources/{waste}";
        var basis = await GetAsync(sender, sourcePath);
        var body = new { wasteId = waste, quantity = "1", expectedBasisToken = basis.GetProperty("basisToken").GetString(),
            reason = "Replace verified material lost after the issue." };
        Assert.Equal(1, Quantity(basis, "unusedWasteQuantity"));
        using (var excessive = await WriteAsync(sender, HttpMethod.Post, collection, body with { quantity = "2" }))
            await AssertProblemAsync(excessive, HttpStatusCode.Conflict, "job.replacementCapacity");

        async Task<string> Submit()
        {
            using var response = await WriteAsync(sender, HttpMethod.Post, collection, body);
            return $"{collection}/{Id(await RequireJsonAsync(response, HttpStatusCode.Created))}";
        }

        var chosen = await Submit();
        var stale = await Submit();
        var reviewed = new { reviewToken = (await GetAsync(director, chosen)).GetProperty("reviewToken").GetString(),
            reason = "Verified the approved waste and available material." };
        var staleReview = reviewed with { reviewToken = (await GetAsync(director, stale)).GetProperty("reviewToken").GetString() };
        using (var self = await WriteAsync(sender, HttpMethod.Post, chosen + "/approve", reviewed))
            await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");
        using (var noAppointment = await WriteAsync(unappointed, HttpMethod.Post, chosen + "/approve", reviewed))
            await AssertProblemAsync(noAppointment, HttpStatusCode.Forbidden, "auth.forbidden");

        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync("""
            ALTER TABLE control.audit_events ADD CONSTRAINT test_reject_replacement_audit
                CHECK (action <> 'ApproveJobWasteReplacement') NOT VALID
            """);
        try
        {
            using var fail = await WriteAsync(director, HttpMethod.Post, chosen + "/approve", reviewed, key);
            Assert.Equal(HttpStatusCode.InternalServerError, fail.StatusCode);
            await AssertNoReceiptAsync(database, key);
            Assert.Equal("pending", (await GetAsync(director, chosen)).GetProperty("status").GetString());
            await AssertReconciledAsync(database, item.Material, 7, 0, physicalVersion: 2, version: 4);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT test_reject_replacement_audit");
        }

        using var approved = await WriteAsync(director, HttpMethod.Post, chosen + "/approve", reviewed, key);
        var posted = await RequireJsonAsync(approved, HttpStatusCode.OK);
        Assert.Equal("posted", posted.GetProperty("status").GetString());
        using var replay = await WriteAsync(director, HttpMethod.Post, chosen + "/approve", reviewed, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(posted.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        using (var duplicate = await WriteAsync(director, HttpMethod.Post, chosen + "/approve", reviewed))
            await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "job.replacementAlreadyDecided");
        using (var invalidated = await WriteAsync(director, HttpMethod.Post, stale + "/approve", staleReview))
            await AssertProblemAsync(invalidated, HttpStatusCode.Conflict, "control.staleReview");
        using var rejected = await WriteAsync(director, HttpMethod.Post, stale + "/reject", new { reason = "The reviewed source capacity changed." });
        Assert.Equal("rejected", (await RequireJsonAsync(rejected, HttpStatusCode.OK)).GetProperty("status").GetString());

        var movement = posted.GetProperty("decision").GetProperty("movementId").GetGuid();
        await AssertReconciledAsync(database, item.Material, 6, 0, physicalVersion: 3, version: 5);
        var after = await ReadinessAsync(sender, job);
        Assert.Equal("2", after.GetProperty("originalApprovedRevision").GetString());
        Assert.Equal("2", after.GetProperty("currentApprovedRevision").GetString());
        Assert.Equal("job.wasteSettlementRequired", after.GetProperty("completionBlocker").GetString());
        var requirement = Assert.Single(after.GetProperty("requirements").EnumerateArray());
        Assert.Equal(3, Quantity(requirement, "effectiveNetIssued"));
        Assert.Equal(1, Quantity(requirement, "effectiveWasteReplacement"));
        await AssertUsageAsync(sender, job, replacement: 1, replacementReturned: 0, overrun: 0, overrunReturned: 0);
        Assert.Equal(1, Quantity(await GetAsync(sender, sourcePath), "effectiveReplacements"));

        await ReturnOkAsync(sender, new ReturnBody([new ReturnLine(movement, "1")]));
        var restored = await GetAsync(sender, sourcePath);
        Assert.Equal(0, Quantity(restored, "effectiveReplacements"));
        Assert.Equal(0, Quantity(restored, "unusedWasteQuantity"));
        await AssertUsageAsync(sender, job, replacement: 1, replacementReturned: 1, overrun: 0, overrunReturned: 0);
        using (var exhausted = await WriteAsync(sender, HttpMethod.Post, collection,
            body with { expectedBasisToken = restored.GetProperty("basisToken").GetString() }))
            await AssertProblemAsync(exhausted, HttpStatusCode.Conflict, "job.replacementCapacity");
        await AssertReconciledAsync(database, item.Material, 7, 0, physicalVersion: 4, version: 6);
    }

    [Theory]
    [InlineData("completeUnderConsumption", "completed")]
    [InlineData("cancelWithIssuedMaterial", "cancelled")]
    public async Task ExceptionalClosureRequiresExactEvidenceAndReleasesOnlyUnusedReservations(string variant, string outcome)
    {
        await using var host = database.CreateHost();
        using var original = await AppointAsync(host, StaffRoles.FactoryManager, PermissionKeys.DirectorDecide);
        await ChangeStaffAsync(host, original.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.ManagementApprover)).Succeeded));
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager, original.Staff);
        using var appointed = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        using var unappointed = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var otherManager = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await EstablishWithReceiptAsync(manager, appointed, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        await PostResultAsync(manager, Delivery(item, "10"));
        var reservation = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")])));
        var source = IssueId(await PostIssueOkAsync(manager,
            new IssueBody([ReservedLine(job, requirement, item.Material, "1", new IssueAlloc(reservation, "1", "0"))])));
        var collection = $"/api/v1/jobs/{job}/exceptional-closure-requests";
        var basis = await GetAsync(manager, collection + "/basis");
        Assert.Equal(2, Quantity(Assert.Single(basis.GetProperty("reservations").EnumerateArray()), "quantity"));
        Assert.Contains(basis.GetProperty("activity").EnumerateArray(), row => Id(row) == source);
        var line = new
        {
            requirementId = requirement, accountedQuantity = "1", evidenceReference = "Synthetic site record 102, line 1",
            shortfallReason = outcome == "completed" ? "Verified site used only one unit" : null,
            retentionReason = outcome == "cancelled" ? "Site custodian retained the installed material and cannot reclaim it" : null
        };
        var body = new { variant, reviewToken = basis.GetProperty("reviewToken").GetString(), reason = "Reconciled material at site",
            lines = new[] { line }, confirmation = outcome == "completed" ? ClosureConfirmation : null };
        using (var denied = await WriteAsync(viewer, HttpMethod.Post, collection, body))
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        using (var wrong = await WriteAsync(manager, HttpMethod.Post, collection, body with { lines = new[] { line with { accountedQuantity = "2" } } }))
            await AssertProblemAsync(wrong, HttpStatusCode.UnprocessableEntity, "job.invalidMaterialSettlement");

        var request = await CreateJobExceptionAsync(manager, collection, body);
        var path = $"{collection}/{Id(request)}";
        using (var hidden = await otherManager.Client.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        var proof = new { reviewToken = (await GetAsync(appointed, path)).GetProperty("reviewToken").GetString(),
            reason = "Checked quantities, custody and authorized release" };
        using (var noAppointment = await WriteAsync(unappointed, HttpMethod.Post, path + "/approve", proof))
            await AssertProblemAsync(noAppointment, HttpStatusCode.Forbidden, "auth.forbidden");
        using (var self = await WriteAsync(manager, HttpMethod.Post, path + "/approve", proof))
            await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");

        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync("""
            ALTER TABLE control.audit_events ADD CONSTRAINT test_reject_exceptional_closure
                CHECK (action <> 'ApproveExceptionalJobClosure') NOT VALID
            """);
        try
        {
            using var failed = await WriteAsync(appointed, HttpMethod.Post, path + "/approve", proof, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            await AssertNoReceiptAsync(database, key);
            Assert.Equal("pending", (await GetAsync(manager, path)).GetProperty("status").GetString());
            await AssertReconciledAsync(database, item.Material, 9, 2, physicalVersion: 2, version: 4);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT test_reject_exceptional_closure");
        }

        using var approved = await WriteAsync(appointed, HttpMethod.Post, path + "/approve", proof, key);
        var result = await RequireJsonAsync(approved, HttpStatusCode.OK);
        Assert.Equal(outcome, result.GetProperty("closure").GetProperty("status").GetString());
        Assert.Equal(2, Quantity(Assert.Single(result.GetProperty("releasedReservations").EnumerateArray()), "releasedQuantity"));
        Assert.Equal("approved", (await GetAsync(manager, path)).GetProperty("status").GetString());
        await AssertReconciledAsync(database, item.Material, 9, 0, physicalVersion: 2, version: 5);
        using var replay = await WriteAsync(appointed, HttpMethod.Post, path + "/approve", proof, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(result.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
    }

    [Fact]
    public async Task OverrunIsExactIndependentAndSeparateFromOrdinaryDemandBeforeSettlement()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await AppointAsync(host, StaffRoles.ManagementApprover, PermissionKeys.DirectorDecide);
        var (item, job, _) = await IssueThreeAsync(manager, director);
        var original = await ReadinessAsync(manager, job);
        var requirement = Assert.Single(original.GetProperty("requirements").EnumerateArray()).GetProperty("requirementId").GetGuid();
        var collection = $"/api/v1/jobs/{job}/overrun-requests";
        var basis = await GetAsync(manager, $"{collection}/requirements/{requirement}");
        Assert.True(basis.GetProperty("eligible").GetBoolean());
        var input = new { requirementId = requirement, quantity = "1", expectedBasisToken = basis.GetProperty("basisToken").GetString(),
            reason = "One extra unit consumed fitting the existing design" };
        using (var tooMany = await WriteAsync(manager, HttpMethod.Post, collection, input with { quantity = "8" }))
            await AssertProblemAsync(tooMany, HttpStatusCode.Conflict, "stock.insufficientAvailable");
        var first = $"{collection}/{Id(await CreateJobExceptionAsync(manager, collection, input))}";
        var second = $"{collection}/{Id(await CreateJobExceptionAsync(manager, collection, input))}";
        var firstProof = new { reviewToken = (await GetAsync(director, first)).GetProperty("reviewToken").GetString(),
            reason = "Independently verified the overrun and current stock" };
        var secondProof = firstProof with { reviewToken = (await GetAsync(director, second)).GetProperty("reviewToken").GetString() };
        using var posted = await WriteAsync(director, HttpMethod.Post, first + "/approve", firstProof);
        var overrun = await RequireJsonAsync(posted, HttpStatusCode.OK);
        var movement = overrun.GetProperty("decision").GetProperty("movementId").GetGuid();
        using (var stale = await WriteAsync(director, HttpMethod.Post, second + "/approve", secondProof))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "control.staleReview");
        using (var rejected = await WriteAsync(director, HttpMethod.Post, second + "/reject", new { reason = "Reviewed stock changed" }))
            Assert.Equal("rejected", (await RequireJsonAsync(rejected, HttpStatusCode.OK)).GetProperty("status").GetString());
        var after = await ReadinessAsync(manager, job);
        Assert.Equal("2", after.GetProperty("currentApprovedRevision").GetString());
        Assert.Equal("job.wasteSettlementRequired", after.GetProperty("completionBlocker").GetString());
        var line = Assert.Single(after.GetProperty("requirements").EnumerateArray());
        Assert.Equal(3, Quantity(line, "effectiveNetIssued"));
        Assert.Equal(1, Quantity(line, "effectiveOverrun"));
        await AssertUsageAsync(manager, job, replacement: 0, replacementReturned: 0, overrun: 1, overrunReturned: 0);
        await AssertReconciledAsync(database, item.Material, 6, 0, physicalVersion: 3, version: 5);

        var closures = $"/api/v1/jobs/{job}/exceptional-closure-requests";
        var closureBasis = await GetAsync(manager, closures + "/basis");
        Assert.Contains(closureBasis.GetProperty("activity").EnumerateArray(), row => Id(row) == movement);
        var queued = await CreateJobExceptionAsync(manager, closures, new
        {
            variant = "completeWithSettlement", reviewToken = closureBasis.GetProperty("reviewToken").GetString(),
            reason = "Installed four verified units", confirmation = ClosureConfirmation,
            lines = new[] { new { requirementId = requirement, accountedQuantity = "4", evidenceReference = "Synthetic install report line 1" } }
        });
        var closurePath = $"{closures}/{Id(queued)}";
        var closureProof = new { reviewToken = (await GetAsync(director, closurePath)).GetProperty("reviewToken").GetString(),
            reason = "Verified the EV installation evidence, including the exact overrun" };
        using var close = await WriteAsync(director, HttpMethod.Post, closurePath + "/approve", closureProof);
        Assert.Equal("completed", (await RequireJsonAsync(close, HttpStatusCode.OK)).GetProperty("closure").GetProperty("status").GetString());
        await AssertReconciledAsync(database, item.Material, 6, 0, physicalVersion: 3, version: 5);
        await ReturnOkAsync(manager, new ReturnBody([new ReturnLine(movement, "1")]));
        var live = await ReadinessAsync(manager, job);
        var liveLine = Assert.Single(live.GetProperty("requirements").EnumerateArray());
        Assert.Equal(0, Quantity(liveLine, "effectiveOverrun"));
        Assert.Equal(1, Quantity(liveLine, "executedOverrun"));
        await AssertUsageAsync(manager, job, replacement: 0, replacementReturned: 0, overrun: 1, overrunReturned: 1);
        Assert.Equal(1, Quantity(Assert.Single((await GetAsync(manager, closurePath)).GetProperty("basis").GetProperty("materials").EnumerateArray()), "overrun"));
    }

    private static async Task AssertUsageAsync(SignedIn actor, Guid job, decimal replacement, decimal replacementReturned,
        decimal overrun, decimal overrunReturned)
    {
        var row = Assert.Single(Items(await GetAsync(actor, $"/api/v1/reports/job-usage?jobId={job}")));
        Assert.Equal(3m, Quantity(row, "grossIssued"));
        Assert.Equal(3m, Quantity(row, "netIssued"));
        Assert.Equal(0m, Quantity(row, "reusableReturned"));
        Assert.Equal(0m, Quantity(row, "shortage"));
        Assert.Equal(replacement, Quantity(row, "replacementIssued"));
        Assert.Equal(replacementReturned, Quantity(row, "replacementReturned"));
        Assert.Equal(overrun, Quantity(row, "overrunIssued"));
        Assert.Equal(overrunReturned, Quantity(row, "overrunReturned"));
    }

    private static async Task<JsonElement> CreateJobExceptionAsync(SignedIn actor, string path, object input)
    {
        using var response = await WriteAsync(actor, HttpMethod.Post, path, input);
        var row = await RequireJsonAsync(response, HttpStatusCode.Created);
        Assert.EndsWith($"/{Id(row)}", response.Headers.Location?.OriginalString);
        return row;
    }

    private static readonly object ClosureConfirmation = new
    {
        installationConfirmed = true, customerHandoverConfirmed = true, materialReconciliationConfirmed = true,
        supervisorConfirmation = "Supervisor verified installation in the synthetic site log"
    };

    private async Task<SignedIn> AppointAsync(InventoryTestHost host, string role, params string[] grants)
    {
        var staff = await CreateStaffAsync(host, role);
        foreach (var grant in grants)
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.stock_control_appointments
                    (id, user_id, permission_key, authority_reference, appointed_at)
                VALUES (gen_random_uuid(), $1, $2, 'Synthetic IMS-022 independent authority', statement_timestamp())
                """, staff.Id, grant);
        }
        return await SignInAsync(host, role, staff);
    }

    private static WriteOffPayload WriteOffBody(Item item, JsonElement balance, string quantity) =>
        new(item.Material, quantity, balance.GetProperty("version").GetString()!,
            balance.GetProperty("physicalVersion").GetString()!, PrivateNote, "Verified damaged stock", Evidence);

    private static async Task<JsonElement> CreateWasteAsync(SignedIn actor, Guid issue, string quantity)
    {
        var source = await GetAsync(actor, $"{Waste}/contexts/{issue}");
        return await CreateAsync(actor, Waste, new
        {
            issueMovementId = issue, quantity, expectedSourceToken = source.GetProperty("sourceToken").GetString(),
            expectedJobVersion = source.GetProperty("jobVersion").GetString(), verificationNote = PrivateNote,
            reason = "Verified unavoidable waste", evidence = Evidence
        });
    }

    private static async Task<JsonElement> CreateAsync(SignedIn actor, string collection, object body)
    {
        using var response = await WriteAsync(actor, HttpMethod.Post, collection, body);
        var result = await RequireJsonAsync(response, HttpStatusCode.Created);
        Assert.Equal($"{collection}/{RequestId(result)}", response.Headers.Location?.OriginalString);
        return result;
    }

    private static DecisionPayload Approval(JsonElement request) => new(Summary(request).GetProperty("version").GetString()!,
        request.GetProperty("reviewToken").GetString()!, "Independently reviewed the verified evidence.");
    private static readonly object Rejection = new { expectedVersion = "0", reason = "The original evidence needs to be refreshed." };
    private static JsonElement Summary(JsonElement request) => request.GetProperty("summary");
    private static Guid RequestId(JsonElement request) => Id(Summary(request));
    private static decimal Parse(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
    private sealed record DecisionPayload(string expectedVersion, string reviewToken, string reason);
    private sealed record WriteOffPayload(Guid materialId, string quantity, string expectedStockVersion,
        string expectedPhysicalVersion, string inspectionNote, string reason, object evidence, Guid? supersedesRequestId = null);
}
