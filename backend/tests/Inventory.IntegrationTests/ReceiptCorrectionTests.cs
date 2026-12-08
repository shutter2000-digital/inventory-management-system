using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.StockReturnTestSupport;

namespace Inventory.IntegrationTests;

public sealed class ReceiptCorrectionTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Path = "/api/v1/stock/corrections";
    private const string DeliveryReference = "Synthetic private delivery sheet";
    private const string CountReference = "Synthetic private verified reconciliation sheet";

    [Fact]
    public async Task IndependentApprovalCompensatesReceiptOnceAndPreservesReservationsAndOriginal()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var unappointed = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var director = await AppointAsync(host);
        using var other = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await EstablishWithReceiptAsync(manager, unappointed, 2, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        var receipt = await PostResultAsync(manager, Delivery(item, "10.00"));
        var movement = Assert.Single(receipt.GetProperty("movementIds").EnumerateArray()).GetGuid();
        await ReserveOkAsync(manager, job, new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")]));
        var target = await GetAsync(manager, Target(movement));
        using (var tooMuch = await WriteAsync(manager, HttpMethod.Post, Path, Body(movement, target, "8.00")))
            await AssertProblemAsync(tooMuch, HttpStatusCode.Conflict, "stock.insufficientAvailable");
        using (var imprecise = await WriteAsync(manager, HttpMethod.Post, Path, Body(movement, target, "2.125")))
            await AssertProblemAsync(imprecise, HttpStatusCode.UnprocessableEntity, "quantity.precision");
        var id = await SubmitAsync(manager, movement, target, "2.25");
        var detail = Path + "/" + id;
        await AssertReconciledAsync(database, item.Material, 10m, 3m, 1, 3);
        using (var hidden = await other.Client.GetAsync(detail))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (var forbidden = await unappointed.Client.GetAsync(Path + "?scope=review"))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var reviewQueue = await GetAsync(director, Path + "?scope=review&status=pending");
        Assert.Contains(reviewQueue.GetProperty("items").EnumerateArray(), row => Id(row) == id);

        var proposed = await GetAsync(director, detail);
        var approval = ApprovalBody(proposed);
        using (var denied = await WriteAsync(unappointed, HttpMethod.Post, detail + "/approve", approval))
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        using (var wrongToken = await WriteAsync(director, HttpMethod.Post, detail + "/approve", approval with { reviewToken = new string('a', 64) }))
            await AssertProblemAsync(wrongToken, HttpStatusCode.Conflict, "control.staleReview");

        var key = Guid.NewGuid();
        using var decided = await WriteAsync(director, HttpMethod.Post, detail + "/approve", approval, key);
        var committed = await RequireJsonAsync(decided, HttpStatusCode.OK);
        var effect = committed.GetProperty("decision");
        Assert.Equal(-2.25m, Quantity(effect, "quantityDelta"));
        Assert.Equal(7.75m, Quantity(effect, "onHandAfter"));
        Assert.Equal(3m, Quantity(effect, "reservedAfter"));
        var posting = await GetAsync(manager, Postings + "/" + effect.GetProperty("postingId").GetGuid());
        Assert.Equal("receipt_correction", posting.GetProperty("kind").GetString());
        Assert.DoesNotContain(DeliveryReference, posting.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(CountReference, posting.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(10m, Quantity(await GetAsync(manager, Stock + "/movements/" + movement), "quantityDelta"));
        Assert.Equal(7.75m, Quantity(await GetAsync(manager, Target(movement)), "remainingCorrectionQuantity"));
        await AssertReconciledAsync(database, item.Material, 7.75m, 3m, 2, 4);
        using var replay = await WriteAsync(director, HttpMethod.Post, detail + "/approve", approval, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(committed.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM ims.receipt_correction_decisions AS decision
            JOIN control.operation_receipts AS receipt ON receipt.id = decision.operation_receipt_id
            JOIN control.audit_events AS event ON event.operation_receipt_id = receipt.id AND event.scope = 'business'
            WHERE decision.request_id = $1 AND event.target_id = $1::text AND receipt.committed_at IS NOT NULL
            """, id));
    }

    [Fact]
    public async Task ConcurrentClaimsCannotReuseBasisAndStaleRequestCanBeRejected()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await AppointAsync(host);
        using var independent = await AppointAsync(host);
        var item = await EstablishWithReceiptAsync(manager, director, 0, "0");
        var receipt = await PostResultAsync(manager, Delivery(item, "5"));
        var movement = Assert.Single(receipt.GetProperty("movementIds").EnumerateArray()).GetGuid();
        var target = await GetAsync(manager, Target(movement));
        var first = Path + "/" + await SubmitAsync(manager, movement, target, "3");
        var second = Path + "/" + await SubmitAsync(manager, movement, target, "3");
        var firstReview = ApprovalBody(await GetAsync(director, first));
        var secondReview = ApprovalBody(await GetAsync(independent, second));
        var results = await Task.WhenAll(WriteAsync(director, HttpMethod.Post, first + "/approve", firstReview),
            WriteAsync(independent, HttpMethod.Post, second + "/approve", secondReview));
        using var firstResponse = results[0];
        using var secondResponse = results[1];
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        await AssertProblemAsync(Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "control.staleReview");
        var remaining = firstResponse.IsSuccessStatusCode ? second : first;
        using var rejected = await WriteAsync(director, HttpMethod.Post, remaining + "/reject",
            new { expectedVersion = "1", reason = "The earlier decision changed the reviewed stock position." });
        Assert.Equal("rejected", (await RequireJsonAsync(rejected, HttpStatusCode.OK)).GetProperty("summary").GetProperty("status").GetString());
        await AssertReconciledAsync(database, item.Material, 2m, 0m, 2, 3);
    }

    [Fact]
    public async Task SelfApprovalAndLaterPhysicalDeductionAreBlocked()
    {
        await using var host = database.CreateHost();
        using var director = await AppointAsync(host);
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var (item, movement) = await FreshReceiptAsync(manager, director);
        var basis = await GetAsync(director, Target(movement));
        var path = Path + "/" + await SubmitAsync(director, movement, basis, "2");
        using (var self = await WriteAsync(director, HttpMethod.Post, path + "/approve",
            new { expectedVersion = "1", reviewToken = new string('a', 64), reason = "Synthetic self approval" }))
            await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");

        var issue = await PostIssueOkAsync(manager, new IssueBody([NonJobLine(item.Material, "1", "Synthetic workshop issue")]));
        var issueId = Assert.Single(issue.GetProperty("movementIds").EnumerateArray()).GetGuid();
        using (var wrongSource = await manager.Client.GetAsync(Target(issueId)))
            Assert.Equal(HttpStatusCode.NotFound, wrongSource.StatusCode);
        var later = await GetAsync(manager, Target(movement));
        Assert.True(later.GetProperty("laterDeduction").GetBoolean());
        using var blocked = await WriteAsync(manager, HttpMethod.Post, Path, Body(movement, later, "1"));
        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "correction.laterDeduction");
        await AssertReconciledAsync(database, item.Material, 4m, 0m, 2, 3);
    }

    [Fact]
    public async Task AuditFailureRollsBackMovementDecisionAndReceiptAndAllowsAnExactRetry()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await AppointAsync(host);
        var (item, movement) = await FreshReceiptAsync(manager, director);
        var id = await SubmitAsync(manager, movement, await GetAsync(manager, Target(movement)), "2");
        var path = Path + "/" + id;
        var approval = ApprovalBody(await GetAsync(director, path));
        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync("""
            ALTER TABLE control.audit_events ADD CONSTRAINT test_reject_correction_audit
                CHECK (action <> 'ApproveCorrectionRequest') NOT VALID
            """);
        try
        {
            using var failed = await WriteAsync(director, HttpMethod.Post, path + "/approve", approval, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal("pending", (await GetAsync(director, path)).GetProperty("summary").GetProperty("status").GetString());
            await AssertReconciledAsync(database, item.Material, 5m, 0m, 1, 2);
            Assert.False(await database.ReadScalarAsMigratorAsync<bool>(
                "SELECT EXISTS(SELECT 1 FROM control.operation_receipts WHERE client_operation_id = $1)", key));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT test_reject_correction_audit");
        }
        using var retried = await WriteAsync(director, HttpMethod.Post, path + "/approve", approval, key);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        await AssertReconciledAsync(database, item.Material, 3m, 0m, 2, 3);
    }

    private async Task<SignedIn> AppointAsync(InventoryTestHost host)
    {
        var staff = await CreateStaffAsync(host, StaffRoles.ManagementApprover);
        await database.ExecuteAsMigratorAsync("""
            INSERT INTO identity.stock_control_appointments (id, user_id, permission_key, authority_reference, appointed_at)
            VALUES (gen_random_uuid(), $1, 'controls.director.decide', 'Synthetic IMS-029 review appointment', statement_timestamp())
            """, staff.Id);
        return await SignInAsync(host, StaffRoles.ManagementApprover, staff);
    }

    private static async Task<(Item Item, Guid Movement)> FreshReceiptAsync(SignedIn manager, SignedIn director)
    {
        var item = await EstablishWithReceiptAsync(manager, director, 0, "0");
        var receipt = await PostResultAsync(manager, Delivery(item, "5"));
        return (item, Assert.Single(receipt.GetProperty("movementIds").EnumerateArray()).GetGuid());
    }

    private static async Task<Guid> SubmitAsync(SignedIn sender, Guid movement, JsonElement target, string quantity)
    {
        using var response = await WriteAsync(sender, HttpMethod.Post, Path, Body(movement, target, quantity));
        return Id((await RequireJsonAsync(response, HttpStatusCode.Created)).GetProperty("summary"));
    }

    private static string Target(Guid id) => Path + "/targets/movements/" + id;

    private static object Body(Guid movement, JsonElement target, string quantity) => new
    {
        reason = "The receipt overstated the independently verified delivery.",
        evidence = new { kind = "delivery", reference = DeliveryReference },
        lines = new[]
        {
            new { targetMovementId = movement, quantity, expectedTargetToken = target.GetProperty("targetToken").GetString(),
                expectedStockVersion = target.GetProperty("stockVersion").GetString(),
                expectedPhysicalVersion = target.GetProperty("physicalVersion").GetString(), reservationTreatment = "none",
                reconciliationReference = CountReference }
        }
    };

    private static Approval ApprovalBody(JsonElement view) => new(view.GetProperty("version").GetString()!,
        view.GetProperty("reviewToken").GetString()!, "Confirmed the receipt overstatement and matching reconciliation.");

    private sealed record Approval(string expectedVersion, string reviewToken, string reason);
}
