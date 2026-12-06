using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobActivationRuntimeTests(AuthenticationDatabaseFixture database)
    : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string LockPosition = "SELECT material_id FROM ims.stock_positions WHERE material_id = $1 FOR NO KEY UPDATE";
    private const string LockJob = "SELECT id FROM ims.jobs WHERE id = $1 FOR NO KEY UPDATE";
    private const string LockAccount = "SELECT id FROM identity.users WHERE id = $1 FOR NO KEY UPDATE";

    [Fact]
    public async Task ConfirmedPolicyCoversFullPartialMixedAllZeroOptionalSignOffAndSelfPreparedApproval()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var anonymous = host.CreateClient();

        // Scenario A: Full allocation (req=5, avail=10 -> alloc=5, shortage=0, H=10, R=5, A=5) with omitted signOffReference.
        var fullMat = await EstablishWithReceiptAsync(manager, approver, 0, "10");
        var fullJobId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(fullMat.Material, "5"))));
        var fullPreview = await PreviewAsync(manager, fullJobId);
        var fullKey = Guid.NewGuid();
        var fullLine = Assert.Single(fullPreview.GetProperty("lines").EnumerateArray());
        var omittedPayload = new
        {
            expectedJobVersion = "0",
            expectedRequirementRevision = "1",
            reason = "Self-prepared Factory Manager digital sign-off",
            allocations = new[]
            {
                new
                {
                    requirementId = fullLine.GetProperty("requirementId").GetGuid(),
                    materialId = fullMat.Material,
                    requiredQuantity = "5",
                    proposedAllocation = "5",
                    expectedStockVersion = fullLine.GetProperty("stockVersion").GetString()!
                }
            }
        };
        using var fullResp = await ActivateAsync(manager, fullJobId, omittedPayload, fullKey);
        var fullJson = await RequireJsonAsync(fullResp, HttpStatusCode.OK);
        Assert.Equal("active", Summary(fullJson.GetProperty("job")).GetProperty("status").GetString());
        Assert.Equal(manager.Staff.Id, fullJson.GetProperty("approvedBy").GetGuid());
        Assert.Equal(JsonValueKind.Null, fullJson.GetProperty("signOffReference").ValueKind);
        Assert.Equal(JsonValueKind.Null, Snapshot(fullJson.GetProperty("job")).GetProperty("signOffReference").ValueKind);
        var fullAlloc = Assert.Single(fullJson.GetProperty("allocations").EnumerateArray());
        Assert.Equal("5", fullAlloc.GetProperty("allocatedQuantity").GetString());
        Assert.Equal("0", fullAlloc.GetProperty("shortage").GetString());
        // Minimal response omits warehouse onHand and lowStockThreshold.
        Assert.False(fullAlloc.TryGetProperty("onHand", out _));
        Assert.False(fullAlloc.TryGetProperty("lowStockThreshold", out _));
        await AssertReconciledAsync(database, fullMat.Material, 10m, 5m, physicalVersion: 1, version: 2);
        Assert.Equal(JsonValueKind.Null, Snapshot(await GetAsync(manager, $"{Jobs}/{fullJobId}")).GetProperty("signOffReference").ValueKind);

        // Explicit null signOffReference produces the exact same canonical fingerprint as omitted!
        var nullPlan = BuildPlanFromPreview(fullPreview, reason: "Self-prepared Factory Manager digital sign-off", signOffReference: null);
        using (var nullReplay = await ActivateAsync(manager, fullJobId, nullPlan, fullKey))
        {
            Assert.Equal("true", Assert.Single(nullReplay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(fullJson.GetRawText(), (await RequireJsonAsync(nullReplay, HttpStatusCode.OK)).GetRawText());
        }
        // Changing null -> "REF-1" on same Idempotency-Key conflicts!
        using (var refConflict = await ActivateAsync(manager, fullJobId, nullPlan with { SignOffReference = "REF-1" }, fullKey))
            await AssertProblemAsync(refConflict, HttpStatusCode.Conflict, "operation.keyConflict");

        // Q04-D2 contrast: the SAME actor (with combined roles) still CANNOT self-approve an opening batch!
        var dualMat = await CreateItemAsync(manager, 0);
        await database.ExecuteAsMigratorAsync("""
            INSERT INTO identity.user_roles (user_id, role_id)
            SELECT $1, id FROM identity.roles WHERE code = 'MANAGEMENT_APPROVER' ON CONFLICT DO NOTHING
            """, manager.Staff.Id);
        try
        {
            var batchId = Id(await CreateDraftAsync(manager, OpeningDraft(OpeningLine(dualMat, "4"))));
            await SubmitAsync(manager, batchId);
            using var selfOpening = await ApproveAsync(manager, batchId);
            await AssertProblemAsync(selfOpening, HttpStatusCode.Forbidden, "approval.selfApproval");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                DELETE FROM identity.user_roles
                WHERE user_id = $1 AND role_id = (SELECT id FROM identity.roles WHERE code = 'MANAGEMENT_APPROVER')
                """, manager.Staff.Id);
        }

        // Scenario C: Mixed allocation (full + partial + verified zero) with trimmed signOffReference.
        var mixFull = await EstablishWithReceiptAsync(manager, approver, 0, "12");
        var mixPart = await EstablishWithReceiptAsync(manager, approver, 2, "40.25");
        var mixZero = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var mixJobId = JobId(await CreateDraftAsync(manager, NewDraft(
            new DraftLine(mixFull.Material, "4"),
            new DraftLine(mixPart.Material, "100.00"),
            new DraftLine(mixZero.Material, "3"))));
        var mixKey = Guid.NewGuid();
        var mixPreview = await PreviewAsync(manager, mixJobId);
        var mixPlan = BuildPlanFromPreview(mixPreview, reason: "Mixed activation", signOffReference: "  EXT-DOC-77  ");
        using var mixResp = await ActivateAsync(manager, mixJobId, mixPlan, mixKey);
        var mixJson = await RequireJsonAsync(mixResp, HttpStatusCode.OK);
        Assert.Equal("EXT-DOC-77", mixJson.GetProperty("signOffReference").GetString());
        Assert.Equal("EXT-DOC-77", (await GetAsync(manager, $"{Jobs}/{mixJobId}/requirement-revisions/2"))
            .GetProperty("signOffReference").GetString());
        await AssertReconciledAsync(database, mixFull.Material, 12m, 4m, 1, 2);
        await AssertReconciledAsync(database, mixPart.Material, 40.25m, 40.25m, 1, 2);
        await AssertReconciledAsync(database, mixZero.Material, 0m, 0m, 0, 1);
        Assert.Equal(2L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.reservations WHERE job_id = $1", mixJobId));
        // Trimmed "EXT-DOC-77" matches "  EXT-DOC-77  " on replay.
        using (var trimReplay = await ActivateAsync(manager, mixJobId, mixPlan with { SignOffReference = "EXT-DOC-77" }, mixKey))
        {
            Assert.Equal("true", Assert.Single(trimReplay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(mixJson.GetRawText(), (await RequireJsonAsync(trimReplay, HttpStatusCode.OK)).GetRawText());
        }

        // Scenario D: All-zero verified allocation -> Active job, 0 reservations/events, version unchanged, valid audit/receipt.
        var zeroOnlyMat = await EstablishWithReceiptAsync(manager, approver, 2, "0.00");
        var zeroJobId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(zeroOnlyMat.Material, "25.50"))));
        var zeroKey = Guid.NewGuid();
        var zeroJson = await ActivateFromPreviewAsync(manager, zeroJobId, key: zeroKey, reason: "All-zero verified opening", signOffReference: null);
        Assert.Equal("active", Summary(zeroJson.GetProperty("job")).GetProperty("status").GetString());
        var zeroLine = Assert.Single(zeroJson.GetProperty("allocations").EnumerateArray());
        Assert.Equal(0m, Quantity(zeroLine, "allocatedQuantity"));
        Assert.Equal("25.50", zeroLine.GetProperty("shortage").GetString());
        Assert.Equal(JsonValueKind.Null, zeroLine.GetProperty("reservationId").ValueKind);
        await AssertReconciledAsync(database, zeroOnlyMat.Material, 0m, 0m, 0, 1);
        await AssertReservationOperationEvidenceAsync(database, zeroKey, zeroJobId, JobActivationCommands.ActionName, 0, "All-zero verified opening");

        // Auth matrix: anonymous 401, no CSRF 400, viewer/operational/admin 403.
        var authJobId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(fullMat.Material, "2"))));
        var authPlan = BuildPlanFromPreview(await PreviewAsync(manager, authJobId));
        using (var r = await anonymous.PostAsJsonAsync($"{Jobs}/{authJobId}/activate", authPlan))
            await AssertProblemAsync(r, HttpStatusCode.Unauthorized, "auth.required");
        using (var r = await manager.Client.PostAsJsonAsync($"{Jobs}/{authJobId}/activate", authPlan))
            await AssertProblemAsync(r, HttpStatusCode.BadRequest, "csrf.invalid");
        using (var r = await ActivateAsync(manager, authJobId, authPlan, omitKey: true))
            await AssertProblemAsync(r, HttpStatusCode.BadRequest, "operation.keyRequired");
        foreach (var denied in new[] { viewer, operational, admin })
        {
            using var r = await ActivateAsync(denied, authJobId, authPlan);
            await AssertProblemAsync(r, HttpStatusCode.Forbidden, "auth.forbidden");
        }
    }

    [Fact]
    public async Task RejectsDeliberateUnderAllocationMalformedSignOffAndInvalidPlanShapesWithoutSideEffects()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "8");
        var mat2 = await EstablishWithReceiptAsync(manager, approver, 0, "5");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "10"), new DraftLine(mat2.Material, "4")));
        var jobId = JobId(draft);
        var preview = await PreviewAsync(manager, jobId);
        var validPlan = BuildPlanFromPreview(preview, signOffReference: null);
        var l0 = Assert.Single(validPlan.Allocations, a => a.MaterialId == mat.Material);
        var l1 = Assert.Single(validPlan.Allocations, a => a.MaterialId == mat2.Material);

        foreach (var (body, status, code) in new (object, HttpStatusCode, string)[]
        {
            // Q05-D2: deliberate under-allocation while stock is available (8 available, 10 required, submitted 5).
            (BuildPlanFromPreview(preview, l => l.GetProperty("material").GetProperty("materialId").GetGuid() == mat.Material ? "5" : "4"),
                HttpStatusCode.Conflict, "job.staleAllocationPlan"),
            // Over-required (submitted 11 > required 10).
            (validPlan with { Allocations = [l0 with { ProposedAllocation = "11" }, l1] }, HttpStatusCode.Conflict, "job.requirementConflict"),
            // Over-available (submitted 9 > available 8, <= required 10).
            (validPlan with { Allocations = [l0 with { ProposedAllocation = "9" }, l1] }, HttpStatusCode.Conflict, "stock.insufficientAvailable"),
            // Malformed signOffReference values (whitespace-only, control char, >128 chars).
            (validPlan with { SignOffReference = "" }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (validPlan with { SignOffReference = "   " }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (validPlan with { SignOffReference = "REF\nLINE2" }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (validPlan with { SignOffReference = new string('X', 129) }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            // Missing line, duplicate line, wrong material, wrong requirement, stale required quantity, invalid precision, extra field.
            (validPlan with { Allocations = [l0] }, HttpStatusCode.Conflict, "job.staleAllocationPlan"),
            (validPlan with { Allocations = [l0, l0] }, HttpStatusCode.UnprocessableEntity, "job.duplicateRequirement"),
            (validPlan with { Allocations = [l0 with { MaterialId = mat2.Material }, l1] }, HttpStatusCode.Conflict, "job.staleAllocationPlan"),
            (validPlan with { Allocations = [l0 with { RequirementId = Guid.NewGuid() }, l1] }, HttpStatusCode.Conflict, "job.staleAllocationPlan"),
            (validPlan with { Allocations = [l0 with { RequiredQuantity = "9" }, l1] }, HttpStatusCode.Conflict, "job.staleAllocationPlan"),
            (validPlan with { Allocations = [l0 with { ProposedAllocation = "8.0" }, l1] }, HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (new { expectedJobVersion = "0", expectedRequirementRevision = "1", reason = "Extra", allocations = validPlan.Allocations, extra = 1 },
                HttpStatusCode.BadRequest, "request.invalid")
        })
        {
            var badKey = Guid.NewGuid();
            using var resp = await ActivateAsync(manager, jobId, body, badKey);
            await AssertProblemAsync(resp, status, code);
            await AssertNoReceiptAsync(database, badKey);
        }

        Assert.Equal("draft", Summary(await GetAsync(manager, $"{Jobs}/{jobId}")).GetProperty("status").GetString());
        await AssertReconciledAsync(database, mat.Material, 8m, 0m, 1, 1);
        await AssertReconciledAsync(database, mat2.Material, 5m, 0m, 1, 1);
    }

    [Fact]
    public async Task NetZeroReallocationInvalidatesDraftActivationPreviewAndRevocationBlocksReplay()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "0");
        var jobSrc = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "4")));
        var jobDst = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "4")));
        var srcId = JobId(jobSrc);
        var dstId = JobId(jobDst);
        var srcReq = Id(LineFor(Snapshot(jobSrc), mat.Material));
        var dstReq = Id(LineFor(Snapshot(jobDst), mat.Material));
        await ActivateFromPreviewAsync(manager, srcId);
        await ActivateFromPreviewAsync(manager, dstId);
        await PostResultAsync(manager, Delivery(mat, "10"));
        var resSrc = Assert.Single((await ReserveOkAsync(manager, srcId,
            new ReserveBody("1", "2", [new ReserveLine(srcReq, mat.Material, "4")])))
            .GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

        var waitingId = JobId(await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "6"))));
        var stalePlan = BuildPlanFromPreview(await PreviewAsync(manager, waitingId));

        // Net-zero cross-job reallocation leaves H=10, R=4, A=6 identical but advances stock_positions.version 3 -> 4!
        await ReallocateOkAsync(manager, new ReallocateBody(srcId, "1", dstId, "1", "2", "Priority shift",
            [new ReallocateLine(resSrc, srcReq, dstReq, mat.Material, "2", "0")]));
        using (var stale = await ActivateAsync(manager, waitingId, stalePlan))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "job.staleAllocationPlan");

        // Fresh preview succeeds; revoking jobs.activate blocks replay (403) and recovery (404).
        var freshKey = Guid.NewGuid();
        var freshPlan = BuildPlanFromPreview(await PreviewAsync(manager, waitingId), signOffReference: null);
        using (var ok = await ActivateAsync(manager, waitingId, freshPlan, freshKey))
            await RequireJsonAsync(ok, HttpStatusCode.OK);

        await database.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.activate'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);
        try
        {
            using var deniedReplay = await ActivateAsync(manager, waitingId, freshPlan, freshKey);
            await AssertProblemAsync(deniedReplay, HttpStatusCode.Forbidden, "auth.forbidden");
            using var deniedRecovery = await manager.Client.GetAsync(Operations + freshKey);
            await AssertProblemAsync(deniedRecovery, HttpStatusCode.NotFound, "resource.notFound");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                INSERT INTO identity.role_permissions (role_id, permission_key)
                SELECT id, 'jobs.activate' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                """);
        }
    }

    [Fact]
    public async Task ConcurrentSameDraftActivationDuplicateKeysAndRevocationSerializeSafely()
    {
        await using var host = database.CreateHost();
        using var a1 = await SignInAsync(host, StaffRoles.FactoryManager);
        using var a2 = await SignInAsync(host, StaffRoles.FactoryManager, a1.Staff);
        using var b = await SignInAsync(host, StaffRoles.ManagementApprover);

        // Two distinct actors activating the same draft simultaneously -> exactly one succeeds, other gets job.invalidState.
        var mat = await EstablishWithReceiptAsync(a1, b, 0, "10");
        var draftId = JobId(await CreateDraftAsync(a1, NewDraft(new DraftLine(mat.Material, "6"))));
        var plan = BuildPlanFromPreview(await PreviewAsync(a1, draftId), signOffReference: null);
        await using (var barrier = await HoldAsync(LockJob, draftId))
        {
            var t1 = ActivateAsync(a1, draftId, plan);
            var t2 = ActivateAsync(b, draftId, plan);
            try { await WaitForBlockedAsync(barrier.Pid, "SELECT * FROM ims.jobs", 2); }
            finally { await barrier.ReleaseAsync(); }
            using var r1 = await t1;
            using var r2 = await t2;
            Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.OK);
            var loser = Assert.Single(new[] { r1, r2 }, r => r.StatusCode == HttpStatusCode.Conflict);
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "job.invalidState");
        }
        await AssertReconciledAsync(database, mat.Material, 10m, 6m, 1, 2);

        // Concurrent identical activation key replays exact committed result once.
        var dupId = JobId(await CreateDraftAsync(a1, NewDraft(new DraftLine(mat.Material, "3"))));
        var dupPlan = BuildPlanFromPreview(await PreviewAsync(a1, dupId), signOffReference: "DUP-1");
        var dupKey = Guid.NewGuid();
        await using (var barrier = await HoldAsync(LockPosition, mat.Material))
        {
            var first = ActivateAsync(a1, dupId, dupPlan, dupKey);
            Task<HttpResponseMessage> second;
            try
            {
                await WaitForBlockedAsync(barrier.Pid, "ims.stock_positions", 1);
                second = ActivateAsync(a2, dupId, dupPlan, dupKey);
                await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
            }
            finally { await barrier.ReleaseAsync(); }
            using var orig = await first;
            using var replay = await second;
            var origJson = await RequireJsonAsync(orig, HttpStatusCode.OK);
            Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
            Assert.Equal(origJson.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.OK)).GetRawText());
        }
        await AssertReconciledAsync(database, mat.Material, 10m, 9m, 1, 3);

        // Concurrent permission revocation while activation waits on actor lock.
        var revId = JobId(await CreateDraftAsync(a1, NewDraft(new DraftLine(mat.Material, "1"))));
        var revPlan = BuildPlanFromPreview(await PreviewAsync(a1, revId), signOffReference: null);
        var revKey = Guid.NewGuid();
        await using (var barrier = await HoldAsync(LockAccount, a1.Staff.Id))
        {
            var pending = ActivateAsync(a1, revId, revPlan, revKey);
            try
            {
                await WaitForBlockedAsync(barrier.Pid, "identity.users", 1);
                await database.ExecuteAsMigratorAsync("""
                    DELETE FROM identity.role_permissions WHERE permission_key = 'jobs.activate'
                        AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
                    """);
            }
            finally { await barrier.ReleaseAsync(); }
            try
            {
                using var resp = await pending;
                await AssertProblemAsync(resp, HttpStatusCode.Forbidden, "auth.forbidden");
                await AssertNoReceiptAsync(database, revKey);
            }
            finally
            {
                await database.ExecuteAsMigratorAsync("""
                    INSERT INTO identity.role_permissions (role_id, permission_key)
                    SELECT id, 'jobs.activate' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
                    """);
            }
        }
        Assert.Equal("draft", Summary(await GetAsync(a1, $"{Jobs}/{revId}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task DatabaseTriggersBlockRuntimeLifecycleBypassUnderAllocationAndPopulatedDowngrade()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);

        var mat = await EstablishWithReceiptAsync(manager, approver, 0, "10");
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(mat.Material, "8")));
        var jobId = JobId(draft);
        var reqId = Id(LineFor(Snapshot(draft), mat.Material));

        await using var runtime = new NpgsqlConnection(database.Runtime);
        await runtime.OpenAsync();

        // Direct unbacked transitions blocked for ims_runtime by protect_job_identity / require_valid_job_activation.
        foreach (var status in new[] { "active", "completed", "cancelled" })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var cmd = new NpgsqlCommand(
                    $"UPDATE ims.jobs SET status = '{status}', version = version + 1 WHERE id = $1", runtime);
                cmd.Parameters.AddWithValue(jobId);
                await cmd.ExecuteNonQueryAsync();
            });
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        }

        // Direct ActivateJob SQL with deliberate under-allocation (0 allocated while 10 available) blocked at commit by trigger!
        var underEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var tx = await runtime.BeginTransactionAsync();
            var receiptId = Guid.NewGuid();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES (@op, @actor, @op, 'ActivateJob', repeat('c', 64), 1, transaction_timestamp());
                INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at)
                VALUES (@job, 2, @op, @actor, transaction_timestamp(), 'Under-allocated bypass attempt', 1, @actor, transaction_timestamp());
                INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
                VALUES (@job, 2, @req, 8, 1);
                UPDATE ims.jobs SET status = 'active', version = 1, current_requirement_revision = 2,
                    original_approved_revision = 2, current_approved_revision = 2, updated_by = @actor, updated_at = transaction_timestamp()
                WHERE id = @job;
                INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                VALUES (gen_random_uuid(), @actor, @op, 'business', 'ActivateJob', 'job', @job::text, transaction_timestamp());
                UPDATE control.operation_receipts
                SET committed_at = transaction_timestamp(),
                    result_metadata = jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', @job::text)
                WHERE id = @op;
                """, runtime, tx);
            cmd.Parameters.AddWithValue("op", receiptId);
            cmd.Parameters.AddWithValue("actor", manager.Staff.Id);
            cmd.Parameters.AddWithValue("job", jobId);
            cmd.Parameters.AddWithValue("req", reqId);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, underEx.SqlState);

        // Stamping approved_by under SetDraftJobRequirement blocked by check_job_revision_claim.
        var stampEx = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var tx = await runtime.BeginTransactionAsync();
            var opId = Guid.NewGuid();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES (@op, @actor, @op, 'SetDraftJobRequirement', repeat('d', 64), 1, transaction_timestamp());
                INSERT INTO ims.job_requirement_revisions (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at)
                VALUES (@job, 2, @op, @actor, transaction_timestamp(), 'Spoofed approval', 1, @actor, transaction_timestamp());
                """, runtime, tx);
            cmd.Parameters.AddWithValue("op", opId);
            cmd.Parameters.AddWithValue("actor", manager.Staff.Id);
            cmd.Parameters.AddWithValue("job", jobId);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation, stampEx.SqlState);

        // Once legitimately activated, ims_runtime cannot revert active->draft, move to completed/cancelled, or mutate original_approved_revision.
        await ActivateFromPreviewAsync(manager, jobId, signOffReference: null);
        foreach (var badSql in new[]
        {
            "UPDATE ims.jobs SET status = 'draft', version = version + 1 WHERE id = $1",
            "UPDATE ims.jobs SET status = 'completed', version = version + 1 WHERE id = $1",
            "UPDATE ims.jobs SET status = 'cancelled', version = version + 1 WHERE id = $1",
            "UPDATE ims.jobs SET original_approved_revision = 1, version = version + 1 WHERE id = $1"
        })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var cmd = new NpgsqlCommand(badSql, runtime);
                cmd.Parameters.AddWithValue(jobId);
                await cmd.ExecuteNonQueryAsync();
            });
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        }

        // Verify JobActivationRuntime Down() refuses rollback when a committed ActivateJob receipt exists.
        await using var tempDb = PostgreSqlTestDatabase.Create();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var (migConn, runConn) = await PostgreSqlTestDatabase.StartAsync(tempDb, ct);
        await InventoryPersistence.ApplyMigrationsAsync(migConn, ct);
        await using var tempHost = new InventoryTestHost("Development", runConn);
        using var m = await SignInAsync(tempHost, StaffRoles.FactoryManager);
        using var ap = await SignInAsync(tempHost, StaffRoles.ManagementApprover);
        var item = await EstablishWithReceiptAsync(m, ap, 0, "0");
        var jId = JobId(await CreateDraftAsync(m, NewDraft(new DraftLine(item.Material, "2"))));
        await ActivateFromPreviewAsync(m, jId, signOffReference: null);
        await using var ctx = new InventoryDbContext(new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(migConn, o => o.MigrationsHistoryTable("__EFMigrationsHistory", "public")).Options);
        await Assert.ThrowsAsync<PostgresException>(() =>
            ctx.GetService<IMigrator>().MigrateAsync("20261206093515_StockIssues", ct));
    }

    private async Task<HeldRow> HoldAsync(string sql, Guid id)
    {
        var conn = new NpgsqlConnection(database.Runtime);
        await conn.OpenAsync();
        var tx = await conn.BeginTransactionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(id);
        Assert.Equal(id, await cmd.ExecuteScalarAsync());
        return new HeldRow(conn, tx);
    }

    private async Task WaitForBlockedAsync(int blockerPid, string fragment, long minimum)
    {
        const string sql = """
            WITH RECURSIVE waits(pid) AS (
                SELECT $1::integer
                UNION
                SELECT activity.pid FROM waits JOIN pg_catalog.pg_stat_activity AS activity
                    ON waits.pid = ANY(pg_catalog.pg_blocking_pids(activity.pid))
                    WHERE activity.datname = current_database()
            )
            SELECT count(*) FROM waits JOIN pg_catalog.pg_stat_activity USING (pid)
            WHERE pid <> $1 AND strpos(query, $2) > 0
            """;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var monitor = new NpgsqlConnection(database.Runtime);
        await monitor.OpenAsync(timeout.Token);
        await using var cmd = new NpgsqlCommand(sql, monitor);
        cmd.Parameters.AddWithValue(blockerPid);
        cmd.Parameters.AddWithValue(fragment);
        while (true)
        {
            if (Convert.ToInt64(await cmd.ExecuteScalarAsync(timeout.Token)) >= minimum) return;
            await Task.Delay(20, timeout.Token);
        }
    }

    private sealed class HeldRow(NpgsqlConnection conn, NpgsqlTransaction tx) : IAsyncDisposable
    {
        public int Pid { get; } = conn.ProcessID;
        public Task ReleaseAsync() => tx.RollbackAsync();
        public async ValueTask DisposeAsync() { await tx.DisposeAsync(); await conn.DisposeAsync(); }
    }
}
