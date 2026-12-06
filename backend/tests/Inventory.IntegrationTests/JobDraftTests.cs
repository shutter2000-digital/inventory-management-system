using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobDraftTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task CreatesExactDraftAndAppendsRevisionsWithStableIdentitiesAndNoStockEffects()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        var length = await CreateItemAsync(manager, precision: 2);
        var unit = await CreateItemAsync(manager, precision: 0);
        await EstablishAsync(manager, approver, OpeningLine(unit, "4"));
        var key = Guid.NewGuid();
        var draft = NewDraft(new DraftLine(length.Material, "1.25"), new DraftLine(unit.Material, "2"));
        var created = await CreateDraftAsync(manager, draft, key);
        var id = JobId(created);
        var initial = Snapshot(created);
        var a = LineFor(initial, length.Material);
        var b = LineFor(initial, unit.Material);
        Assert.Equal(draft.JobCardReference, Summary(created).GetProperty("jobCardReference").GetString());
        Assert.Equal("draft", Summary(created).GetProperty("status").GetString());
        Assert.Equal("0", Summary(created).GetProperty("version").GetString());
        Assert.Equal("1", initial.GetProperty("revision").GetString());
        Assert.Equal(manager.Staff.Id, initial.GetProperty("createdBy").GetGuid());
        Assert.Null(initial.GetProperty("approvedBy").GetString());
        Assert.Null(Summary(created).GetProperty("originalApprovedRevision").GetString());
        Assert.Null(Summary(created).GetProperty("currentApprovedRevision").GetString());
        Assert.Equal("1.25", a.GetProperty("requiredQuantity").GetString());
        Assert.Equal(length.Unit, a.GetProperty("material").GetProperty("baseUnitId").GetGuid());
        Assert.False(a.GetProperty("material").GetProperty("openingEstablished").GetBoolean());
        Assert.True(b.GetProperty("material").GetProperty("openingEstablished").GetBoolean());
        await AssertJobEvidenceAsync(database, key, id, JobCommands.Create, null);

        var editKey = Guid.NewGuid();
        var edit = new Edit("2.35", "0", "1");
        using var editedResponse = await EditAsync(approver, id, length.Material, edit, editKey);
        var edited = await RequireJsonAsync(editedResponse, HttpStatusCode.OK);
        var current = Snapshot(edited);
        Assert.Equal("1", Summary(edited).GetProperty("version").GetString());
        Assert.Equal("2", current.GetProperty("revision").GetString());
        Assert.Equal(approver.Staff.Id, current.GetProperty("createdBy").GetGuid());
        Assert.Equal(edit.Reason, current.GetProperty("reason").GetString());
        var changed = LineFor(current, length.Material);
        Assert.Equal(Id(a), Id(changed));
        Assert.Equal("2", changed.GetProperty("version").GetString());
        Assert.Equal("2.35", changed.GetProperty("requiredQuantity").GetString());
        Assert.Equal(b.GetRawText(), LineFor(current, unit.Material).GetRawText());
        Assert.Equal(initial.GetRawText(), (await GetAsync(viewer, Revision(id, 1))).GetRawText());
        Assert.Equal(edited.GetRawText(), (await GetAsync(viewer, $"{Jobs}/{id}")).GetRawText());
        await AssertJobEvidenceAsync(database, editKey, id, JobCommands.SetRequirement, edit.Reason);

        var extra = await CreateItemAsync(manager);
        using var added = await EditAsync(manager, id, extra.Material, new Edit("3.125", "1", null));
        var result = await RequireJsonAsync(added, HttpStatusCode.OK);
        Assert.Equal(3, Summary(result).GetProperty("requirementCount").GetInt32());
        Assert.Equal("3", LineFor(Snapshot(result), extra.Material).GetProperty("version").GetString());
        await ProblemAsync(EditAsync(manager, id, length.Material, edit), HttpStatusCode.Conflict, "resource.staleVersion");
        await ProblemAsync(EditAsync(manager, id, length.Material, new Edit("4", "2", "1")),
            HttpStatusCode.Conflict, "resource.staleVersion");
        await ProblemAsync(EditAsync(manager, id, length.Material, new Edit("4", "2", null)),
            HttpStatusCode.Conflict, "resource.staleVersion");
        await ProblemAsync(EditAsync(manager, id, length.Material, new Edit("0", "2", "2")),
            HttpStatusCode.UnprocessableEntity, "quantity.invalid");
        await AssertPositionAsync(database, length, opened: false);
        await AssertPositionAsync(database, unit, 4, opened: true, physical: 1, version: 1);
        Assert.Empty(Items(await GetAsync(viewer, $"{Movements}?materialId={length.Material}")));
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT NOT EXISTS (SELECT 1 FROM ims.reservations WHERE job_id = $1)
                AND NOT has_table_privilege('ims_runtime', 'ims.jobs', 'DELETE')
                AND NOT has_any_column_privilege('ims_runtime', 'ims.job_requirement_revisions', 'UPDATE')
                AND NOT has_any_column_privilege('ims_runtime', 'ims.reservation_events', 'UPDATE')
                AND NOT EXISTS (SELECT 1 FROM ims.stock_postings WHERE operation_receipt_id IN
                    (SELECT operation_receipt_id FROM ims.job_requirement_revisions WHERE job_id = $1))
            """, id));
    }

    [Fact]
    public async Task ValidatesInputSearchScopeAndUnsupportedRoutes()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var integer = await CreateItemAsync(manager, precision: 0);
        var length = await CreateItemAsync(manager, precision: 2);
        var draft = NewDraft(new DraftLine(length.Material, "1.25")) with { Title = "Synthetic 100% door" };
        var created = await CreateDraftAsync(manager, draft);
        var id = JobId(created);

        await ProblemAsync(CreateAsync(manager, draft with { JobCardReference = " " + draft.JobCardReference.ToLowerInvariant() + " " }),
            HttpStatusCode.Conflict, "job.duplicateReference");
        await ProblemAsync(CreateAsync(manager, NewDraft() with { Title = " \t " }), HttpStatusCode.UnprocessableEntity, "validation.failed");
        var badMaterial = Guid.NewGuid();
        await ProblemAsync(CreateAsync(manager, NewDraft(new DraftLine(badMaterial, "1"))), HttpStatusCode.NotFound, "resource.notFound");
        await ProblemAsync(CreateAsync(manager, NewDraft(new DraftLine(length.Material, "1"), new DraftLine(length.Material, "2"))),
            HttpStatusCode.UnprocessableEntity, "job.duplicateRequirement");
        foreach (var (material, quantity, status, code) in new[]
        {
            (integer.Material, "1.0", HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (length.Material, "1.250", HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (length.Material, "-1", HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (length.Material, "0", HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (length.Material, "1e2", HttpStatusCode.BadRequest, "request.invalid"),
            (length.Material, "NaN", HttpStatusCode.BadRequest, "request.invalid"),
            (length.Material, "1000000000000", HttpStatusCode.BadRequest, "request.invalid")
        })
        {
            var badKey = Guid.NewGuid();
            await ProblemAsync(CreateAsync(manager, NewDraft(new DraftLine(material, quantity)), badKey), status, code);
            await AssertNoReceiptAsync(database, badKey);
        }
        var invented = new { draft.JobCardReference, draft.Title, draft.Requirements, status = "active" };
        await ProblemAsync(CreateAsync(manager, invented), HttpStatusCode.BadRequest, "request.invalid");
        await ProblemAsync(CreateAsync(manager, new { draft.JobCardReference, draft.Title, requirements = new object?[] { null } }),
            HttpStatusCode.BadRequest, "request.invalid");
        await ProblemAsync(WriteAsync(manager, HttpMethod.Post, $"{Jobs}/{id}/activate", new { expectedVersion = "0" }),
            HttpStatusCode.BadRequest, "request.invalid");
        await ProblemAsync(WriteAsync(manager, HttpMethod.Post, $"{Jobs}/{id}/complete", new { expectedVersion = "0" }),
            HttpStatusCode.BadRequest, "request.invalid");
        await ProblemAsync(WriteAsync(manager, HttpMethod.Post, $"{Jobs}/{id}/exceptional-closure", new { expectedVersion = "0" }),
            HttpStatusCode.NotFound, "resource.notFound");
        await AssertGetProblemAsync(manager, Revision(Guid.NewGuid(), 1), HttpStatusCode.NotFound, "resource.notFound");
        await AssertGetProblemAsync(manager, Revision(id, 100), HttpStatusCode.NotFound, "resource.notFound");
        await AssertGetProblemAsync(manager, $"{Jobs}?status=unknown", HttpStatusCode.BadRequest, "request.invalid");
        await AssertGetProblemAsync(manager, $"{Jobs}?pageSize=101", HttpStatusCode.BadRequest, "request.invalid");
        var secondDraft = draft with { JobCardReference = draft.JobCardReference + "-2", Title = "Synthetic 100x door" };
        await CreateDraftAsync(manager, secondDraft);
        var page = await GetAsync(manager, $"{Jobs}?search={Uri.EscapeDataString(draft.JobCardReference)}&sort=jobCardReference&pageSize=1&page=2");
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(secondDraft.JobCardReference, Assert.Single(Items(page)).GetProperty("jobCardReference").GetString());
        var literal = await GetAsync(manager, $"{Jobs}?search=100%25&status=draft");
        Assert.Equal(id, Id(Assert.Single(Items(literal))));
        Assert.False(Assert.Single(Items(literal)).TryGetProperty("lines", out _));
    }

    [Fact]
    public async Task SameKeyReplayRemainsOriginalAcrossLaterEditsAndApplicationRestart()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var other = await SignInAsync(host, StaffRoles.ManagementApprover);
        var a = await CreateItemAsync(manager);
        var b = await CreateItemAsync(manager);
        var createKey = Guid.NewGuid();
        var editKey = Guid.NewGuid();
        var draft = NewDraft(new DraftLine(a.Material, "2.50"), new DraftLine(b.Material, "3"));
        var first = await CreateDraftAsync(manager, draft, createKey);
        var id = JobId(first);
        var edit = new Edit("5.00", "0", "1");
        using var revisionResponse = await EditAsync(manager, id, a.Material, edit, editKey);
        var revision = await RequireJsonAsync(revisionResponse, HttpStatusCode.OK);
        await ProblemAsync(CreateAsync(manager, draft with { Title = "Synthetic changed payload" }, createKey),
            HttpStatusCode.Conflict, "operation.keyConflict");
        await ProblemAsync(EditAsync(manager, id, a.Material, edit, createKey), HttpStatusCode.Conflict, "operation.keyConflict");
        await AssertGetProblemAsync(other, Operations + createKey, HttpStatusCode.NotFound, "resource.notFound");
        var otherDraft = await CreateDraftAsync(other, NewDraft(), createKey);
        Assert.NotEqual(id, JobId(otherDraft));

        await using var restarted = database.CreateHost();
        using var renewed = await SignInAsync(restarted, StaffRoles.FactoryManager, manager.Staff);
        var recovery = await GetAsync(renewed, Operations + createKey);
        Assert.Equal(JobCommands.Create, recovery.GetProperty("operation").GetString());
        var references = recovery.GetProperty("resultReferences").EnumerateArray().ToArray();
        Assert.Equal("job", references[0].GetProperty("type").GetString());
        Assert.Equal(id, Id(references[0]));
        Assert.All(references.Skip(1), item => Assert.Equal("job_requirement", item.GetProperty("type").GetString()));
        using var replay = await CreateAsync(renewed, draft with
        {
            JobCardReference = " " + draft.JobCardReference + " ",
            Requirements = [new DraftLine(b.Material, "3.0"), new DraftLine(a.Material, "2.5")]
        }, createKey);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(first.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.Created)).GetRawText());
        using var editReplay = await EditAsync(renewed, id, a.Material, edit with { RequiredQuantity = "5" }, editKey);
        Assert.Equal("true", Assert.Single(editReplay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(revision.GetRawText(), (await RequireJsonAsync(editReplay, HttpStatusCode.OK)).GetRawText());
        Assert.Equal(revision.GetRawText(), (await GetAsync(renewed, $"{Jobs}/{id}")).GetRawText());
        Assert.Equal(2, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.job_requirement_revisions WHERE job_id = $1", id));
    }

    [Fact]
    public async Task UsesStandardJobReadsAndCurrentGrantsForDirectAccessReplayAndRecovery()
    {
        await using var host = database.CreateHost();
        using var anonymous = host.CreateClient();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        var multi = await CreateStaffAsync(host, StaffRoles.SystemAdmin);
        await ChangeStaffAsync(host, multi, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded));
        using var combined = await SignInAsync(host, StaffRoles.SystemAdmin, multi);
        var draft = NewDraft();
        var key = Guid.NewGuid();
        var created = await CreateDraftAsync(manager, draft, key);
        var id = JobId(created);
        await ProblemAsync(anonymous.GetAsync(Jobs), HttpStatusCode.Unauthorized, "auth.required");
        await ProblemAsync(manager.Client.PostAsJsonAsync(Jobs, NewDraft()), HttpStatusCode.BadRequest, "csrf.invalid");
        await ProblemAsync(WriteAsync(manager, HttpMethod.Post, Jobs, NewDraft(), omitKey: true),
            HttpStatusCode.BadRequest, "operation.keyRequired");
        await ProblemAsync(CreateAsync(manager, NewDraft(), Guid.Empty), HttpStatusCode.BadRequest, "operation.invalidKey");
        Assert.Equal(id, JobId(await GetAsync(viewer, $"{Jobs}/{id}")));
        await ProblemAsync(CreateAsync(viewer, NewDraft()), HttpStatusCode.Forbidden, "auth.forbidden");
        await ProblemAsync(EditAsync(viewer, id, Guid.NewGuid(), new Edit("1", "0", null)),
            HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertGetProblemAsync(operational, $"{Jobs}/{id}", HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertGetProblemAsync(admin, Revision(id, 1), HttpStatusCode.Forbidden, "auth.forbidden");
        Assert.Equal(id, JobId(await GetAsync(combined, $"{Jobs}/{id}")));
        await CreateDraftAsync(combined, NewDraft());

        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.read'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            await ProblemAsync(CreateAsync(manager, draft, key), HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertGetProblemAsync(manager, Operations + key, HttpStatusCode.NotFound, "resource.notFound");
            await AssertGetProblemAsync(manager, $"{Jobs}/{id}", HttpStatusCode.Forbidden, "auth.forbidden");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.read' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    private static Task AssertGetProblemAsync(SignedIn actor, string path, HttpStatusCode status, string code) =>
        ProblemAsync(actor.Client.GetAsync(path), status, code);

    private static async Task ProblemAsync(Task<HttpResponseMessage> request, HttpStatusCode status, string code)
    {
        using var response = await request;
        await AssertProblemAsync(response, status, code);
    }
}
