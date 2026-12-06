using System.Net;
using System.Net.Http.Json;
using System.Text;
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

public sealed class StockReturnAuthorizationTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task MixedReturnIsAtomicAndReplayPreservesTheOriginalResultAcrossRestartAndMidnight()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 6, 18, 29, 55, TimeSpan.Zero));
        var key = Guid.NewGuid();
        var pureKey = Guid.NewGuid();
        Guid jobSource;
        Guid nonJobSource;
        ReturnBody mixed;
        ReturnBody pure;
        string original;
        Guid posting;
        StaffFixture managerStaff;

        await using (var host = database.CreateHost(clock))
        {
            using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
            using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
            managerStaff = manager.Staff;
            var material = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
            var nonJob = await EstablishWithReceiptAsync(manager, approver, 2, "8.00");
            var (job, requirement) = await ActivateWithoutAllocationsAsync(manager, material, "4.00");
            await PostResultAsync(manager, Delivery(material, "10.00"));
            jobSource = IssueId(await PostIssueOkAsync(manager,
                new IssueBody([UnreservedJobLine(job, requirement, material.Material, "4.00")])));
            nonJobSource = IssueId(await PostIssueOkAsync(manager,
                new IssueBody([NonJobLine(nonJob.Material, "4.00", "Workshop use")])));

            var invalidKey = Guid.NewGuid();
            using (var failed = await PostReturnAsync(manager,
                new ReturnBody([new ReturnLine(jobSource, "2.00"), new ReturnLine(nonJobSource, "5.00")]), invalidKey))
                await AssertProblemAsync(failed, HttpStatusCode.Conflict, "stock.dispositionCapacity");
            await AssertNoReceiptAsync(database, invalidKey);
            await AssertReconciledAsync(database, material.Material, 6m, 0m, 2, 3);
            await AssertReconciledAsync(database, nonJob.Material, 4m, 0m, 2, 2);

            mixed = new ReturnBody([new ReturnLine(nonJobSource, "1.00"), new ReturnLine(jobSource, "2.00", "Private job note")],
                new DateOnly(2026, 12, 6));
            var committed = await ReturnOkAsync(manager, mixed, key);
            Assert.Equal(key, committed.GetProperty("operationId").GetGuid());
            Assert.Equal("2026-12-06", committed.GetProperty("effectiveDate").GetString());
            Assert.Equal(new[] { nonJobSource, jobSource },
                committed.GetProperty("lines").EnumerateArray().Select(line => line.GetProperty("issueMovementId").GetGuid()));
            original = committed.GetRawText();
            posting = PostingId(committed);
            pure = new ReturnBody([new ReturnLine(nonJobSource, "1.00")]);
            await ReturnOkAsync(manager, pure, pureKey);

            using (var foreign = await approver.Client.GetAsync(Operations + key))
                await AssertProblemAsync(foreign, HttpStatusCode.NotFound, "resource.notFound");
            using (var actionChange = await PostAsync(manager, Delivery(nonJob), key))
                await AssertProblemAsync(actionChange, HttpStatusCode.Conflict, "operation.keyConflict");
            foreach (var changed in new[]
            {
                mixed with { Lines = [mixed.Lines[1], mixed.Lines[0]] },
                mixed with { Lines = [mixed.Lines[0] with { Reason = "Other reason" }, mixed.Lines[1]] },
                mixed with { Lines = [mixed.Lines[0] with { Quantity = "1.50" }, mixed.Lines[1]] },
                mixed with { Lines = [mixed.Lines[0] with { IssueMovementId = jobSource }, mixed.Lines[1]] },
                mixed with { EffectiveDate = null }
            })
            {
                using var conflict = await PostReturnAsync(manager, changed, key);
                await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "operation.keyConflict");
            }
        }

        clock.Advance(TimeSpan.FromSeconds(10));
        await using var restarted = database.CreateHost(clock);
        using var renewed = await SignInAsync(restarted, StaffRoles.FactoryManager, managerStaff);
        using var other = await SignInAsync(restarted, StaffRoles.ManagementApprover);
        // The caller lost its original response. Recover its references and then retry on the original key.
        var recovered = await GetAsync(renewed, Operations + key);
        Assert.Equal("PostStockReturn", recovered.GetProperty("operation").GetString());
        Assert.Contains(recovered.GetProperty("resultReferences").EnumerateArray(),
            item => item.GetProperty("type").GetString() == "issue_disposition");
        var later = await ReturnOkAsync(other, new ReturnBody([new ReturnLine(jobSource, "1.00")]), key);
        Assert.Equal("2026-12-07", later.GetProperty("effectiveDate").GetString());
        Assert.NotEqual(posting, PostingId(later));
        using (var response = await PostReturnAsync(renewed, mixed with
        {
            Lines = [mixed.Lines[0] with { Quantity = "1.0", Reason = "  Verified reusable material  " }, mixed.Lines[1]]
        }, key))
        {
            Assert.Equal("true", Assert.Single(response.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(original, (await RequireJsonAsync(response, HttpStatusCode.Created)).GetRawText());
        }
        Assert.Equal("1.00", (await GetAsync(renewed, History(jobSource))).GetProperty("remainingDispositionCapacity").GetString());
        using (var overPrecision = await PostReturnAsync(renewed,
            mixed with { Lines = [mixed.Lines[0] with { Quantity = "1.000" }, mixed.Lines[1]] }, key))
            await AssertProblemAsync(overPrecision, HttpStatusCode.UnprocessableEntity, "quantity.precision");
        using (var backdated = await PostReturnAsync(renewed, mixed))
            await AssertProblemAsync(backdated, HttpStatusCode.UnprocessableEntity, "validation.failed");

        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.read'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            var redacted = await GetAsync(renewed, $"{Postings}/{posting}");
            var movements = redacted.GetProperty("movements").EnumerateArray().ToArray();
            Assert.Equal(nonJobSource, movements[0].GetProperty("originalMovementId").GetGuid());
            foreach (var field in new[] { "jobId", "requirementId", "jobCardReference", "originalMovementId", "dispositionId", "reason" })
                Assert.Equal(JsonValueKind.Null, movements[1].GetProperty(field).ValueKind);
            var hiddenMovement = await GetAsync(renewed, $"{Movements}/{Id(movements[1])}");
            Assert.Equal(JsonValueKind.Null, hiddenMovement.GetProperty("dispositionId").ValueKind);
            using (var response = await renewed.Client.GetAsync(History(jobSource)))
                await AssertProblemAsync(response, HttpStatusCode.NotFound, "resource.notFound");
            using (var missing = await PostReturnAsync(renewed, new ReturnBody([new ReturnLine(jobSource, "1.00")])))
                await AssertProblemAsync(missing, HttpStatusCode.NotFound, "resource.notFound");
            using (var replay = await PostReturnAsync(renewed, mixed, key))
                await AssertProblemAsync(replay, HttpStatusCode.Forbidden, "auth.forbidden");
            using (var response = await renewed.Client.GetAsync(Operations + key))
                await AssertProblemAsync(response, HttpStatusCode.NotFound, "resource.notFound");

            await GetAsync(renewed, Operations + pureKey);
            await ReturnOkAsync(renewed, pure, pureKey);
            await ReturnOkAsync(renewed, pure);
            Assert.Equal("1.00", (await GetAsync(renewed, History(nonJobSource))).GetProperty("remainingDispositionCapacity").GetString());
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
    public async Task ReturnsRequireStaffCsrfActionPermissionAndStrictBoundedSourceInputs()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var anonymous = host.CreateClient();
        var material = await EstablishWithReceiptAsync(manager, approver, 0, "5");
        var issue = IssueId(await PostIssueOkAsync(manager, new IssueBody([NonJobLine(material.Material, "3", "Workshop use")])));
        var receiptId = IssueId(await PostResultAsync(manager, Delivery(material, "1")));
        var line = new ReturnLine(issue, "1");
        var body = new ReturnBody([line]);

        using (var response = await anonymous.PostAsJsonAsync(Returns, body))
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "auth.required");
        using (var response = await manager.Client.PostAsJsonAsync(Returns, body))
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "csrf.invalid");
        using (var response = await PostReturnAsync(manager, body, omitKey: true))
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "operation.keyRequired");
        using (var response = await PostReturnAsync(manager, body, Guid.Empty))
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "operation.invalidKey");
        foreach (var actor in new[] { viewer, operational, admin })
        {
            using var response = await PostReturnAsync(actor, body);
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        }

        using (var response = await operational.Client.GetAsync(History(issue)))
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        await ChangeStaffAsync(host, operational.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.StaffViewer)).Succeeded));
        await GetAsync(operational, History(issue));
        using (var response = await PostReturnAsync(operational, body))
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");

        foreach (var (invalid, status, code) in new (object, HttpStatusCode, string)[]
        {
            (new ReturnBody([line with { IssueMovementId = Guid.Empty }]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new ReturnBody([line with { IssueMovementId = Guid.NewGuid() }]), HttpStatusCode.NotFound, "resource.notFound"),
            (new ReturnBody([line with { IssueMovementId = receiptId }]), HttpStatusCode.NotFound, "resource.notFound"),
            (new ReturnBody([line with { Quantity = "0" }]), HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (new ReturnBody([line with { Quantity = "-1" }]), HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (new ReturnBody([line with { Quantity = "0.5" }]), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (new ReturnBody([line with { Quantity = "1.0" }]), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (new ReturnBody([line with { Quantity = "1e0" }]), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (new ReturnBody([line with { Quantity = "NaN" }]), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (new ReturnBody([line with { Reason = "  ! " }]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new ReturnBody([]), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new ReturnBody(Enumerable.Repeat(line, 101).ToArray()), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new { lines = new[] { new { issueMovementId = issue, quantity = 1, reason = "Verified" } } },
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (new { lines = new[] { new { issueMovementId = issue, quantity = "1", reason = "Verified", jobId = Guid.NewGuid() } } },
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest)
        })
        {
            var key = Guid.NewGuid();
            using var response = await PostReturnAsync(manager, invalid, key);
            await AssertProblemAsync(response, status, code);
            await AssertNoReceiptAsync(database, key);
        }
        using var oversized = new HttpRequestMessage(HttpMethod.Post, Returns)
        {
            Content = new StringContent(JsonSerializer.Serialize(new ReturnBody([line with { Reason = new string('x', 131_072) }])),
                Encoding.UTF8, "application/json")
        };
        oversized.Headers.Add("X-CSRF-Token", manager.Csrf);
        oversized.Headers.Add(IdempotentOperationContract.KeyHeader, Guid.NewGuid().ToString());
        using (var tooLarge = await manager.Client.SendAsync(oversized))
            await AssertProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, "request.tooLarge");
        using (var response = await viewer.Client.GetAsync(History(receiptId)))
            await AssertProblemAsync(response, HttpStatusCode.NotFound, "resource.notFound");
        using (var response = await viewer.Client.GetAsync(History(issue) + "?pageSize=101"))
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);

        Assert.Empty(Items((await GetAsync(viewer, History(issue))).GetProperty("dispositions")));
        await AssertReconciledAsync(database, material.Material, 3m, 0m, 3, 3);
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }
}
