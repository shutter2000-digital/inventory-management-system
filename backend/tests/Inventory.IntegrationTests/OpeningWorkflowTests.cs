using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

public sealed class OpeningWorkflowTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Fact]
    public async Task PreparesReplacesAndSubmitsWithoutStockEffectsThenPostsPositiveAndZeroLinesTogether()
    {
        var clock = new OpeningClock(new DateTimeOffset(2026, 12, 4, 18, 29, 58, TimeSpan.Zero));
        await using var host = database.CreateHost(clock);
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var positive = await CreateItemAsync(preparer);
        var zero = await CreateItemAsync(preparer, precision: 0);
        var removed = await CreateItemAsync(preparer, precision: 0);
        var original = await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(removed, "1"), OpeningLine(positive, "2")));
        var id = Id(original);
        Assert.Equal("draft", original.GetProperty("status").GetString());
        Assert.Equal(preparer.Staff.Id, original.GetProperty("preparedBy").GetGuid());
        Assert.Equal("0", original.GetProperty("version").GetString());
        await AssertPositionAsync(database, removed);
        await AssertEvidenceAsync(database, id, 0, 0, 0);

        var replacement = new
        {
            baselineDate = ObservationDate,
            sourceReference = " Revised synthetic count ",
            expectedVersion = "0",
            lines = new[] { OpeningLine(positive, "10.125"), OpeningLine(zero, "0") }
        };
        using var edited = await WriteAsync(preparer, HttpMethod.Put, Batches + "/" + id, replacement);
        var draft = await RequireJsonAsync(edited, HttpStatusCode.OK);
        Assert.Equal("Revised synthetic count", draft.GetProperty("sourceReference").GetString());
        Assert.Equal(preparer.Staff.Id, draft.GetProperty("preparedBy").GetGuid());
        Assert.Equal("1", draft.GetProperty("version").GetString());
        await AssertPositionAsync(database, positive);
        await AssertPositionAsync(database, zero);
        await AssertEvidenceAsync(database, id, 0, 0, 0);
        using var stale = await WriteAsync(preparer, HttpMethod.Put, Batches + "/" + id, replacement);
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "resource.staleVersion");

        var submitted = await SubmitAsync(preparer, id, "1");
        Assert.Equal("pending", submitted.GetProperty("status").GetString());
        Assert.Equal(preparer.Staff.Id, submitted.GetProperty("submittedBy").GetGuid());
        Assert.Equal("2", submitted.GetProperty("version").GetString());
        await AssertPositionAsync(database, positive);
        await AssertPositionAsync(database, zero);
        await AssertEvidenceAsync(database, id, 0, 0, 0);
        using var pendingEdit = await WriteAsync(preparer, HttpMethod.Put, Batches + "/" + id, replacement with { expectedVersion = "2" });
        await AssertProblemAsync(pendingEdit, HttpStatusCode.Conflict, "opening.invalidState");

        using var listed = await approver.Client.GetAsync(Batches + "?status=pending&pageSize=100");
        var queue = await RequireJsonAsync(listed, HttpStatusCode.OK);
        Assert.Contains(queue.GetProperty("items").EnumerateArray(), item => Id(item) == id);
        using var invalidFilter = await approver.Client.GetAsync(Batches + "?status=unknown");
        await AssertProblemAsync(invalidFilter, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);

        var key = Guid.NewGuid();
        using var posted = await ApproveAsync(approver, id, key, "2");
        var success = await RequireJsonAsync(posted, HttpStatusCode.OK);
        var batch = success.GetProperty("batch");
        var result = success.GetProperty("result");
        Assert.Equal("posted", batch.GetProperty("status").GetString());
        Assert.Equal("3", batch.GetProperty("version").GetString());
        Assert.Equal("2026-06-10", batch.GetProperty("baselineDate").GetString());
        Assert.Equal("2026-12-04", result.GetProperty("effectiveDate").GetString());
        Assert.Equal("Synthetic sign-off #1", batch.GetProperty("signOffReference").GetString());
        Assert.Equal(approver.Staff.Id, batch.GetProperty("decidedBy").GetGuid());
        Assert.Equal(key, result.GetProperty("operationId").GetGuid());
        Assert.Single(result.GetProperty("movementIds").EnumerateArray());
        Assert.NotEqual(Guid.Empty, result.GetProperty("postingId").GetGuid());
        var balances = result.GetProperty("balances").EnumerateArray().ToDictionary(item => item.GetProperty("materialId").GetGuid());
        Assert.Equal("10.125", balances[positive.Material].GetProperty("available").GetString());
        Assert.Equal("0", balances[zero.Material].GetProperty("available").GetString());
        Assert.Equal("0", balances[zero.Material].GetProperty("physicalVersion").GetString());
        Assert.Equal("1", balances[zero.Material].GetProperty("version").GetString());

        await AssertEvidenceAsync(database, id, 2, 1, 1);
        await AssertPositionAsync(database, positive, 10.125m, opened: true, physical: 1, version: 1);
        await AssertPositionAsync(database, zero, opened: true, version: 1);
        await AssertPositionAsync(database, removed);
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT event.actor_id = batch.decided_by
                AND event.after_data->'batch'->'summary'->>'signOffReference' = batch.sign_off_reference
                AND event.before_data->'batch'->'summary'->>'sourceReference' = batch.source_reference
                AND movement.quantity_delta = line.quantity AND movement.material_id = line.material_id
                AND movement.base_unit_id = line.base_unit_id AND movement.opening_line_id = line.id
                AND posting.operation_receipt_id = evidence.operation_receipt_id
            FROM ims.opening_batches AS batch
            JOIN control.audit_events AS event ON event.operation_receipt_id = batch.decision_operation_id
            JOIN ims.opening_lines AS line ON line.batch_id = batch.id AND line.quantity > 0
            JOIN ims.opening_establishments AS evidence ON evidence.opening_line_id = line.id
            JOIN ims.stock_movements AS movement ON movement.id = evidence.opening_movement_id
            JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
            WHERE batch.id = $1
            """, id));
        using var material = await preparer.Client.GetAsync($"/api/v1/materials/{zero.Material}");
        Assert.True((await RequireJsonAsync(material, HttpStatusCode.OK)).GetProperty("openingEstablished").GetBoolean());
        var persisted = await ReadBatchAsync(approver, id);
        var detailLines = persisted.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(result.GetProperty("movementIds")[0].GetGuid(), detailLines[0].GetProperty("openingMovementId").GetGuid());
        Assert.Equal(JsonValueKind.Null, detailLines[1].GetProperty("openingMovementId").ValueKind);

        clock.Advance(TimeSpan.FromSeconds(5));
        await using var restarted = database.CreateHost(clock);
        using var renewed = await SignInAsync(restarted, StaffRoles.ManagementApprover, approver.Staff);
        using var replay = await ApproveAsync(renewed, id, key, "2");
        Assert.True(replay.Headers.Contains(IdempotentOperationContract.ReplayHeader));
        Assert.Equal(success.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        using var recover = await renewed.Client.GetAsync(Operations + key);
        var recovery = await RequireJsonAsync(recover, HttpStatusCode.OK);
        Assert.Equal("ApproveOpeningBatch", recovery.GetProperty("operation").GetString());
        Assert.Equal(result.GetProperty("committedAt").GetDateTimeOffset(), recovery.GetProperty("committedAt").GetDateTimeOffset());
        Assert.Contains(recovery.GetProperty("resultReferences").EnumerateArray(), reference =>
            reference.GetProperty("type").GetString() == "opening_batch" && Id(reference) == id);
        using var hidden = await preparer.Client.GetAsync(Operations + key);
        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "resource.notFound");
        using var changed = await CommandAsync(renewed, id, "approve",
            new { expectedVersion = "2", reason = "Changed synthetic reason", signOffReference = "Synthetic sign-off #1" }, key);
        await AssertProblemAsync(changed, HttpStatusCode.Conflict, "operation.keyConflict");
        using var newKey = await ApproveAsync(renewed, id, revision: "3");
        await AssertProblemAsync(newKey, HttpStatusCode.Conflict, "opening.invalidState");
        await ChangeStaffAsync(restarted, renewed.Staff, async (users, user) =>
        {
            Assert.True((await users.RemoveFromRoleAsync(user, StaffRoles.ManagementApprover)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded);
        });
        using var lostGrant = await renewed.Client.GetAsync(Operations + key);
        await AssertProblemAsync(lostGrant, HttpStatusCode.NotFound, "resource.notFound");
        using var deniedReplay = await ApproveAsync(renewed, id, key, "2");
        await AssertProblemAsync(deniedReplay, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertEvidenceAsync(database, id, 2, 1, 1);
    }

    [Fact]
    public async Task AllZeroApprovalEstablishesEveryMaterialWithoutAnEmptyPosting()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var a = await CreateItemAsync(preparer, precision: 0);
        var b = await CreateItemAsync(preparer, precision: 0);
        var body = OpeningDraft(OpeningLine(a, "0"), OpeningLine(b, "0"));
        var id = Id(await CreateDraftAsync(preparer, body));
        await SubmitAsync(preparer, id);
        using var posted = await ApproveAsync(approver, id);
        var result = (await RequireJsonAsync(posted, HttpStatusCode.OK)).GetProperty("result");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("postingId").ValueKind);
        Assert.Empty(result.GetProperty("movementIds").EnumerateArray());
        await AssertEvidenceAsync(database, id, 2, 0, 0);
        await AssertPositionAsync(database, a, opened: true, version: 1);
        await AssertPositionAsync(database, b, opened: true, version: 1);

        using var repeated = await WriteAsync(preparer, HttpMethod.Post, Batches, body);
        await AssertProblemAsync(repeated, HttpStatusCode.Conflict, "opening.alreadyEstablished");
    }

    [Fact]
    public async Task RejectionKeepsHistoryAndAllowsEligibleArchiveAfterTheActiveReferenceEnds()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer);
        var id = Id(await CreateDraftAsync(preparer, OpeningDraft(OpeningLine(item, "3.125"))));
        var archivePath = $"/api/v1/materials/{item.Material}/archive";
        var archive = new { reason = "Synthetic archive", expectedVersion = "0" };
        using var blocked = await WriteAsync(preparer, HttpMethod.Post, archivePath, archive);
        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "catalogue.archiveBlocked");

        await SubmitAsync(preparer, id);
        var key = Guid.NewGuid();
        using var rejected = await CommandAsync(approver, id, "reject", new { expectedVersion = "1", reason = "Synthetic count disputed" }, key);
        var result = await RequireJsonAsync(rejected, HttpStatusCode.OK);
        var batch = result.GetProperty("batch");
        Assert.Equal("rejected", batch.GetProperty("status").GetString());
        Assert.Equal("2", batch.GetProperty("version").GetString());
        Assert.Equal("Synthetic count disputed", batch.GetProperty("decisionReason").GetString());
        Assert.Equal(approver.Staff.Id, batch.GetProperty("decidedBy").GetGuid());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("result").ValueKind);
        await AssertPositionAsync(database, item);
        await AssertEvidenceAsync(database, id, 0, 0, 0);

        using var archiveAfter = await WriteAsync(preparer, HttpMethod.Post, archivePath, archive);
        Assert.False((await RequireJsonAsync(archiveAfter, HttpStatusCode.OK)).GetProperty("active").GetBoolean());
        Assert.Single((await ReadBatchAsync(approver, id)).GetProperty("lines").EnumerateArray());
        using var resubmit = await CommandAsync(preparer, id, "submit", new { expectedVersion = "2" });
        await AssertProblemAsync(resubmit, HttpStatusCode.Conflict, "opening.invalidState");
    }

    [Fact]
    public async Task ValidatesDraftShapeExactQuantitiesSourceReferencesAndDecisionEvidence()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(preparer, precision: 0);
        var inactive = await CreateItemAsync(preparer, precision: 0);
        using var archived = await WriteAsync(preparer, HttpMethod.Post, $"/api/v1/materials/{inactive.Material}/archive",
            new { expectedVersion = "0", reason = "Synthetic inactive fixture" });
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);

        var line = OpeningLine(item, "1");
        var ordinary = OpeningDraft(line);
        var cases = new (object Body, HttpStatusCode Status, string Code)[]
        {
            (ordinary with { Lines = [] }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (ordinary with { Lines = Enumerable.Repeat(line, 101).ToArray() }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (ordinary with { SourceReference = " " }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (ordinary with { Lines = [line, line] }, HttpStatusCode.UnprocessableEntity, "opening.duplicateMaterial"),
            (ordinary with { Lines = [line with { BaseUnitId = Guid.NewGuid() }] }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (OpeningDraft(OpeningLine(inactive, "1")), HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (OpeningDraft(OpeningLine(item, "1.5")), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (OpeningDraft(OpeningLine(item, "0.0")), HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (OpeningDraft(OpeningLine(item, "-1")), HttpStatusCode.UnprocessableEntity, "quantity.invalid"),
            (OpeningDraft(OpeningLine(item, "1000000000000")), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (OpeningDraft(OpeningLine(item, "1.0000001")), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (OpeningDraft(OpeningLine(item, "NaN")), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (OpeningDraft(OpeningLine(item, "Infinity")), HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (ordinary with { BaselineDate = new DateOnly(2099, 1, 1) }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (new { ordinary.BaselineDate, ordinary.SourceReference, ordinary.Lines, preparedBy = Guid.NewGuid() },
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (new { ordinary.BaselineDate, ordinary.SourceReference, lines = new object?[] { null } },
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest),
            (new { ordinary.BaselineDate, lines = new[] { line } }, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest)
        };
        foreach (var (body, status, code) in cases)
        {
            var key = Guid.NewGuid();
            using var declined = await WriteAsync(preparer, HttpMethod.Post, Batches, body, key);
            await AssertProblemAsync(declined, status, code);
            await AssertNoReceiptAsync(database, key);
        }

        var id = Id(await CreateDraftAsync(preparer, ordinary));
        using var premature = await ApproveAsync(approver, id, revision: "0");
        await AssertProblemAsync(premature, HttpStatusCode.Conflict, "opening.invalidState");
        await SubmitAsync(preparer, id);
        using var missingSignoff = await CommandAsync(approver, id, "approve", new { expectedVersion = "1", reason = "Synthetic review" });
        await AssertProblemAsync(missingSignoff, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        using var emptySignoff = await CommandAsync(approver, id, "approve",
            new { expectedVersion = "1", reason = "Synthetic review", signOffReference = " " });
        await AssertProblemAsync(emptySignoff, HttpStatusCode.UnprocessableEntity, "validation.failed");
        using var emptyReason = await CommandAsync(approver, id, "reject", new { expectedVersion = "1", reason = " " });
        await AssertProblemAsync(emptyReason, HttpStatusCode.UnprocessableEntity, "validation.failed");
        await AssertEvidenceAsync(database, id, 0, 0, 0);
        await AssertPositionAsync(database, item);
    }

    [Fact]
    public async Task EnforcesAccessOwnershipAntiforgeryAndIndependentApprovalAcrossCombinedRoles()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var colleague = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var anonymous = CreateClient(host);
        using var unauthenticated = await anonymous.GetAsync(Batches);
        await AssertProblemAsync(unauthenticated, HttpStatusCode.Unauthorized, "auth.required");
        var item = await CreateItemAsync(preparer);
        var draft = OpeningDraft(OpeningLine(item, "2"));
        var key = Guid.NewGuid();
        using var noCsrf = await WriteAsync(preparer, HttpMethod.Post, Batches, draft, key, useCsrf: false);
        await AssertProblemAsync(noCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var badCsrf = await WriteAsync(preparer with { Csrf = "invalid" }, HttpMethod.Post, Batches, draft, key);
        await AssertProblemAsync(badCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var noKey = await WriteAsync(preparer, HttpMethod.Post, Batches, draft, omitKey: true);
        await AssertProblemAsync(noKey, HttpStatusCode.BadRequest, "operation.keyRequired");
        foreach (var role in new[] { StaffRoles.StaffViewer, StaffRoles.OperationalViewer, StaffRoles.SystemAdmin })
        {
            using var reader = await SignInAsync(host, role);
            using var unseen = await reader.Client.GetAsync(Batches);
            await AssertProblemAsync(unseen, HttpStatusCode.Forbidden, "auth.forbidden");
            using var denied = await WriteAsync(reader, HttpMethod.Post, Batches, draft, key);
            await AssertProblemAsync(denied, HttpStatusCode.Forbidden, "auth.forbidden");
        }

        var id = Id(await CreateDraftAsync(preparer, draft));
        var change = new { draft.BaselineDate, draft.SourceReference, draft.Lines, expectedVersion = "0" };
        using var edit = await WriteAsync(colleague, HttpMethod.Put, Batches + "/" + id, change, key);
        await AssertProblemAsync(edit, HttpStatusCode.Forbidden, "auth.forbidden");
        using var submit = await CommandAsync(colleague, id, "submit", new { expectedVersion = "0" }, key);
        await AssertProblemAsync(submit, HttpStatusCode.Forbidden, "auth.forbidden");
        await SubmitAsync(preparer, id);
        using var deniedApproval = await ApproveAsync(colleague, id, key);
        await AssertProblemAsync(deniedApproval, HttpStatusCode.Forbidden, "auth.forbidden");

        await ChangeStaffAsync(host, preparer.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.ManagementApprover)).Succeeded));
        using var self = await ApproveAsync(preparer, id, key);
        await AssertProblemAsync(self, HttpStatusCode.Forbidden, "approval.selfApproval");
        using var selfRejection = await CommandAsync(preparer, id, "reject",
            new { expectedVersion = "1", reason = "Synthetic self rejection" }, key);
        await AssertProblemAsync(selfRejection, HttpStatusCode.Forbidden, "approval.selfApproval");
        await AssertNoReceiptAsync(database, key);
        await AssertPositionAsync(database, item);

        using var logout = await WriteAsync(approver, HttpMethod.Post, "/api/v1/auth/logout", null, omitKey: true);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var expired = await ApproveAsync(approver, id, key);
        await AssertProblemAsync(expired, HttpStatusCode.Unauthorized, "auth.required");
        await AssertEvidenceAsync(database, id, 0, 0, 0);
    }

    private sealed class OpeningClock(DateTimeOffset instant) : TimeProvider
    {
        private long ticks = instant.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
