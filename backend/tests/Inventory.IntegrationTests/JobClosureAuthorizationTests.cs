using System.Net;
using System.Net.Http.Json;
using Inventory.Api.Contracts;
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

public sealed class JobClosureAuthorizationTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task ClosureRequiresAuthorizedNamedStaffAndExplicitEvidenceAndRejectsExceptionalFields()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var anonymous = host.CreateClient();
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "3");
        await PostResultAsync(manager, Delivery(item, "10"));
        var review = await ReadinessAsync(manager, job);
        var submit = CompleteFrom(review);
        var cancel = CancelFrom(review);

        using (var missingSession = await anonymous.PostAsJsonAsync($"{Jobs}/{job}/complete", submit))
            await AssertProblemAsync(missingSession, HttpStatusCode.Unauthorized, "auth.required");
        using (var withoutCsrf = await manager.Client.PostAsJsonAsync($"{Jobs}/{job}/complete", submit))
            await AssertProblemAsync(withoutCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using (var missingKey = await CloseAsync(manager, job, "complete", submit, omitKey: true))
            await AssertProblemAsync(missingKey, HttpStatusCode.BadRequest, "operation.keyRequired");
        foreach (var denied in new[] { viewer, operational, admin })
        {
            using var missingGrant = await CloseAsync(denied, job, "cancel", cancel);
            await AssertProblemAsync(missingGrant, HttpStatusCode.Forbidden, "auth.forbidden");
        }
        using (var deniedRead = await operational.Client.GetAsync($"{Jobs}/{job}/readiness"))
            await AssertProblemAsync(deniedRead, HttpStatusCode.Forbidden, "auth.forbidden");
        await ChangeStaffAsync(host, operational.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.StaffViewer)).Succeeded));
        Assert.False((await ReadinessAsync(operational, job)).GetProperty("actorCanClose").GetBoolean());

        foreach (var (verb, body, status, error) in new (string, object, HttpStatusCode, string)[]
        {
            ("complete", submit with { InstallationConfirmed = false }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("complete", submit with { CustomerHandoverConfirmed = false }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("complete", submit with { MaterialReconciliationConfirmed = false }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("complete", submit with { SupervisorConfirmation = " !! " }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("complete", submit with { ExternalHandoverReference = "multi\nline" }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("cancel", cancel with { Reason = " !!! " }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("cancel", cancel with { ReviewToken = "invalid" }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("complete", submit with { ExpectedJobVersion = "0" }, HttpStatusCode.Conflict, "job.staleClosureReview"),
            ("complete", submit with { ExpectedApprovedRevision = "3" }, HttpStatusCode.Conflict, "job.staleClosureReview"),
            ("complete", submit, HttpStatusCode.Conflict, "job.closureReconciliation"),
            ("cancel", new { cancel.ExpectedJobVersion, cancel.ReviewToken, cancel.Reason, exceptionApproved = true },
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            ("cancel", new { cancel.ExpectedJobVersion, cancel.ReviewToken, cancel.Reason, installationConfirmed = true },
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest)
        })
        {
            var key = Guid.NewGuid();
            using var response = await CloseAsync(manager, job, verb, body, key);
            await AssertProblemAsync(response, status, error);
            await AssertNoReceiptAsync(database, key);
        }
        var draft = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(item.Material, "1"))));
        using (var invalid = await CloseAsync(manager, draft, "complete", CompleteFrom(await ReadinessAsync(manager, draft))))
            await AssertProblemAsync(invalid, HttpStatusCode.Conflict, "job.invalidClosureState");

        await PostIssueOkAsync(manager, new IssueBody([UnreservedJobLine(job, requirement, item.Material, "1")]));
        using var staleUsage = await CloseAsync(manager, job, "cancel", cancel);
        await AssertProblemAsync(staleUsage, HttpStatusCode.Conflict, "job.staleClosureReview");
        Assert.Equal("active", (await ReadinessAsync(manager, job)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task CancellationReplayAndRecoverySurviveRestartAndMidnightAndRevalidatePermissions()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 6, 18, 29, 55, TimeSpan.Zero));
        var key = Guid.NewGuid();
        Guid job;
        CancellationBody body;
        string committed;
        StaffFixture originalActor;
        await using (var host = database.CreateHost(clock))
        {
            using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
            using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
            originalActor = approver.Staff;
            var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
            var target = await ActivateWithoutAllocationsAsync(manager, item, "5");
            job = target.Job;
            await PostResultAsync(manager, Delivery(item, "5"));
            await ReserveOkAsync(manager, job, new ReserveBody("1", "2", [new ReserveLine(target.Requirement, item.Material, "3")]));
            body = CancelFrom(await ReadinessAsync(approver, job));
            await database.ExecuteAsMigratorAsync("""
                DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.release'
                    AND role_id = (SELECT id FROM identity.roles WHERE code = 'MANAGEMENT_APPROVER')
                """);
            try
            {
                var result = await CloseOkAsync(approver, job, "cancel", body, key);
                Assert.Equal("2026-12-06", result.GetProperty("closure").GetProperty("effectiveDate").GetString());
                Assert.Single(result.GetProperty("releasedReservations").EnumerateArray());
                committed = result.GetRawText();
            }
            finally
            {
                await database.ExecuteAsMigratorAsync("""
                    INSERT INTO identity.role_permissions (role_id, permission_key)
                    SELECT id, 'jobs.release' FROM identity.roles WHERE code = 'MANAGEMENT_APPROVER'
                    """);
            }
            using var wrongActor = await manager.Client.GetAsync(Operations + key);
            await AssertProblemAsync(wrongActor, HttpStatusCode.NotFound, "resource.notFound");
        }

        clock.Advance(TimeSpan.FromSeconds(10));
        await using var restarted = database.CreateHost(clock);
        using var actor = await SignInAsync(restarted, StaffRoles.ManagementApprover, originalActor);
        var recovered = await GetAsync(actor, Operations + key);
        Assert.Equal("CancelJob", recovered.GetProperty("operation").GetString());
        Assert.Contains(recovered.GetProperty("resultReferences").EnumerateArray(), row => row.GetProperty("type").GetString() == "job_closure");
        using (var replay = await CloseAsync(actor, job, "cancel", body with { Reason = "  " + body.Reason + "  " }, key))
        {
            Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(committed, (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        }
        foreach (var altered in new[] { body with { Reason = "Different reason" }, body with { ExpectedApprovedRevision = "3" } })
        {
            using var changed = await CloseAsync(actor, job, "cancel", altered, key);
            await AssertProblemAsync(changed, HttpStatusCode.Conflict, "operation.keyConflict");
        }
        using (var changedAction = await CloseAsync(actor, job, "complete", new CompletionBody("1", "2", body.ReviewToken), key))
            await AssertProblemAsync(changedAction, HttpStatusCode.Conflict, "operation.keyConflict");
        using (var second = await CloseAsync(actor, job, "cancel", body))
            await AssertProblemAsync(second, HttpStatusCode.Conflict, "job.invalidClosureState");

        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.close'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'MANAGEMENT_APPROVER')
            """);
        try
        {
            using var replay = await CloseAsync(actor, job, "cancel", body, key);
            await AssertProblemAsync(replay, HttpStatusCode.Forbidden, "auth.forbidden");
            using var recovery = await actor.Client.GetAsync(Operations + key);
            await AssertProblemAsync(recovery, HttpStatusCode.NotFound, "resource.notFound");
            Assert.Equal("cancelled", (await ReadinessAsync(actor, job)).GetProperty("status").GetString());
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.close' FROM identity.roles WHERE code = 'MANAGEMENT_APPROVER'
                """);
        }
    }

    [Fact]
    public async Task TerminalJobRejectsActivationNewReservationsIssuesReallocationAndDraftEdits()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, item, "4");
        var (donor, donorRequirement) = await ActivateWithoutAllocationsAsync(manager, item, "5");
        await PostResultAsync(manager, Delivery(item, "10"));
        var donorReservation = ReservationId(await ReserveOkAsync(manager, donor,
            new ReserveBody("1", "2", [new ReserveLine(donorRequirement, item.Material, "2")])));
        var reviewed = await ReadinessAsync(manager, job);
        await CloseOkAsync(manager, job, "cancel", CancelFrom(reviewed));

        using (var reserve = await ReserveAsync(manager, job, new ReserveBody("2", "2", [new ReserveLine(requirement, item.Material, "1")])))
            Assert.Equal(HttpStatusCode.Conflict, reserve.StatusCode);
        using (var issue = await PostIssueAsync(manager, new IssueBody([new IssueLine("unreservedJob", item.Material, "1", job, "2", "2", requirement)])))
            Assert.Equal(HttpStatusCode.Conflict, issue.StatusCode);
        using (var reallocate = await ReallocateAsync(manager, new ReallocateBody(donor, "1", job, "2", "2", "Priority fixture",
            [new ReallocateLine(donorReservation, donorRequirement, requirement, item.Material, "1", "0")])))
            Assert.Equal(HttpStatusCode.Conflict, reallocate.StatusCode);
        using (var edit = await WriteAsync(manager, HttpMethod.Put, $"{Jobs}/{job}/requirements/{item.Material}",
            new { expectedJobVersion = "2", expectedRequirementVersion = "1", requiredQuantity = "7", reason = "Synthetic forbidden edit" }))
            Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        using var activation = await ActivateAsync(manager, job,
            new ActivationBody("2", "2", "Synthetic forbidden activation",
                [new ActivationLine(requirement, item.Material, "4", "4", "3")]));
        Assert.Equal(HttpStatusCode.Conflict, activation.StatusCode);
        Assert.Equal("cancelled", (await ReadinessAsync(manager, job)).GetProperty("status").GetString());
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        internal void Advance(TimeSpan duration) => now += duration;
    }
}
