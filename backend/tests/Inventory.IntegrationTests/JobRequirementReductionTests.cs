using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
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

public sealed class JobRequirementReductionTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task SubmissionPersistsOneScopedRequestAndAuditWithoutChangingBomOrStock()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.FactoryManager);
        using var management = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var director = await AppointAsync(host);
        var item = await EstablishWithReceiptAsync(manager, management, 2, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        var readiness = await GetAsync(manager, $"/api/v1/jobs/{job}/readiness");
        var path = RequestPath(job);
        var body = Body(requirement, readiness, "2.25");
        using (var denied = await WriteAsync(management, HttpMethod.Post, path, body))
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");

        var key = Guid.NewGuid();
        using var submitted = await WriteAsync(manager, HttpMethod.Post, path, body, key);
        var response = await RequireJsonAsync(submitted, HttpStatusCode.Created);
        var id = Id(response);
        var detail = $"{path}/{id}";
        Assert.Equal(detail, submitted.Headers.Location?.OriginalString);
        Assert.Equal("pending", response.GetProperty("status").GetString());
        Assert.Equal(3m, Quantity(response, "previousQuantity"));
        Assert.Equal(2.25m, Quantity(response, "proposedQuantity"));
        Assert.Equal("Synthetic amended drawing", response.GetProperty("scopeReference").GetString());
        Assert.Equal(response.GetRawText(), (await GetAsync(manager, detail)).GetRawText());
        var review = await GetAsync(director, detail);
        Assert.Equal(id, Id(review));
        Assert.NotNull(review.GetProperty("reviewToken").GetString());
        using (var hidden = await other.Client.GetAsync(detail))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (var forbidden = await management.Client.GetAsync(detail))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var replay = await WriteAsync(manager, HttpMethod.Post, path, body, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(response.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.Created)).GetRawText());

        var after = await GetAsync(manager, $"/api/v1/jobs/{job}/readiness");
        Assert.Equal(readiness.GetProperty("reviewToken").GetString(), after.GetProperty("reviewToken").GetString());
        Assert.Equal(3m, Quantity(Assert.Single(after.GetProperty("requirements").EnumerateArray()), "approvedQuantity"));
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM ims.job_requirement_reduction_requests AS request
            JOIN control.operation_receipts AS receipt ON receipt.id = request.operation_receipt_id
            JOIN control.audit_events AS audit ON audit.operation_receipt_id = receipt.id
            WHERE request.id = $1 AND receipt.committed_at IS NOT NULL AND audit.target_id = $1::text
                AND audit.reason = 'Requirement reduction requested'
            """, id));
        await AssertReconciledAsync(database, item.Material, 0m, 0m, 0, 1);
    }

    [Fact]
    public async Task ChangedBasisImpreciseQuantityAndInsufficientCoverageCannotCreateRequests()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var reviewer = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, reviewer, 2, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        var path = RequestPath(job);
        var readinessPath = $"/api/v1/jobs/{job}/readiness";
        var before = await GetAsync(manager, readinessPath);

        using (var invalid = await WriteAsync(manager, HttpMethod.Post, path, Body(requirement, before, "2.125")))
            await AssertProblemAsync(invalid, HttpStatusCode.UnprocessableEntity, "quantity.precision");

        await PostResultAsync(manager, Delivery(item, "8"));
        await ReserveOkAsync(manager, job, new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "2")]));
        using (var stale = await WriteAsync(manager, HttpMethod.Post, path, Body(requirement, before, "2.5")))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "control.staleReview");
        var current = await GetAsync(manager, readinessPath);
        using (var below = await WriteAsync(manager, HttpMethod.Post, path, Body(requirement, current, "1.75")))
            await AssertProblemAsync(below, HttpStatusCode.Conflict, "job.reductionBelowCommitments");
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM ims.job_requirement_reduction_requests WHERE job_id = $1
            """, job));
    }

    [Fact]
    public async Task ApprovalRollsBackWithAuditFailureThenAppliesOneExactRevisionAndCanBeReplayed()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var unappointed = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var director = await AppointAsync(host);
        var item = await EstablishWithReceiptAsync(manager, unappointed, 2, "0");
        var other = await EstablishWithReceiptAsync(manager, unappointed, 0, "0");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(item.Material, "3"), new DraftLine(other.Material, "4")));
        var job = JobId(draft);
        var requirement = Id(LineFor(Snapshot(draft), item.Material));
        await ActivateFromPreviewAsync(manager, job);
        var readiness = $"/api/v1/jobs/{job}/readiness";
        var path = await SubmitAsync(manager, job, requirement, await GetAsync(manager, readiness), "2.25");
        var input = await ApprovalAsync(director, path);
        using (var forbidden = await WriteAsync(unappointed, HttpMethod.Post, path + "/approve", input))
            await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, "auth.forbidden");

        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync("""
            ALTER TABLE control.audit_events ADD CONSTRAINT test_reject_reduction_audit
                CHECK (action <> 'ApproveJobRequirementReduction') NOT VALID
            """);
        try
        {
            using var failed = await WriteAsync(director, HttpMethod.Post, path + "/approve", input, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal("pending", (await GetAsync(manager, path)).GetProperty("status").GetString());
            Assert.Equal("2", (await GetAsync(manager, readiness)).GetProperty("currentApprovedRevision").GetString());
            Assert.False(await database.ReadScalarAsMigratorAsync<bool>(
                "SELECT EXISTS(SELECT 1 FROM control.operation_receipts WHERE client_operation_id = $1)", key));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE control.audit_events DROP CONSTRAINT test_reject_reduction_audit");
        }

        using var approved = await WriteAsync(director, HttpMethod.Post, path + "/approve", input, key);
        var response = await RequireJsonAsync(approved, HttpStatusCode.OK);
        Assert.Equal("approved", response.GetProperty("status").GetString());
        Assert.Equal("3", response.GetProperty("decision").GetProperty("approvedRevision").GetString());
        using var replay = await WriteAsync(director, HttpMethod.Post, path + "/approve", input, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(response.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        using var repeated = await WriteAsync(director, HttpMethod.Post, path + "/approve", input);
        await AssertProblemAsync(repeated, HttpStatusCode.Conflict, "job.reductionAlreadyDecided");

        var original = await GetAsync(manager, Revision(job, 2));
        var final = await GetAsync(manager, Revision(job, 3));
        Assert.Equal(3m, Quantity(LineFor(original, item.Material), "requiredQuantity"));
        Assert.Equal(2.25m, Quantity(LineFor(final, item.Material), "requiredQuantity"));
        Assert.Equal("3", LineFor(final, item.Material).GetProperty("version").GetString());
        Assert.Equal(LineFor(original, other.Material).GetRawText(), LineFor(final, other.Material).GetRawText());
        var updated = await GetAsync(manager, readiness);
        Assert.Equal("2", updated.GetProperty("originalApprovedRevision").GetString());
        Assert.Equal("3", updated.GetProperty("currentApprovedRevision").GetString());
        await AssertJobEvidenceAsync(database, key, job, "ApproveJobRequirementReduction", "Requirement reduction approved");
        await AssertReconciledAsync(database, item.Material, 0m, 0m, 0, 1);
    }

    [Fact]
    public async Task IndependentDecisionsRejectSelfDecisionAndAConcurrentStaleApproval()
    {
        await using var host = database.CreateHost();
        using var manager = await AppointAsync(host, alsoManager: true);
        using var director = await AppointAsync(host);
        using var independent = await AppointAsync(host);
        var item = await EstablishWithReceiptAsync(manager, director, 2, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        var readinessPath = $"/api/v1/jobs/{job}/readiness";
        var before = await GetAsync(manager, readinessPath);
        var first = await SubmitAsync(manager, job, requirement, before, "2.5");
        var second = await SubmitAsync(manager, job, requirement, before, "2.25");
        Assert.False((await GetAsync(manager, first)).TryGetProperty("reviewToken", out _));
        using (var self = await WriteAsync(manager, HttpMethod.Post, first + "/reject", new { reason = "Synthetic self-decision." }))
            await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");

        var firstReview = await ApprovalAsync(director, first);
        var secondReview = await ApprovalAsync(independent, second);
        var results = await Task.WhenAll(WriteAsync(director, HttpMethod.Post, first + "/approve", firstReview),
            WriteAsync(independent, HttpMethod.Post, second + "/approve", secondReview));
        using var result1 = results[0];
        using var result2 = results[1];
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        await AssertProblemAsync(Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "control.staleReview");

        var stale = result1.IsSuccessStatusCode ? second : first;
        var detail = await GetAsync(director, stale);
        Assert.Equal("control.staleReview", detail.GetProperty("approvalBlocker").GetString());
        Assert.False(detail.TryGetProperty("reviewToken", out _));
        using var rejected = await WriteAsync(director, HttpMethod.Post, stale + "/reject", new { reason = "The approved revision changed." });
        Assert.Equal("rejected", (await RequireJsonAsync(rejected, HttpStatusCode.OK)).GetProperty("status").GetString());
        Assert.Equal("3", (await GetAsync(manager, readinessPath)).GetProperty("currentApprovedRevision").GetString());
    }

    [Fact]
    public async Task ApprovedReductionReleasesExactNamedUnusedReservationAndPreservesPhysicalStock()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var director = await AppointAsync(host);
        var item = await EstablishWithReceiptAsync(manager, director, 2, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        var (otherJob, otherRequirement) = await ActivateWithoutAllocationsAsync(manager, item, "2");
        await PostResultAsync(manager, Delivery(item, "8"));
        var held = ReservationId(await ReserveOkAsync(manager, job,
            new ReserveBody("1", "2", [new ReserveLine(requirement, item.Material, "3")])));
        var foreign = ReservationId(await ReserveOkAsync(manager, otherJob,
            new ReserveBody("1", "2", [new ReserveLine(otherRequirement, item.Material, "1")])));
        var readinessPath = $"/api/v1/jobs/{job}/readiness";
        var reviewed = await GetAsync(manager, readinessPath);
        var collection = RequestPath(job);
        using (var wrong = await WriteAsync(manager, HttpMethod.Post, collection,
            Body(requirement, reviewed, "1.75", new[] { new { reservationId = foreign, quantity = "1.25", expectedReservationVersion = "0" } })))
            await AssertProblemAsync(wrong, HttpStatusCode.Conflict, "job.reductionBelowCommitments");
        using (var wrong = await WriteAsync(manager, HttpMethod.Post, collection,
            Body(requirement, reviewed, "1.75", new[] { new { reservationId = held, quantity = "1.20", expectedReservationVersion = "0" } })))
            await AssertProblemAsync(wrong, HttpStatusCode.Conflict, "job.reductionBelowCommitments");

        using var request = await WriteAsync(manager, HttpMethod.Post, collection,
            Body(requirement, reviewed, "1.75", new[] { new { reservationId = held, quantity = "1.25", expectedReservationVersion = "0" } }));
        var recorded = await RequireJsonAsync(request, HttpStatusCode.Created);
        Assert.Equal(held, Assert.Single(recorded.GetProperty("releasePlan").EnumerateArray()).GetProperty("reservationId").GetGuid());
        var detail = $"{collection}/{Id(recorded)}";
        var approval = await ApprovalAsync(director, detail);
        var key = Guid.NewGuid();

        await database.ExecuteAsMigratorAsync("""
            ALTER TABLE ims.reservation_events ADD CONSTRAINT test_reject_reduction_release CHECK (kind <> 'released') NOT VALID
            """);
        try
        {
            using var failed = await WriteAsync(director, HttpMethod.Post, detail + "/approve", approval, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal("2", (await GetAsync(manager, readinessPath)).GetProperty("currentApprovedRevision").GetString());
            Assert.Equal("pending", (await GetAsync(manager, detail)).GetProperty("status").GetString());
            await AssertReconciledAsync(database, item.Material, 8m, 4m, physicalVersion: 1, version: 4);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("ALTER TABLE ims.reservation_events DROP CONSTRAINT test_reject_reduction_release");
        }

        using var committed = await WriteAsync(director, HttpMethod.Post, detail + "/approve", approval, key);
        Assert.Equal("approved", (await RequireJsonAsync(committed, HttpStatusCode.OK)).GetProperty("status").GetString());
        var current = await GetAsync(manager, readinessPath);
        Assert.Equal("2", current.GetProperty("originalApprovedRevision").GetString());
        Assert.Equal("3", current.GetProperty("currentApprovedRevision").GetString());
        var revised = Assert.Single(current.GetProperty("requirements").EnumerateArray());
        Assert.Equal(1.75m, Quantity(revised, "approvedQuantity"));
        Assert.Equal(1.75m, Quantity(revised, "outstandingReserved"));
        await AssertReconciledAsync(database, item.Material, 8m, 2.75m, physicalVersion: 1, version: 5);
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM ims.reservation_events AS event
            JOIN control.operation_receipts AS receipt ON receipt.id = event.operation_receipt_id
            WHERE receipt.client_operation_id = $1 AND event.reservation_id = $2 AND event.kind = 'released' AND event.quantity = 1.25
            """, key, held));
    }

    private async Task<SignedIn> AppointAsync(InventoryTestHost host, bool alsoManager = false)
    {
        var staff = await CreateStaffAsync(host, StaffRoles.ManagementApprover);
        if (alsoManager)
        {
            await ChangeStaffAsync(host, staff, async (users, user) =>
                Assert.True((await users.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded));
        }
        await database.ExecuteAsMigratorAsync("""
            INSERT INTO identity.stock_control_appointments (id, user_id, permission_key, authority_reference, appointed_at)
            VALUES (gen_random_uuid(), $1, 'controls.director.decide', 'Synthetic IMS-030 appointment', statement_timestamp())
            """, staff.Id);
        return await SignInAsync(host, StaffRoles.ManagementApprover, staff);
    }

    private static async Task<string> SubmitAsync(SignedIn manager, Guid job, Guid requirement, JsonElement readiness, string quantity)
    {
        var path = RequestPath(job);
        using var submitted = await WriteAsync(manager, HttpMethod.Post, path, Body(requirement, readiness, quantity));
        return $"{path}/{Id(await RequireJsonAsync(submitted, HttpStatusCode.Created))}";
    }

    private static async Task<object> ApprovalAsync(SignedIn director, string path) =>
        new { reviewToken = (await GetAsync(director, path)).GetProperty("reviewToken").GetString(),
            reason = "Verified amended dimensions and current commitments." };

    private static string RequestPath(Guid job) => $"/api/v1/jobs/{job}/requirement-reduction-requests";

    private static object Body(Guid requirement, JsonElement readiness, string quantity, object? releasePlan = null) => new
    {
        requirementId = requirement,
        expectedJobVersion = readiness.GetProperty("jobVersion").GetString(),
        expectedApprovedRevision = readiness.GetProperty("currentApprovedRevision").GetString(),
        expectedRequirementVersion = Assert.Single(readiness.GetProperty("requirements").EnumerateArray(),
            row => row.GetProperty("requirementId").GetGuid() == requirement).GetProperty("requirementVersion").GetString(),
        reviewToken = readiness.GetProperty("reviewToken").GetString(),
        proposedApprovedQuantity = quantity,
        confirmScopeRevision = true,
        scopeReference = "Synthetic amended drawing",
        reason = "Verified the approved revised dimensions.", releasePlan
    };
}