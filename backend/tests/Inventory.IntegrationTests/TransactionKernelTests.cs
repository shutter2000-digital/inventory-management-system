using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;

namespace Inventory.IntegrationTests;

public sealed class TransactionKernelTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string PostPath = "/api/v1/test-stock";
    private const string Recovery = "/api/v1/operations/";
    private const string SyntheticReceipt = "SyntheticPhysicalReceipt";
    private const string SyntheticIssue = "SyntheticPhysicalIssue";
    private const string SyntheticWaste = "SyntheticPhysicalWaste";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task RecoversDurableOutcomeAfterAResponseIsLostAndTheColomboDateRollsOver()
    {
        var clock = new KernelClock(new DateTimeOffset(2026, 12, 4, 18, 29, 58, TimeSpan.Zero));
        var key = Guid.NewGuid();
        var control = new Coordination(LoseResponse: true);
        var gates = new PostingGates((key, control));
        StaffFixture account;
        PhysicalPostingDraft draft;
        Guid material;
        await using (var host = CreateHost(gates, clock))
        {
            using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
            account = staff.Staff;
            var item = await CreatePositionAsync(staff, 0m);
            material = item.Id;
            draft = Receipt(item, 1.25m);
            using var lostResponse = await PostAsync(staff, draft, key);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, lostResponse.StatusCode);
            await AssertCommittedAsync(key, 1);
            await AssertPositionAsync(material, 1.25m, 1);
        }

        clock.Advance(TimeSpan.FromSeconds(5));
        await using var newHost = CreateHost(clock: clock);
        using var other = await SignInAsync(newHost, StaffRoles.FactoryManager);
        using var renewed = await SignInAsync(newHost, StaffRoles.FactoryManager, account);
        using var hidden = await other.Client.GetAsync(Recovery + key);
        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "resource.notFound");
        using var invalid = await renewed.Client.GetAsync(Recovery + "invalid");
        await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        using var anonymous = CreateClient(newHost);
        using var unauthenticated = await anonymous.GetAsync(Recovery + key);
        await AssertProblemAsync(unauthenticated, HttpStatusCode.Unauthorized, "auth.required");

        var recovery = await ReadRecoveryAsync(renewed, key);
        var posting = Assert.Single(recovery.GetProperty("resultReferences").EnumerateArray(),
            reference => reference.GetProperty("type").GetString() == "stock_posting").GetProperty("id").GetGuid();
        Assert.Equal(SyntheticReceipt, recovery.GetProperty("operation").GetString());

        var equivalent = draft with { Lines = [draft.Lines[0] with { QuantityDelta = 1.250m }] };
        using var replay = await PostAsync(renewed, equivalent, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal($"{PostPath}/{posting}", replay.Headers.Location?.OriginalString);
        var committed = await ReadJsonAsync(replay);
        Assert.Equal(posting, committed.GetProperty("postingId").GetGuid());
        Assert.Equal("2026-12-04", committed.GetProperty("effectiveDate").GetString());
        Assert.Equal(committed.GetRawText(), control.OriginalBody);

        using var conflict = await PostAsync(renewed, draft with { Reason = "Different synthetic reason" }, key);
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "operation.keyConflict");
        using var actionConflict = await PostAsync(renewed, Issue(new Item(material, draft.Lines[0].BaseUnitId), 1m), key);
        await AssertProblemAsync(actionConflict, HttpStatusCode.Conflict, "operation.keyConflict");
        using var anotherActor = await PostAsync(other, draft, key);
        Assert.Equal(HttpStatusCode.Created, anotherActor.StatusCode);
        await AssertPositionAsync(material, 2.50m, 2);

        // Keep the receipt owner signed in with a current session, but remove the original stock scope.
        await ChangeStaffAsync(newHost, renewed.Staff, async (users, user) =>
        {
            Assert.True((await users.RemoveFromRoleAsync(user, StaffRoles.FactoryManager)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.OperationalViewer)).Succeeded);
        });
        using var revokedRead = await renewed.Client.GetAsync(Recovery + key);
        await AssertProblemAsync(revokedRead, HttpStatusCode.NotFound, "resource.notFound");
        using var revokedReplay = await PostAsync(renewed, draft, key);
        await AssertProblemAsync(revokedReplay, HttpStatusCode.Forbidden, "auth.forbidden");

        // A current operation grant is insufficient when the actor remains restricted to lookup scope.
        await database.ExecuteAsMigratorAsync("""
            INSERT INTO identity.role_permissions (role_id, permission_key)
            SELECT id, 'stock.receipt.post' FROM identity.roles WHERE code = 'OPERATIONAL_VIEWER'
            """);
        try
        {
            using var scopedRead = await renewed.Client.GetAsync(Recovery + key);
            await AssertProblemAsync(scopedRead, HttpStatusCode.NotFound, "resource.notFound");
            using var scopedReplay = await PostAsync(renewed, draft, key);
            await AssertProblemAsync(scopedReplay, HttpStatusCode.Forbidden, "auth.forbidden");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                DELETE FROM identity.role_permissions
                WHERE permission_key = 'stock.receipt.post'
                    AND role_id = (SELECT id FROM identity.roles WHERE code = 'OPERATIONAL_VIEWER')
                """);
        }
    }

    [Fact]
    public async Task RealPositionContentionRereadsCommittedAvailabilityAndRejectsOverselling()
    {
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var firstControl = new Coordination(HoldAfterLock: true);
        var secondControl = new Coordination();
        await using var host = CreateHost(new PostingGates((firstKey, firstControl), (secondKey, secondControl)));
        using var first = await SignInAsync(host, StaffRoles.FactoryManager);
        using var second = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreatePositionAsync(first, 10m);
        var draft = Issue(item, 6m);

        var winner = PostAsync(first, draft, firstKey);
        Task<HttpResponseMessage>? loser = null;
        try
        {
            await firstControl.Locked.Task.WaitAsync(TimeSpan.FromSeconds(15));
            loser = PostAsync(second, draft, secondKey);
            await AssertBlockedAsync(await firstControl.Pid.Task, await secondControl.Pid.Task.WaitAsync(TimeSpan.FromSeconds(15)));
            using var pending = await first.Client.GetAsync(Recovery + firstKey);
            await AssertProblemAsync(pending, HttpStatusCode.NotFound, "resource.notFound");
        }
        finally
        {
            firstControl.Resume.TrySetResult();
        }

        using var accepted = await winner;
        using var refused = await loser!;
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "stock.insufficientAvailable");
        await AssertPositionAsync(item.Id, 4m, 1);
        await AssertCommittedAsync(firstKey, 1);
        await AssertRolledBackAsync(secondKey);
    }

    [Fact]
    public async Task SameActorConcurrentConflictingRequestCommitsExactlyOnePayload()
    {
        var key = Guid.NewGuid();
        var gate = new Coordination(HoldAfterLock: true);
        await using var host = CreateHost(new PostingGates((key, gate)));
        using var first = await SignInAsync(host, StaffRoles.FactoryManager);
        using var second = await SignInAsync(host, StaffRoles.FactoryManager, first.Staff);
        var item = await CreatePositionAsync(first, 0m);
        var firstDraft = Receipt(item, 1.25m);

        var firstPost = PostAsync(first, firstDraft, key);
        Task<HttpResponseMessage>? conflict = null;
        try
        {
            await gate.Locked.Task.WaitAsync(TimeSpan.FromSeconds(15));
            conflict = PostAsync(second, Receipt(item, 2.50m), key);
            await AssertBlockedAsync(await gate.Pid.Task);
        }
        finally
        {
            gate.Resume.TrySetResult();
        }

        using var accepted = await firstPost;
        using var rejected = await conflict!;
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        await AssertProblemAsync(rejected, HttpStatusCode.Conflict, "operation.keyConflict");
        using var replay = await PostAsync(second, firstDraft, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotentOperationContract.ReplayHeader));
        await AssertCommittedAsync(key, 1);
        await AssertPositionAsync(item.Id, 1.25m, 1);
    }

    [Fact]
    public async Task OppositeMaterialInputOrdersUseTheSameLockOrderAndOneRevisionPerPosting()
    {
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var firstControl = new Coordination(HoldAfterLock: true);
        var secondControl = new Coordination();
        await using var host = CreateHost(new PostingGates((firstKey, firstControl), (secondKey, secondControl)));
        using var first = await SignInAsync(host, StaffRoles.FactoryManager);
        using var second = await SignInAsync(host, StaffRoles.ManagementApprover);
        var a = await CreatePositionAsync(first, 0m);
        var b = await CreatePositionAsync(first, 0m);
        var draft = Receipt(a, 1m) with { Lines = [ReceiptLine(a, 1m), ReceiptLine(b, 2m), ReceiptLine(a, 0.25m)] };

        var firstPosting = PostAsync(first, draft, firstKey);
        Task<HttpResponseMessage>? secondPosting = null;
        try
        {
            await firstControl.Locked.Task.WaitAsync(TimeSpan.FromSeconds(15));
            secondPosting = PostAsync(second, draft with { Lines = [ReceiptLine(b, 2m), ReceiptLine(a, 1.25m)] }, secondKey);
            await AssertBlockedAsync(await firstControl.Pid.Task, await secondControl.Pid.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        }
        finally
        {
            firstControl.Resume.TrySetResult();
        }

        using var firstAccepted = await firstPosting;
        using var secondAccepted = await secondPosting!;
        Assert.Equal(HttpStatusCode.Created, firstAccepted.StatusCode);
        Assert.Equal(HttpStatusCode.Created, secondAccepted.StatusCode);
        Assert.Equal(1, firstControl.Attempts);
        Assert.Equal(1, secondControl.Attempts);
        await AssertCommittedAsync(firstKey, 3);
        await AssertCommittedAsync(secondKey, 2);
        await AssertPositionAsync(a.Id, 2.50m, 2);
        await AssertPositionAsync(b.Id, 4m, 2);
    }

    [Fact]
    public async Task CatalogueArchiveWaitsForAnInFlightPostingAndRechecksStock()
    {
        var key = Guid.NewGuid();
        var gate = new Coordination(HoldAfterLock: true);
        await using var host = CreateHost(new PostingGates((key, gate)));
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        using var catalogue = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreatePositionAsync(staff, 0m);
        var posting = PostAsync(staff, Receipt(item, 1m), key);
        Task<HttpResponseMessage>? archive = null;
        try
        {
            await gate.Locked.Task.WaitAsync(TimeSpan.FromSeconds(15));
            archive = WriteAsync(catalogue, HttpMethod.Post, $"/api/v1/materials/{item.Id}/archive",
                new { reason = "Synthetic simultaneous archive", expectedVersion = "0" });
            await AssertBlockedAsync(await gate.Pid.Task);
        }
        finally
        {
            gate.Resume.TrySetResult();
        }

        using var posted = await posting;
        using var refused = await archive!;
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        await AssertPositionAsync(item.Id, 1m, 1);
    }

    [Fact]
    public async Task AdmittedRequestIsRevalidatedBeforeClaimsAndLocks()
    {
        var key = Guid.NewGuid();
        var gate = new Coordination(HoldBeforeAdmission: true);
        await using var host = CreateHost(new PostingGates((key, gate)));
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await CreatePositionAsync(staff, 0m);
        var post = PostAsync(staff, Receipt(item, 1m), key);
        try
        {
            await gate.Admitted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await ChangeStaffAsync(host, staff.Staff, async (users, user) =>
            {
                user.IsActive = false;
                Assert.True((await users.UpdateAsync(user)).Succeeded);
            });
        }
        finally
        {
            gate.Resume.TrySetResult();
        }

        using var rejected = await post;
        await AssertProblemAsync(rejected, HttpStatusCode.Unauthorized, "auth.required");
        Assert.False(gate.Pid.Task.IsCompleted);
        await AssertRolledBackAsync(key);
        await AssertPositionAsync(item.Id, 0m, 0);
    }

    [Fact]
    public async Task ValidatesAllLinesBeforePersistingAndFailsClosedOnPendingOpeningAndFutureJobs()
    {
        await using var host = CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var initialized = await CreatePositionAsync(staff, 10m);
        var pending = await CreatePositionAsync(staff, null);
        var issue = Issue(initialized, 6m);
        var receipt = Receipt(initialized, 1m);
        var cases = new[]
        {
            (issue with { Lines = [issue.Lines[0], issue.Lines[0]] }, HttpStatusCode.Conflict, "stock.insufficientAvailable"),
            (receipt with { Lines = [ReceiptLine(initialized, 1m), ReceiptLine(pending, 2m)] }, HttpStatusCode.Conflict, "stock.openingRequired"),
            (receipt with { Lines = [ReceiptLine(initialized, 1.0001m)] }, HttpStatusCode.UnprocessableEntity, "quantity.precision"),
            (receipt with { Lines = [new(initialized.Id, Guid.NewGuid(), 1m)] }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (receipt with { Lines = [ReceiptLine(initialized, -1m)] }, HttpStatusCode.UnprocessableEntity, "validation.failed"),
            (receipt with { Kind = (PhysicalPostingKind)99 }, HttpStatusCode.Conflict, "stock.workflowUnavailable")
        };
        foreach (var (draft, status, code) in cases)
        {
            var key = Guid.NewGuid();
            using var declined = await PostAsync(staff, draft, key);
            await AssertProblemAsync(declined, status, code);
            await AssertRolledBackAsync(key);
        }

        var job = await JobDraftTestSupport.CreateDraftAsync(staff, JobDraftTestSupport.NewDraft());
        var jobKey = Guid.NewGuid();
        using var unsupported = await PostAsync(staff, receipt, jobKey, [JobDraftTestSupport.JobId(job)]);
        await AssertProblemAsync(unsupported, HttpStatusCode.Conflict, "stock.workflowUnavailable");
        await AssertRolledBackAsync(jobKey);
        var missingKey = Guid.NewGuid();
        using var missing = await PostAsync(staff, receipt, missingKey, [Guid.NewGuid()]);
        await AssertProblemAsync(missing, HttpStatusCode.NotFound, "resource.notFound");
        await AssertRolledBackAsync(missingKey);
        await AssertPositionAsync(initialized.Id, 10m, 0);
        await AssertPositionAsync(pending.Id, 0m, 0);
    }

    [Theory]
    [InlineData("ims.stock_movements", "false")]
    [InlineData("control.audit_events", "scope = 'security'")]
    [InlineData("control.operation_receipts", "committed_at IS NULL")]
    public async Task FailureAtEachPersistenceStageRollsBackEverythingAndAllowsSameKey(string table, string constraint)
    {
        await using var host = CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await CreatePositionAsync(staff, 0m);
        var key = Guid.NewGuid();
        var draft = Receipt(item, 1.25m);
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT test_kernel_failure CHECK ({constraint}) NOT VALID");
        try
        {
            using var failed = await PostAsync(staff, draft, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            await AssertRolledBackAsync(key);
            await AssertPositionAsync(item.Id, 0m, 0);
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT count(*) FROM ims.stock_movements WHERE material_id = $1", item.Id));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT test_kernel_failure");
        }

        using var accepted = await PostAsync(staff, draft, key);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        await AssertCommittedAsync(key, 1);
        await AssertPositionAsync(item.Id, 1.25m, 1);
    }

    [Theory]
    [InlineData("40001", 1, 2)]
    [InlineData("40P01", 5, 3)]
    public async Task RetriesBoundedWholeTransactionsForActualPostgreSqlContentionStates(string sqlState, int failures, int attempts)
    {
        await using var host = CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await CreatePositionAsync(staff, 0m);
        await database.ExecuteAsMigratorAsync($"""
            CREATE SEQUENCE ims.test_kernel_attempt;
            GRANT USAGE ON SEQUENCE ims.test_kernel_attempt TO ims_runtime;
            CREATE FUNCTION ims.test_kernel_retry() RETURNS trigger LANGUAGE plpgsql AS $test_retry$
            BEGIN
                IF nextval('ims.test_kernel_attempt') <= {failures} THEN
                    RAISE EXCEPTION 'Synthetic transient database failure' USING ERRCODE = '{sqlState}';
                END IF;
                RETURN NEW;
            END;
            $test_retry$;
            CREATE TRIGGER test_kernel_retry BEFORE INSERT ON ims.stock_movements
                FOR EACH ROW EXECUTE FUNCTION ims.test_kernel_retry();
            """);
        var key = Guid.NewGuid();
        try
        {
            using var result = await PostAsync(staff, Receipt(item, 1m), key);
            Assert.Equal((long)attempts, await database.ReadScalarAsMigratorAsync<long>(
                "SELECT last_value FROM ims.test_kernel_attempt WHERE $1 <> '00000000-0000-0000-0000-000000000000'::uuid", key));
            if (failures < attempts)
            {
                Assert.Equal(HttpStatusCode.Created, result.StatusCode);
                await AssertCommittedAsync(key, 1);
                await AssertPositionAsync(item.Id, 1m, 1);
            }
            else
            {
                await AssertProblemAsync(result, HttpStatusCode.ServiceUnavailable, ApiErrorCodes.Unavailable);
                await AssertRolledBackAsync(key);
                await AssertPositionAsync(item.Id, 0m, 0);
            }
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("""
                DROP TRIGGER test_kernel_retry ON ims.stock_movements;
                DROP FUNCTION ims.test_kernel_retry();
                DROP SEQUENCE ims.test_kernel_attempt;
                """);
        }
    }

    [Fact]
    public async Task AChangedResourceSetRestartsBeforeCommittingStock()
    {
        var key = Guid.NewGuid();
        var gate = new Coordination(RecomputeFirstAttempt: true);
        await using var host = CreateHost(new PostingGates((key, gate)));
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await CreatePositionAsync(staff, 0m);
        var stale = await CreatePositionAsync(staff, 0m);
        gate.StaleMaterialId = stale.Id;
        using var response = await PostAsync(staff, Receipt(item, 1m), key);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(2, gate.Attempts);
        await AssertCommittedAsync(key, 1);
        await AssertPositionAsync(item.Id, 1m, 1);
        await AssertPositionAsync(stale.Id, 0m, 0);
    }

    [Fact]
    public async Task RequestCancellationAfterStagingReleasesLocksAndAllowsSameKeyRetry()
    {
        var key = Guid.NewGuid();
        var gate = new Coordination(CancelBeforeCommit: true);
        await using var host = CreateHost(new PostingGates((key, gate)));
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await CreatePositionAsync(staff, 0m);
        var draft = Receipt(item, 1m);
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var post = WriteAsync(staff, HttpMethod.Post, PostPath, new TestPosting(draft, []), key, cancellationToken: request.Token);
        await gate.Staged.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await request.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await post);
        await gate.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await AssertRolledBackAsync(key);
        await AssertPositionAsync(item.Id, 0m, 0);
        using var retry = await PostAsync(staff, draft, key);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(2, gate.Attempts);
        await AssertCommittedAsync(key, 1);
    }

    [Fact]
    public async Task DatabaseRejectsUnpairedPositionsAppendedHistoryAndDuplicateReceipts()
    {
        await using var host = CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await CreatePositionAsync(staff, 0m);
        var key = Guid.NewGuid();
        using var posted = await PostAsync(staff, Receipt(item, 1m), key);
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        var posting = (await ReadJsonAsync(posted)).GetProperty("postingId").GetGuid();

        await using var runtime = new NpgsqlConnection(database.Runtime);
        await runtime.OpenAsync();
        await AssertDatabaseFailureAsync(runtime, item.Id, PostgresErrorCodes.CheckViolation,
            "UPDATE ims.stock_positions SET on_hand = 2, physical_version = 2, version = 2 WHERE material_id = $1");
        await AssertDatabaseFailureAsync(runtime, item.Id, PostgresErrorCodes.CheckViolation,
            "UPDATE ims.stock_positions SET on_hand = -1 WHERE material_id = $1");
        await AssertDatabaseFailureAsync(runtime, posting, PostgresErrorCodes.CheckViolation, """
            INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, kind, quantity_delta, position_physical_version)
            SELECT gen_random_uuid(), posting_id, 2, material_id, base_unit_id, kind, 1, position_physical_version
            FROM ims.stock_movements WHERE posting_id = $1
            """);
        await AssertDatabaseFailureAsync(runtime, key, PostgresErrorCodes.UniqueViolation, """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            SELECT gen_random_uuid(), actor_id, client_operation_id, action, payload_hash, hash_version, now()
            FROM control.operation_receipts WHERE client_operation_id = $1
            """);

        var pending = Guid.NewGuid();
        await using (var transaction = await runtime.BeginTransactionAsync())
        {
            await using var claim = new NpgsqlCommand("""
                INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES ($1, $2, $1, 'SyntheticPhysicalReceipt', repeat('f', 64), 1, now())
                """, runtime, transaction);
            claim.Parameters.AddWithValue(pending);
            claim.Parameters.AddWithValue(staff.Staff.Id);
            await claim.ExecuteNonQueryAsync();
            await using var header = new NpgsqlCommand("""
                INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at, delivery_reference, reason)
                SELECT id, id, actor_id, 'receipt', (created_at AT TIME ZONE 'Asia/Colombo')::date, created_at,
                    'Synthetic kernel delivery', 'Synthetic exception'
                FROM control.operation_receipts WHERE id = $1
                """, runtime, transaction);
            header.Parameters.AddWithValue(pending);
            await header.ExecuteNonQueryAsync();
            await using var movement = new NpgsqlCommand("""
                INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, kind, quantity_delta, position_physical_version)
                VALUES ($1, $1, 1, $2, $3, 'receipt', 1, 2)
                """, runtime, transaction);
            movement.Parameters.AddWithValue(pending);
            movement.Parameters.AddWithValue(item.Id);
            movement.Parameters.AddWithValue(Guid.NewGuid());
            var rejected = await Assert.ThrowsAsync<PostgresException>(() => movement.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, rejected.SqlState);
            Assert.Equal("fk_stock_movements_material_unit", rejected.ConstraintName);
        }

        await AssertRolledBackAsync(pending);
        await AssertPositionAsync(item.Id, 1m, 1);
        await AssertCommittedAsync(key, 1);
    }

    private static async Task AssertDatabaseFailureAsync(NpgsqlConnection connection, Guid id, string sqlState, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(id);
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(sqlState, error.SqlState);
    }

    [Fact]
    public async Task ActualZeroOpeningEnablesOrdinaryPostingWithoutMiscountingPhysicalHistory()
    {
        await using var host = CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreatePositionAsync(preparer, null);
        var key = Guid.NewGuid();
        var draft = Receipt(item, 1.25m);
        using var blocked = await PostAsync(preparer, draft, key);
        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "stock.openingRequired");

        var line = OpeningTestSupport.OpeningLine(new OpeningTestSupport.Item(item.Id, item.Unit), "0");
        var batch = await OpeningTestSupport.CreateDraftAsync(preparer, OpeningTestSupport.OpeningDraft(line));
        var batchId = Id(batch);
        await OpeningTestSupport.SubmitAsync(preparer, batchId);
        using var approval = await OpeningTestSupport.ApproveAsync(approver, batchId);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        await OpeningTestSupport.AssertEvidenceAsync(database, batchId, 1, 0, 0);
        using var posted = await PostAsync(preparer, draft, key);
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        await OpeningTestSupport.AssertPositionAsync(database, new OpeningTestSupport.Item(item.Id, item.Unit),
            1.25m, opened: true, physical: 1, version: 2);
        await AssertCommittedAsync(key, 1);
    }

    [Fact]
    public async Task MovementHistoryKeepsArchivedMaterialAndTheHistoricalUnit()
    {
        await using var host = CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var material = await OpeningTestSupport.CreateItemAsync(manager);
        await StockReceiptTestSupport.EstablishAsync(manager, approver, OpeningTestSupport.OpeningLine(material, "0"));
        var receipt = await StockReceiptTestSupport.PostResultAsync(manager, StockReceiptTestSupport.Delivery(material, "1.25"));
        var movement = Assert.Single(receipt.GetProperty("movementIds").EnumerateArray()).GetGuid();
        using var issued = await PostAsync(approver, Issue(new Item(material.Material, material.Unit), 1.25m), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        await WriteJsonAsync(manager, HttpMethod.Post, $"/api/v1/materials/{material.Material}/archive",
            new { reason = "Synthetic retired material", expectedVersion = "0" }, HttpStatusCode.OK);

        var history = await GetAsync(approver, $"{StockReceiptTestSupport.Movements}/{movement}");
        Assert.Equal(material.Material, history.GetProperty("materialId").GetGuid());
        Assert.Equal(material.Unit, history.GetProperty("baseUnitId").GetGuid());
        Assert.Equal(1.25m, StockReceiptTestSupport.Quantity(history, "quantityDelta"));
        var page = await GetAsync(approver, $"{StockReceiptTestSupport.Movements}?materialId={material.Material}");
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
    }

    private InventoryTestHost CreateHost(PostingGates? gates = null, TimeProvider? clock = null)
    {
        gates ??= new PostingGates();
        return database.CreateHost(clock, mapTestEndpoints: endpoints => endpoints.MapPost(PostPath, PostStockAsync)
            .RequireAnyPermission(PermissionKeys.StockReceiptPost, PermissionKeys.StockIssuePost, PermissionKeys.StockWastePost),
            configureServices: services =>
            {
                services.AddSingleton(gates);
                services.AddSingleton(new BusinessAction(SyntheticReceipt, PermissionKeys.StockReceiptPost, "stock_posting",
                    BusinessResponseScope.StandardMaterial));
                services.AddSingleton(new BusinessAction(SyntheticIssue, PermissionKeys.StockIssuePost, "stock_posting",
                    BusinessResponseScope.StandardMaterial));
                services.AddSingleton(new BusinessAction(SyntheticWaste, PermissionKeys.StockWastePost, "stock_posting",
                    BusinessResponseScope.StandardMaterial));
            });
    }

    private static async Task<IResult> PostStockAsync(HttpContext http, TestPosting request, IBusinessOperations operations,
        IStockWriter stock, InventoryDbContext db, PostingGates gates, CancellationToken ct)
    {
        var header = http.Request.Headers[IdempotentOperationContract.KeyHeader];
        if (header.Count != 1 || !Guid.TryParseExact(header[0], "D", out var key) || key == Guid.Empty)
        {
            return ApiProblems.Create(400, ApiErrorCodes.InvalidOperationKey, "Supply a synthetic operation key.");
        }

        var gate = gates.Values.GetValueOrDefault(key);
        gate?.Admitted.TrySetResult();
        if (gate is { HoldBeforeAdmission: true })
        {
            await gate.Resume.Task.WaitAsync(ct);
        }
        var draft = request.Draft;
        var action = draft.Kind switch
        {
            PhysicalPostingKind.Issue => SyntheticIssue,
            PhysicalPostingKind.InStockWaste => SyntheticWaste,
            _ => SyntheticReceipt
        };
        var result = await operations.ExecuteAsync(new BusinessOperation(key, action), request, async (transaction, token) =>
        {
            var attempt = gate?.BeginAttempt((NpgsqlConnection)db.Database.GetDbConnection());
            var materials = draft.Lines.Select(line => line.MaterialId);
            if (attempt == 1 && gate is { RecomputeFirstAttempt: true })
            {
                materials = materials.Append(gate.StaleMaterialId);
            }
            var locked = await stock.LockAsync(new StockLockPlan(materials, request.JobIds), token);
            if (locked.Failure is { } denied)
            {
                return BusinessResult<StagedPosting>.Reject(denied);
            }

            gate?.Locked.TrySetResult();
            if (gate is { HoldAfterLock: true })
            {
                await gate.Resume.Task.WaitAsync(token);
            }
            var staged = stock.StagePhysical(transaction, draft);
            if (staged.RecomputeResources) return BusinessResult<StagedPosting>.ResourcesChanged();
            if (staged.Failure is { } failure) return BusinessResult<StagedPosting>.Reject(failure);
            if (attempt == 1 && gate is { CancelBeforeCommit: true })
            {
                gate.Staged.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                catch (OperationCanceledException)
                {
                    gate.Canceled.TrySetResult();
                    throw;
                }
            }
            var posting = staged.Posting!;
            var audit = new BusinessAudit("stock_posting", posting.PostingId,
                posting.Positions.Select(position => position.Before), posting.Positions.Select(position => position.After),
                draft.Reason, posting.MovementIds.Select(id => new OperationReference("stock_movement", id)).ToArray());
            return BusinessResult<StagedPosting>.Change(posting, audit, $"{PostPath}/{posting.PostingId}");
        }, ct);

        if (result.Failure is { } error)
        {
            return ApiProblems.Create(error.Status, error.Code, error.Title);
        }
        var outcome = result.Outcome!;
        if (gate is { LoseResponse: true } && !result.Replayed)
        {
            gate.OriginalBody = JsonSerializer.Serialize(outcome.Body, Json);
            return ApiProblems.Create(503, ApiErrorCodes.Unavailable, "Synthetic response interruption after commit.");
        }
        if (result.Replayed) http.Response.Headers[IdempotentOperationContract.ReplayHeader] = "true";
        return Results.Created(outcome.Location!, outcome.Body);
    }

    private async Task<Item> CreatePositionAsync(SignedIn staff, decimal? onHand)
    {
        var setup = await CreateOptionsAsync(staff, 3);
        var row = await CreateMaterialAsync(staff, new MaterialWrite($"{setup.Prefix}-stock", "Synthetic Stock",
            setup.Category, setup.Unit, 3));
        var id = Id(row);
        if (onHand is decimal initial)
        {
            await database.SetSyntheticPositionAsync(id, initial);
        }
        return new Item(id, setup.Unit);
    }

    private async Task AssertBlockedAsync(int blocker, int? blocked = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync(timeout.Token);
        await using var query = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_stat_activity
                WHERE datname = current_database() AND ($2::integer IS NULL OR pid = $2)
                AND $1 = ANY(pg_catalog.pg_blocking_pids(pid)))
            """, connection);
        query.Parameters.AddWithValue(blocker);
        query.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer, Value = blocked is int pid ? pid : DBNull.Value });
        while (!(bool)(await query.ExecuteScalarAsync(timeout.Token))!)
        {
            await Task.Delay(25, timeout.Token);
        }
    }

    private async Task AssertPositionAsync(Guid materialId, decimal onHand, long physicalVersion)
    {
        var value = await database.ReadScalarAsMigratorAsync<string>("""
            SELECT jsonb_build_object('onHand',on_hand,'reserved',reserved,'physicalVersion',physical_version,'version',version)::text
            FROM ims.stock_positions WHERE material_id = $1
            """, materialId);
        using var parsed = JsonDocument.Parse(value);
        var json = parsed.RootElement;
        Assert.Equal(onHand, json.GetProperty("onHand").GetDecimal());
        Assert.Equal(0m, json.GetProperty("reserved").GetDecimal());
        Assert.Equal(physicalVersion, json.GetProperty("physicalVersion").GetInt64());
        Assert.Equal(physicalVersion, json.GetProperty("version").GetInt64());
    }

    private async Task AssertCommittedAsync(Guid key, long lineCount)
    {
        Assert.Equal(lineCount, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM ims.stock_movements AS line
            JOIN ims.stock_postings AS posting ON posting.id = line.posting_id
            JOIN control.operation_receipts AS receipt ON receipt.id = posting.operation_receipt_id
            JOIN control.audit_events AS event ON event.operation_receipt_id = receipt.id
            WHERE receipt.client_operation_id = $1 AND receipt.committed_at IS NOT NULL
                AND receipt.actor_id = posting.actor_id AND receipt.actor_id = event.actor_id AND event.scope = 'business'
            """, key));
    }

    private async Task AssertRolledBackAsync(Guid key)
    {
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM control.operation_receipts WHERE client_operation_id = $1", key));
    }

    private static async Task<JsonElement> ReadRecoveryAsync(SignedIn actor, Guid key)
    {
        using var response = await actor.Client.GetAsync(Recovery + key);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var value = await ReadJsonAsync(response);
        Assert.Equal(key, value.GetProperty("operationId").GetGuid());
        Assert.Equal("committed", value.GetProperty("status").GetString());
        Assert.Equal(new[] { "committedAt", "operation", "operationId", "resultReferences", "status" },
            value.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        return value;
    }

    private static Task<HttpResponseMessage> PostAsync(SignedIn actor, PhysicalPostingDraft draft, Guid key, Guid[]? jobs = null) =>
        WriteAsync(actor, HttpMethod.Post, PostPath, new TestPosting(draft, jobs ?? []), key);

    private static PhysicalPostingDraft Receipt(Item item, decimal quantity) =>
        new(PhysicalPostingKind.Receipt, [ReceiptLine(item, quantity)], DeliveryReference: "Synthetic kernel delivery",
            Reason: "Synthetic receipt exception");

    private static PhysicalPostingDraft Issue(Item item, decimal quantity) =>
        new(PhysicalPostingKind.Issue, [new PhysicalLine(item.Id, item.Unit, -quantity, "Synthetic non-job purpose")]);

    private static PhysicalLine ReceiptLine(Item item, decimal quantity) => new(item.Id, item.Unit, quantity);

    private sealed record TestPosting(PhysicalPostingDraft Draft, Guid[] JobIds);
    private sealed record Item(Guid Id, Guid Unit);

    private sealed class PostingGates(params (Guid Key, Coordination Gate)[] gates)
    {
        public ConcurrentDictionary<Guid, Coordination> Values { get; } = new(gates
            .Select(gate => KeyValuePair.Create(gate.Key, gate.Gate)));
    }

    private sealed class Coordination(bool HoldAfterLock = false, bool LoseResponse = false, bool HoldBeforeAdmission = false,
        bool RecomputeFirstAttempt = false, bool CancelBeforeCommit = false)
    {
        private int attempts;
        public TaskCompletionSource<int> Pid { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Admitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Locked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Staged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HoldAfterLock { get; } = HoldAfterLock;
        public bool LoseResponse { get; } = LoseResponse;
        public bool HoldBeforeAdmission { get; } = HoldBeforeAdmission;
        public bool RecomputeFirstAttempt { get; } = RecomputeFirstAttempt;
        public bool CancelBeforeCommit { get; } = CancelBeforeCommit;
        public string? OriginalBody { get; set; }
        public Guid StaleMaterialId { get; set; }
        public int Attempts => Volatile.Read(ref attempts);

        public int BeginAttempt(NpgsqlConnection connection)
        {
            Pid.TrySetResult(connection.ProcessID);
            return Interlocked.Increment(ref attempts);
        }
    }

    private sealed class KernelClock(DateTimeOffset instant) : TimeProvider
    {
        private long ticks = instant.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
}
