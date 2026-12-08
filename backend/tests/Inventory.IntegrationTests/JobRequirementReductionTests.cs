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

public sealed class JobRequirementReductionTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task SubmissionPersistsOneScopedRequestAndAuditWithoutChangingBomOrStock()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.FactoryManager);
        using var management = await SignInAsync(host, StaffRoles.ManagementApprover);
        var namedDirector = await CreateStaffAsync(host, StaffRoles.ManagementApprover);
        await database.ExecuteAsMigratorAsync("""
            INSERT INTO identity.stock_control_appointments (id, user_id, permission_key, authority_reference, appointed_at)
            VALUES (gen_random_uuid(), $1, 'controls.director.decide', 'Synthetic IMS-030 appointment', statement_timestamp())
            """, namedDirector.Id);
        using var director = await SignInAsync(host, StaffRoles.ManagementApprover, namedDirector);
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
        Assert.Equal(response.GetRawText(), (await GetAsync(director, detail)).GetRawText());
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

    private static string RequestPath(Guid job) => $"/api/v1/jobs/{job}/requirement-reduction-requests";

    private static object Body(Guid requirement, JsonElement readiness, string quantity) => new
    {
        requirementId = requirement,
        expectedJobVersion = readiness.GetProperty("jobVersion").GetString(),
        expectedApprovedRevision = readiness.GetProperty("currentApprovedRevision").GetString(),
        expectedRequirementVersion = Assert.Single(readiness.GetProperty("requirements").EnumerateArray())
            .GetProperty("requirementVersion").GetString(),
        reviewToken = readiness.GetProperty("reviewToken").GetString(),
        proposedApprovedQuantity = quantity,
        confirmScopeRevision = true,
        scopeReference = "Synthetic amended drawing",
        reason = "Verified the approved revised dimensions."
    };
}