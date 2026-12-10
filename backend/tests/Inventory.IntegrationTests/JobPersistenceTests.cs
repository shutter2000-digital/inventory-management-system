using System.Net;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

public sealed class JobPersistenceTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    [Theory]
    [InlineData("control.operation_receipts", "action <> 'CreateJobDraft' OR committed_at IS NOT NULL")]
    [InlineData("ims.jobs", "false")]
    [InlineData("ims.job_requirements", "false")]
    [InlineData("ims.job_requirement_revisions", "false")]
    [InlineData("ims.job_requirement_revision_lines", "false")]
    [InlineData("control.audit_events", "action <> 'CreateJobDraft'")]
    [InlineData("control.operation_receipts", "action <> 'CreateJobDraft' OR committed_at IS NULL")]
    public async Task CreationRollsBackAtEveryPersistenceStageAndTheOriginalKeyCanRetry(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var material = await CreateItemAsync(staff);
        var draft = NewDraft(new DraftLine(material.Material, "1.125"));
        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_job_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var rejected = await CreateAsync(staff, draft, key);
            await AssertProblemAsync(rejected, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
                SELECT NOT EXISTS (SELECT 1 FROM ims.jobs WHERE external_reference = $1)
                    AND NOT EXISTS (SELECT 1 FROM ims.job_requirements WHERE material_id = $2)
                    AND NOT EXISTS (SELECT 1 FROM ims.job_requirement_revisions WHERE created_by = $3)
                    AND NOT EXISTS (SELECT 1 FROM control.audit_events WHERE actor_id = $3 AND action = 'CreateJobDraft')
                """, draft.JobCardReference, material.Material, staff.Staff.Id));
            await AssertPositionAsync(database, material, opened: false);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_job_failure");
        }

        var committed = await CreateDraftAsync(staff, draft, key);
        await AssertJobEvidenceAsync(database, key, JobId(committed), JobCommands.Create, null);
    }

    [Theory]
    [InlineData("ims.jobs", "version = 0")]
    [InlineData("ims.job_requirement_revision_lines", "revision = 1")]
    [InlineData("control.operation_receipts", "action <> 'SetDraftJobRequirement' OR committed_at IS NULL")]
    public async Task FailedDefinitionChangeKeepsThePreviousSnapshotAndPointer(string table, string condition)
    {
        await using var host = database.CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var originalMaterial = await CreateItemAsync(staff);
        var addedMaterial = await CreateItemAsync(staff);
        var draft = await CreateDraftAsync(staff, NewDraft(new DraftLine(originalMaterial.Material, "2")));
        var id = JobId(draft);
        var key = Guid.NewGuid();
        var edit = new Edit("1.5", "0", null);
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT inject_job_edit_failure CHECK ({condition}) NOT VALID");
        try
        {
            using var rejected = await EditAsync(staff, id, addedMaterial.Material, edit, key);
            await AssertProblemAsync(rejected, HttpStatusCode.InternalServerError, "server.unexpected");
            await AssertNoReceiptAsync(database, key);
            Assert.Equal(draft.GetRawText(), (await GetAsync(staff, $"{Jobs}/{id}")).GetRawText());
            Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
                SELECT (SELECT count(*) FROM ims.job_requirement_revisions WHERE job_id = $1) = 1
                    AND (SELECT count(*) FROM ims.job_requirements WHERE job_id = $1) = 1
                    AND NOT EXISTS (SELECT 1 FROM control.audit_events WHERE target_id = $1::text AND action = 'SetDraftJobRequirement')
                """, id));
            await AssertPositionAsync(database, originalMaterial, opened: false);
            await AssertPositionAsync(database, addedMaterial, opened: false);
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT inject_job_edit_failure");
        }

        using var accepted = await EditAsync(staff, id, addedMaterial.Material, edit, key);
        var result = await RequireJsonAsync(accepted, HttpStatusCode.OK);
        Assert.Equal("2", Snapshot(result).GetProperty("revision").GetString());
        Assert.Equal(Snapshot(draft).GetRawText(), (await GetAsync(staff, Revision(id, 1))).GetRawText());
    }

    [Fact]
    public async Task CatalogueMayArchiveDraftMaterialButKeepsItsHistoricalQuantityDefinition()
    {
        await using var host = database.CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var material = await CreateItemAsync(staff, precision: 2);
        var draft = await CreateDraftAsync(staff, NewDraft(new DraftLine(material.Material, "2.35")));
        var id = JobId(draft);
        var current = await GetAsync(staff, $"{Materials}/{material.Material}");
        using var change = await WriteAsync(staff, HttpMethod.Put, $"{Materials}/{material.Material}", new
        {
            code = current.GetProperty("code").GetString(), name = current.GetProperty("name").GetString(),
            categoryId = current.GetProperty("categoryId").GetGuid(), baseUnitId = material.Unit, quantityPrecision = 1,
            expectedVersion = "0", lowStockThreshold = (string?)null, notes = (string?)null
        });
        await AssertProblemAsync(change, HttpStatusCode.Conflict, "catalogue.historyProtected");

        var unit = await GetAsync(staff, $"{Units}/{material.Unit}");
        using var rename = await WriteAsync(staff, HttpMethod.Put, $"{Units}/{material.Unit}", new
        {
            code = unit.GetProperty("code").GetString(), name = "Synthetic changed unit", symbol = unit.GetProperty("symbol").GetString(),
            precision = unit.GetProperty("precision").GetInt32(), expectedVersion = "0"
        });
        await AssertProblemAsync(rename, HttpStatusCode.Conflict, "catalogue.historyProtected");

        using var archived = await WriteAsync(staff, HttpMethod.Post, $"{Materials}/{material.Material}/archive",
            new { reason = "Synthetic draft material archive", expectedVersion = "0" });
        await RequireJsonAsync(archived, HttpStatusCode.OK);
        var historic = LineFor(await GetAsync(staff, Revision(id, 1)), material.Material);
        Assert.False(historic.GetProperty("material").GetProperty("active").GetBoolean());
        Assert.Equal(material.Unit, historic.GetProperty("material").GetProperty("baseUnitId").GetGuid());
        Assert.Equal("2.35", historic.GetProperty("requiredQuantity").GetString());
        Assert.Equal(Id(LineFor(Snapshot(draft), material.Material)), Id(historic));
        using var invalidEdit = await EditAsync(staff, id, material.Material, new Edit("2.5", "0", "1"));
        await AssertProblemAsync(invalidEdit, HttpStatusCode.Conflict, "job.materialInactive");
        using var invalidCreate = await CreateAsync(staff, NewDraft(new DraftLine(material.Material, "2")));
        await AssertProblemAsync(invalidCreate, HttpStatusCode.Conflict, "job.materialInactive");

        var replacement = await CreateItemAsync(staff);
        using var addition = await EditAsync(staff, id, replacement.Material, new Edit("1.125", "0", null));
        var next = await RequireJsonAsync(addition, HttpStatusCode.OK);
        Assert.Equal(historic.GetRawText(), LineFor(Snapshot(next), material.Material).GetRawText());
        await AssertPositionAsync(database, material, opened: false);
    }

    [Fact]
    public async Task DatabaseSealsSnapshotsAndRuntimeCannotChangeLifecycleOrApproval()
    {
        await using var host = database.CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var material = await CreateItemAsync(staff, precision: 2);
        var draft = await CreateDraftAsync(staff, NewDraft(new DraftLine(material.Material, "1.25")));
        var job = JobId(draft);
        var line = Id(LineFor(Snapshot(draft), material.Material));
        await using var runtime = new NpgsqlConnection(database.Runtime);
        await runtime.OpenAsync();
        // Unbacked lifecycle and approval pointer updates are blocked by hardened triggers (23514) under ims_runtime.
        foreach (var triggerBlocked in new[]
        {
            "UPDATE ims.jobs SET status = 'active' WHERE id = $1",
            "UPDATE ims.jobs SET original_approved_revision = 1 WHERE id = $1",
            "UPDATE ims.jobs SET current_approved_revision = 1 WHERE id = $1"
        })
        {
            await using var command = new NpgsqlCommand(triggerBlocked, runtime);
            command.Parameters.AddWithValue(job);
            Assert.Equal(PostgresErrorCodes.CheckViolation,
                (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync())).SqlState);
        }

        foreach (var sql in new[]
        {
            "UPDATE ims.jobs SET external_reference = 'rewritten' WHERE id = $1",
            "DELETE FROM ims.jobs WHERE id = $1",
            "UPDATE ims.job_requirement_revisions SET approved_by = created_by WHERE job_id = $1",
            "UPDATE ims.job_requirement_revision_lines SET required_quantity = 99 WHERE job_id = $1",
            "DELETE FROM ims.job_requirements WHERE job_id = $1"
        })
        {
            await using var command = new NpgsqlCommand(sql, runtime);
            command.Parameters.AddWithValue(job);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
                (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync())).SqlState);
        }

        await CheckViolationAsync("""
            INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
            VALUES ($1, 1, $2, 3, 1)
            """, job, line);
        await CheckViolationAsync("UPDATE ims.job_requirement_revisions SET reason = 'rewrite' WHERE job_id = $1", job);
        await CheckViolationAsync("UPDATE ims.materials SET allowed_decimal_places = 1 WHERE id = $1", material.Material);
        var alternative = await CreateItemAsync(staff);
        var fk = await Assert.ThrowsAsync<PostgresException>(() =>
            database.ExecuteAsMigratorAsync("UPDATE ims.materials SET base_unit_id = $2 WHERE id = $1", material.Material, alternative.Unit));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, fk.SqlState);
        Assert.Equal(draft.GetRawText(), (await GetAsync(staff, $"{Jobs}/{job}")).GetRawText());
    }

    [Fact]
    public async Task ApprovedFixtureRetainsTheOriginalBomAndRejectsDraftEditsAndCrossJobPointers()
    {
        await using var host = database.CreateHost();
        using var staff = await SignInAsync(host, StaffRoles.FactoryManager);
        var material = await CreateItemAsync(staff);
        var created = await CreateDraftAsync(staff, NewDraft(new DraftLine(material.Material, "1")));
        var job = JobId(created);
        var other = JobId(await CreateDraftAsync(staff, NewDraft()));
        using (var revised = await EditAsync(staff, job, material.Material, new Edit("2", "0", "1")))
            await RequireJsonAsync(revised, HttpStatusCode.OK);

        await CheckViolationAsync("""
            UPDATE ims.jobs SET status = 'active', version = version + 1, original_approved_revision = 1, current_approved_revision = 2
            WHERE id = $1
            """, job);
        var invalidPointer = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync("""
            UPDATE ims.jobs SET current_requirement_revision = 2, version = version + 1 WHERE id = $1
            """, other));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, invalidPointer.SqlState);

        await AppendApprovedFixtureAsync(job, staff.Staff.Id, quantity: 2m);
        await AppendApprovedFixtureAsync(job, staff.Staff.Id, quantity: 3m);
        var current = await GetAsync(staff, $"{Jobs}/{job}");
        Assert.Equal("active", Summary(current).GetProperty("status").GetString());
        Assert.Equal("3", Summary(current).GetProperty("originalApprovedRevision").GetString());
        Assert.Equal("4", Summary(current).GetProperty("currentApprovedRevision").GetString());
        var original = await GetAsync(staff, Revision(job, 3));
        Assert.Equal(staff.Staff.Id, original.GetProperty("approvedBy").GetGuid());
        Assert.Equal(2m, StockReceiptTestSupport.Quantity(LineFor(original, material.Material), "requiredQuantity"));
        await CheckViolationAsync("""
            UPDATE ims.jobs SET original_approved_revision = 4, version = version + 1 WHERE id = $1
            """, job);
        using var edit = await EditAsync(staff, job, material.Material, new Edit("4", "3", "4"));
        await AssertProblemAsync(edit, HttpStatusCode.Conflict, "job.draftRequired");
        using var archive = await WriteAsync(staff, HttpMethod.Post, $"{Materials}/{material.Material}/archive",
            new { reason = "Synthetic archive with active demand", expectedVersion = "0" });
        await AssertProblemAsync(archive, HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        Assert.Equal(original.GetRawText(), (await GetAsync(staff, Revision(job, 3))).GetRawText());
        await AssertPositionAsync(database, material, opened: false);
    }

    private async Task CheckViolationAsync(string sql, params object[] parameters) =>
        Assert.Equal(PostgresErrorCodes.CheckViolation,
            (await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync(sql, parameters))).SqlState);

    private async Task AppendApprovedFixtureAsync(Guid jobId, Guid actor, decimal quantity)
    {
        // Owner-only synthetic state to exercise the schema. No runtime transition or stock effect.
        var receipt = Guid.NewGuid();
        await using var batch = new NpgsqlBatch();
        Add("""
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES (@receipt, @actor, @receipt, 'SyntheticApprovedJobFixture', repeat('0', 64), 1, now())
            """);
        Add("""
            INSERT INTO ims.job_requirement_revisions
                (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at)
                SELECT id, current_requirement_revision + 1, @receipt, @actor, now(), 'Synthetic approval', 1, @actor, now()
                FROM ims.jobs WHERE id = @job
            """);
        Add("""
            INSERT INTO ims.job_requirement_revision_lines (job_id, revision, requirement_id, required_quantity, requirement_version)
                SELECT job.id, job.current_requirement_revision + 1, requirement.id, @quantity, job.current_requirement_revision + 1
                FROM ims.jobs AS job JOIN ims.job_requirements AS requirement ON requirement.job_id = job.id WHERE job.id = @job
            """);
        Add("""
            UPDATE ims.jobs SET status = 'active', version = version + 1, current_requirement_revision = current_requirement_revision + 1,
                original_approved_revision = coalesce(original_approved_revision, current_requirement_revision + 1),
                current_approved_revision = current_requirement_revision + 1, updated_by = @actor, updated_at = now()
                WHERE id = @job
            """);
        Add("""
            INSERT INTO control.audit_events (id, actor_id, operation_receipt_id, scope, action, target_type, target_id, recorded_at)
                VALUES (gen_random_uuid(), @actor, @receipt, 'business', 'SyntheticApprovedJobFixture', 'job', @job::text, now())
            """);
        Add("""
            UPDATE control.operation_receipts SET committed_at = now(), result_metadata =
                jsonb_build_object('status', 200, 'body', '{}'::jsonb, 'targetId', @job::text)
                WHERE id = @receipt
            """);
        await database.ExecuteAsMigratorAsync(batch);

        void Add(string sql)
        {
            var command = new NpgsqlBatchCommand(sql);
            command.Parameters.AddWithValue("job", jobId);
            command.Parameters.AddWithValue("actor", actor);
            command.Parameters.AddWithValue("receipt", receipt);
            command.Parameters.AddWithValue("quantity", quantity);
            batch.BatchCommands.Add(command);
        }
    }
}
