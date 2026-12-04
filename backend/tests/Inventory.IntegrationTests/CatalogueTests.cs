using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Microsoft.Net.Http.Headers;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;

namespace Inventory.IntegrationTests;

public sealed class CatalogueTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Materials = "/api/v1/materials";
    private const string Categories = "/api/v1/categories";
    private const string Units = "/api/v1/units";

    [Fact]
    public async Task CreatesOnePendingPositionWithExactQuantitiesAndSupportsStablePagination()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var setup = await CreateOptionsAsync(manager, 6);
        var maximum = "999999999999.999999";
        var first = await CreateMaterialAsync(manager, new MaterialWrite($"  {setup.Prefix}-a  ", $"{setup.Prefix} 10% Panel",
            setup.Category, setup.Unit, 6, maximum, " Synthetic notes "));
        var second = await CreateMaterialAsync(manager, new MaterialWrite($"{setup.Prefix}-b", $"{setup.Prefix} 10% Panel",
            setup.Category, setup.Unit, 6, null));
        var third = await CreateMaterialAsync(manager, new MaterialWrite($"{setup.Prefix}-c", $"{setup.Prefix} 10x Panel",
            setup.Category, setup.Unit, 6, "0"));

        Assert.Equal($"{setup.Prefix}-a", first.GetProperty("code").GetString());
        Assert.Equal("0", first.GetProperty("version").GetString());
        Assert.False(first.GetProperty("openingEstablished").GetBoolean());
        Assert.Equal(maximum, first.GetProperty("lowStockThreshold").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("lowStockThreshold").ValueKind);
        Assert.Equal("0", third.GetProperty("lowStockThreshold").GetString());
        Assert.Equal("Synthetic notes", first.GetProperty("notes").GetString());
        Assert.Equal((short)6, first.GetProperty("unit").GetProperty("precision").GetInt16());
        var id = Id(first);
        var detail = await GetAsync(manager, $"{Materials}/{id}");
        Assert.Equal(maximum, detail.GetProperty("lowStockThreshold").GetString());
        Assert.Equal(999999999999.999999m, await database.ReadScalarAsMigratorAsync<decimal>(
            "SELECT low_stock_threshold FROM ims.materials WHERE id = $1", id));
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT count(*) = 1 AND bool_and(on_hand = 0 AND reserved = 0 AND on_hand - reserved = 0
                AND NOT opening_established AND physical_version = 0 AND version = 0)
                AND to_regclass('ims.stock_movements') IS NULL
            FROM ims.stock_positions WHERE material_id = $1
            """, id));
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM control.audit_events AS event
            JOIN control.operation_receipts AS receipt ON receipt.id = event.operation_receipt_id
            WHERE event.target_id = $1::uuid::text AND event.scope = 'business' AND event.action = 'CreateMaterial'
                AND event.actor_id = receipt.actor_id AND event.before_data IS NULL
                AND event.after_data->>'openingEstablished' = 'false' AND receipt.committed_at IS NOT NULL
            """, id));

        var url = $"{Materials}?categoryId={setup.Category}&active=true&openingStatus=pending&search=10%25&sort=code&direction=desc&pageSize=1";
        var pageOne = await GetAsync(manager, url);
        var pageTwo = await GetAsync(manager, url + "&page=2");
        Assert.Equal(2, pageOne.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, pageTwo.GetProperty("page").GetInt32());
        Assert.Equal(Id(second), Id(Assert.Single(Items(pageOne))));
        Assert.Equal(id, Id(Assert.Single(Items(pageTwo))));
        var byName = await GetAsync(manager, $"{Materials}?categoryId={setup.Category}&search=10%25&sort=name");
        Assert.Equal(new[] { id, Id(second) }.Order(), Items(byName).Select(Id));
        Assert.Empty(Items(await GetAsync(manager, $"{Materials}?categoryId={setup.Category}&openingStatus=established")));
        Assert.Empty(Items(await GetAsync(manager, $"{Materials}?categoryId={setup.Category}&active=false")));
        Assert.Empty(Items(await GetAsync(manager, $"{Materials}?categoryId={Guid.NewGuid()}")));
        using var oversized = await manager.Client.GetAsync(Materials + "?pageSize=101");
        await AssertProblemAsync(oversized, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
    }

    [Fact]
    public async Task RejectsNormalizedDuplicatesIncludingArchivedCodesAndConcurrentCreates()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var setup = await CreateOptionsAsync(manager, 2);
        var firstBody = new MaterialWrite($"{setup.Prefix}-e\u0301", "Synthetic Panel", setup.Category, setup.Unit, 2);
        var first = await CreateMaterialAsync(manager, firstBody);
        Assert.EndsWith("-é", first.GetProperty("code").GetString());
        var duplicate = firstBody with { Code = $" {setup.Prefix.ToUpperInvariant()}-É " };
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, duplicate, HttpStatusCode.Conflict, "catalogue.duplicateCode");
        await ArchiveAsync(manager, Materials, Id(first), "0");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, duplicate, HttpStatusCode.Conflict, "catalogue.duplicateCode");
        var differentCode = firstBody with { Code = $"{setup.Prefix}-race" };
        var results = await Task.WhenAll(
            WriteAsync(manager, HttpMethod.Post, Materials, differentCode),
            WriteAsync(approver, HttpMethod.Post, Materials, differentCode));
        using var created = Assert.Single(results, result => result.StatusCode == HttpStatusCode.Created);
        using var failed = Assert.Single(results, result => result.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(failed, HttpStatusCode.Conflict, "catalogue.duplicateCode");
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>("""
            SELECT count(*) FROM control.audit_events WHERE scope = 'business' AND target_id = $1::uuid::text
            """, Id(await ReadJsonAsync(created))));

        await AssertWriteProblemAsync(manager, HttpMethod.Post, Categories, new { code = $" {setup.Prefix}-CAT ", name = "Other test" },
            HttpStatusCode.Conflict, "catalogue.duplicateCode");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Categories, new { code = $"{setup.Prefix}-other", name = $" {setup.Prefix}-category " },
            HttpStatusCode.Conflict, "catalogue.duplicateCode");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Units,
            new { code = $"{setup.Prefix}-other", name = "Other test", symbol = setup.Prefix.ToUpperInvariant(), precision = 1 },
            HttpStatusCode.Conflict, "catalogue.duplicateCode");
    }

    [Fact]
    public async Task RejectsUnsupportedQuantitiesAndMissingOrInactiveOptions()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var whole = await CreateOptionsAsync(manager, 0);
        var fractional = await CreateOptionsAsync(manager, 2);
        var input = new MaterialWrite($"{whole.Prefix}-threshold", "Synthetic Quantity", whole.Category, whole.Unit, 0);

        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { LowStockThreshold = "1.5" },
            HttpStatusCode.UnprocessableEntity, "quantity.precision");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { LowStockThreshold = "1.0" },
            HttpStatusCode.UnprocessableEntity, "quantity.precision");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { QuantityPrecision = 1 },
            HttpStatusCode.UnprocessableEntity, "quantity.precision");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { LowStockThreshold = "-1" },
            HttpStatusCode.UnprocessableEntity, "quantity.invalid");
        foreach (var threshold in new[] { "1.0000001", "1000000000000", "Infinity", "NaN", "1e3" })
        {
            await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { LowStockThreshold = threshold },
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        }
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { CategoryId = Guid.NewGuid() },
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { BaseUnitId = Guid.NewGuid() },
            HttpStatusCode.UnprocessableEntity, "validation.failed");

        await ArchiveAsync(manager, Categories, whole.Category, "0");
        await ArchiveAsync(manager, Units, whole.Unit, "0");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { CategoryId = fractional.Category },
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { BaseUnitId = fractional.Unit },
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        var valid = await CreateMaterialAsync(manager,
            input with { CategoryId = fractional.Category, BaseUnitId = fractional.Unit, QuantityPrecision = 2, LowStockThreshold = "0.01" });
        Assert.Equal("0.01", valid.GetProperty("lowStockThreshold").GetString());
    }

    [Fact]
    public async Task CoordinatesRevisionsAndHistoryBeforeArchivingAndPreservesReferences()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var setup = await CreateOptionsAsync(manager, 4);
        var next = await CreateOptionsAsync(manager, 5);
        var material = new MaterialWrite($"{setup.Prefix}-revision", "Synthetic Revision", setup.Category, setup.Unit, 2);
        var created = await CreateMaterialAsync(manager, material);
        var id = Id(created);
        var categoryUrl = $"{Categories}/{setup.Category}";
        var unitUrl = $"{Units}/{next.Unit}";
        var category = await WriteJsonAsync(manager, HttpMethod.Put, categoryUrl,
            new { code = $"{setup.Prefix}-cat", name = $"{setup.Prefix}-renamed", expectedVersion = "0" }, HttpStatusCode.OK);
        Assert.Equal("1", category.GetProperty("version").GetString());
        var unit = await WriteJsonAsync(manager, HttpMethod.Put, unitUrl,
            new { code = $"{next.Prefix}-unit", name = "Synthetic revised unit", symbol = next.Prefix, precision = 4, expectedVersion = "0" },
            HttpStatusCode.OK);
        Assert.Equal("1", unit.GetProperty("version").GetString());
        var change = material with { BaseUnitId = next.Unit, QuantityPrecision = 4, ExpectedVersion = "0" };
        var responses = await Task.WhenAll(
            WriteAsync(manager, HttpMethod.Put, $"{Materials}/{id}", change with { Name = "Synthetic Concurrent A" }),
            WriteAsync(approver, HttpMethod.Put, $"{Materials}/{id}", change with { Name = "Synthetic Concurrent B" }));
        using var accepted = Assert.Single(responses, result => result.StatusCode == HttpStatusCode.OK);
        using var rejected = Assert.Single(responses, result => result.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(rejected, HttpStatusCode.Conflict, "resource.staleVersion");
        Assert.Equal("1", (await ReadJsonAsync(accepted)).GetProperty("version").GetString());
        await AssertWriteProblemAsync(manager, HttpMethod.Post, $"{Materials}/{id}/archive", ArchiveRequest("0"),
            HttpStatusCode.Conflict, "resource.staleVersion");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, categoryUrl + "/archive", ArchiveRequest("1"),
            HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, unitUrl + "/archive", ArchiveRequest("1"),
            HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        await AssertWriteProblemAsync(manager, HttpMethod.Put, unitUrl,
            new { code = $"{next.Prefix}-unit", name = "Synthetic revised unit", symbol = next.Prefix, precision = 3, expectedVersion = "1" },
            HttpStatusCode.UnprocessableEntity, "quantity.precision");

        await database.ExecuteAsMigratorAsync($"""
            UPDATE ims.stock_positions SET opening_established = true, physical_version = 1, version = 1, on_hand = 2, reserved = 1
            WHERE material_id = '{id}'
            """);
        var established = await GetAsync(manager, $"{Materials}?categoryId={setup.Category}&openingStatus=established");
        Assert.Equal(id, Id(Assert.Single(Items(established))));
        await AssertWriteProblemAsync(manager, HttpMethod.Put, $"{Materials}/{id}", change with { BaseUnitId = setup.Unit, ExpectedVersion = "1" },
            HttpStatusCode.Conflict, "catalogue.historyProtected");
        await AssertWriteProblemAsync(manager, HttpMethod.Put, $"{Materials}/{id}", change with { QuantityPrecision = 3, ExpectedVersion = "1" },
            HttpStatusCode.Conflict, "catalogue.historyProtected");
        await AssertWriteProblemAsync(manager, HttpMethod.Put, unitUrl,
            new { code = $"{next.Prefix}-unit", name = "Synthetic revised unit", symbol = $"{next.Prefix}-new", precision = 4, expectedVersion = "1" },
            HttpStatusCode.Conflict, "catalogue.historyProtected");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, $"{Materials}/{id}/archive", ArchiveRequest("1"),
            HttpStatusCode.Conflict, "catalogue.archiveBlocked");

        await database.ExecuteAsMigratorAsync($"UPDATE ims.stock_positions SET on_hand = 0, reserved = 0 WHERE material_id = '{id}'");
        await database.ExecuteAsMigratorAsync("CREATE TABLE ims.adjustment_requests (id uuid PRIMARY KEY)");
        try
        {
            await AssertWriteProblemAsync(manager, HttpMethod.Post, $"{Materials}/{id}/archive", ArchiveRequest("1"),
                HttpStatusCode.Conflict, "catalogue.archiveBlocked");
        }
        finally
        {
            await database.ExecuteAsMigratorAsync("DROP TABLE ims.adjustment_requests");
        }
        var archived = await ArchiveAsync(manager, Materials, id, "1");
        Assert.False(archived.GetProperty("active").GetBoolean());
        Assert.Equal("2", archived.GetProperty("version").GetString());
        await ArchiveAsync(manager, Categories, setup.Category, "1");
        await ArchiveAsync(manager, Units, next.Unit, "1");
        await AssertWriteProblemAsync(manager, HttpMethod.Put, $"{Materials}/{id}", change with { ExpectedVersion = "2" },
            HttpStatusCode.Conflict, "catalogue.inactive");
        var retained = await GetAsync(manager, $"{Materials}/{id}");
        Assert.Equal(setup.Category, retained.GetProperty("categoryId").GetGuid());
        Assert.Equal(next.Unit, retained.GetProperty("baseUnitId").GetGuid());
        Assert.True(retained.GetProperty("openingEstablished").GetBoolean());
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT count(*) = 1 AND bool_and(event.before_data->>'active' = 'true'
                AND event.after_data->>'active' = 'false' AND event.reason = 'Synthetic archive')
            FROM control.audit_events AS event WHERE event.action = 'ArchiveMaterial' AND event.target_id = $1::uuid::text
            """, id));
    }

    [Fact]
    public async Task EnforcesAuthenticationAntiforgeryAndAuthoritativeRoleProjections()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var anonymous = CreateClient(host);
        var setup = await CreateOptionsAsync(manager, 2);
        var unused = await CreateOptionsAsync(manager, 1);
        var draft = new MaterialWrite($"{setup.Prefix}-active/%?", "Synthetic Lookup", setup.Category, setup.Unit, 2, "10", "Internal test note");
        var active = await CreateMaterialAsync(manager, draft);
        var archived = await CreateMaterialAsync(manager, draft with { Code = $"{setup.Prefix}-archived" });
        await ArchiveAsync(manager, Materials, Id(archived), "0");

        using var anonymousRequest = await anonymous.GetAsync(Materials);
        await AssertProblemAsync(anonymousRequest, HttpStatusCode.Unauthorized, "auth.required");
        using var adminRequest = await admin.Client.GetAsync(Materials);
        await AssertProblemAsync(adminRequest, HttpStatusCode.Forbidden, "auth.forbidden");
        var denied = draft with { Code = $"{setup.Prefix}-denied" };
        var key = Guid.NewGuid();
        await AssertWriteProblemAsync(admin, HttpMethod.Post, Materials, denied, HttpStatusCode.Forbidden, "auth.forbidden", key);
        await AssertWriteProblemAsync(viewer, HttpMethod.Post, Materials, denied, HttpStatusCode.Forbidden, "auth.forbidden", key);
        await AssertWriteProblemAsync(operational, HttpMethod.Post, Materials, denied, HttpStatusCode.Forbidden, "auth.forbidden", key);
        using var missingCsrf = await WriteAsync(manager, HttpMethod.Post, Materials, denied, key, useCsrf: false);
        await AssertProblemAsync(missingCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var invalidCsrf = await WriteAsync(manager with { Csrf = "invalid" }, HttpMethod.Post, Materials, denied, key);
        await AssertProblemAsync(invalidCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var missingKey = await WriteAsync(manager, HttpMethod.Post, Materials, denied, omitKey: true);
        await AssertProblemAsync(missingKey, HttpStatusCode.BadRequest, "operation.keyRequired");
        using var invalidKey = await WriteAsync(manager, HttpMethod.Post, Materials, denied, Guid.Empty);
        await AssertProblemAsync(invalidKey, HttpStatusCode.BadRequest, "operation.invalidKey");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Categories,
            new { code = $"{setup.Prefix}-forged", name = "Synthetic", actorId = admin.Staff.Id },
            HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, key);
        Assert.Equal(0L, await CountReceiptsAsync(key));

        Assert.Equal("Internal test note", (await GetAsync(viewer, $"{Materials}/{Id(active)}")).GetProperty("notes").GetString());
        var url = $"{Materials}?search={setup.Prefix}";
        var restricted = Assert.Single(Items(await GetAsync(operational, url)));
        AssertFields(restricted, "code", "name", "unit");
        Assert.Equal(setup.Prefix, restricted.GetProperty("unit").GetString());
        var lookup = await GetAsync(operational, $"{Materials}/lookup?code={Uri.EscapeDataString(draft.Code.ToUpperInvariant())}");
        AssertFields(lookup, "code", "name", "unit");
        using var archivedLookup = await operational.Client.GetAsync($"{Materials}/lookup?code={archived.GetProperty("code").GetString()}");
        await AssertProblemAsync(archivedLookup, HttpStatusCode.NotFound, "resource.notFound");
        foreach (var resource in new[] { $"{Materials}/{Id(active)}", $"{Categories}/{setup.Category}", $"{Units}/{setup.Unit}" })
        {
            using var hidden = await operational.Client.GetAsync(resource);
            await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "resource.notFound");
        }
        using var restrictedFilter = await operational.Client.GetAsync(url + "&active=false");
        await AssertProblemAsync(restrictedFilter, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        AssertFields(Assert.Single(Items(await GetAsync(operational, $"{Categories}?search={setup.Prefix}"))), "code", "name");
        AssertFields(Assert.Single(Items(await GetAsync(operational, $"{Units}?search={setup.Prefix}"))), "name", "symbol");
        Assert.Empty(Items(await GetAsync(operational, $"{Categories}?search={unused.Prefix}")));
        Assert.Empty(Items(await GetAsync(operational, $"{Units}?search={unused.Prefix}")));

        await ChangeStaffAsync(host, operational.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.StaffViewer)).Succeeded));
        var full = await GetAsync(operational, $"{Materials}/{Id(active)}");
        Assert.Equal("Internal test note", full.GetProperty("notes").GetString());
        await AssertWriteProblemAsync(operational, HttpMethod.Post, Materials, denied, HttpStatusCode.Forbidden, "auth.forbidden", key);
        Assert.Equal(0L, await CountReceiptsAsync(key));
        Assert.Empty(Items(await GetAsync(manager, $"{Materials}?search={denied.Code}")));
    }

    [Fact]
    public async Task ReplaysOneCommittedOutcomePerActorAndRechecksAccess()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var secondSession = await SignInAsync(host, StaffRoles.FactoryManager, manager.Staff);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var setup = await CreateOptionsAsync(manager, 3);
        var input = new MaterialWrite($"{setup.Prefix}-replay", "Synthetic replay", setup.Category, setup.Unit, 3, "1.25");
        var key = Guid.NewGuid();
        var responses = await Task.WhenAll(
            WriteAsync(manager, HttpMethod.Post, Materials, input, key),
            WriteAsync(secondSession, HttpMethod.Post, Materials, input, key));
        using var original = Assert.Single(responses, result => !result.Headers.Contains(IdempotentOperationContract.ReplayHeader));
        using var replay = Assert.Single(responses, result => result.Headers.Contains(IdempotentOperationContract.ReplayHeader));
        Assert.Equal(HttpStatusCode.Created, original.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(original.Headers.Location, replay.Headers.Location);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        var originalJson = await ReadJsonAsync(original);
        Assert.Equal(originalJson.GetRawText(), (await ReadJsonAsync(replay)).GetRawText());
        using var equalDecimal = await WriteAsync(manager, HttpMethod.Post, Materials, input with { LowStockThreshold = "1.250" }, key);
        Assert.Equal(HttpStatusCode.Created, equalDecimal.StatusCode);
        Assert.Equal(originalJson.GetRawText(), (await ReadJsonAsync(equalDecimal)).GetRawText());
        Assert.Equal(1L, await CountReceiptsAsync(key));
        var id = Id(originalJson);
        await WriteJsonAsync(manager, HttpMethod.Put, $"{Materials}/{id}",
            input with { Name = "Synthetic changed after creation", ExpectedVersion = "0" }, HttpStatusCode.OK);
        using var replayAfterEdit = await WriteAsync(manager, HttpMethod.Post, Materials, input, key);
        Assert.Equal(originalJson.GetRawText(), (await ReadJsonAsync(replayAfterEdit)).GetRawText());
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input with { LowStockThreshold = "1.26" },
            HttpStatusCode.Conflict, "operation.keyConflict", key);
        await AssertWriteProblemAsync(manager, HttpMethod.Post, $"{Materials}/{id}/archive", ArchiveRequest("1"),
            HttpStatusCode.Conflict, "operation.keyConflict", key);

        var separatelyCommitted = await CreateMaterialAsync(approver, input with { Code = $"{setup.Prefix}-second-actor" }, key);
        Assert.NotEqual(id, Id(separatelyCommitted));
        Assert.Equal(2L, await CountReceiptsAsync(key));
        await ChangeStaffAsync(host, manager.Staff, async (users, user) =>
        {
            Assert.True((await users.RemoveFromRoleAsync(user, StaffRoles.FactoryManager)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.StaffViewer)).Succeeded);
        });
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Materials, input, HttpStatusCode.Forbidden, "auth.forbidden", key);
        using var logout = await WriteAsync(secondSession, HttpMethod.Post, "/api/v1/auth/logout", null, omitKey: true);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var replayClient = CreateClient(host, handleCookies: false);
        using var revokedReplay = new HttpRequestMessage(HttpMethod.Post, Materials) { Content = JsonContent.Create(input) };
        revokedReplay.Headers.Add(HeaderNames.Cookie, secondSession.Cookie);
        revokedReplay.Headers.Add(IdempotentOperationContract.KeyHeader, key.ToString());
        using var revoked = await replayClient.SendAsync(revokedReplay);
        await AssertProblemAsync(revoked, HttpStatusCode.Unauthorized, "auth.required");
        Assert.Equal(2L, await CountReceiptsAsync(key));
    }

    [Theory]
    [InlineData("ims.stock_positions", "false")]
    [InlineData("control.audit_events", "scope <> 'business'")]
    public async Task RollsBackMaterialPositionReceiptAndAuditTogetherWhenPersistenceFails(string table, string check)
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var setup = await CreateOptionsAsync(manager, 2);
        var input = new MaterialWrite($"{setup.Prefix}-rollback", "Synthetic rollback", setup.Category, setup.Unit, 2);
        var key = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} ADD CONSTRAINT test_catalogue_rollback CHECK ({check}) NOT VALID");
        try
        {
            using var result = await WriteAsync(manager, HttpMethod.Post, Materials, input, key);
            Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
            Assert.Equal(0L, await CountReceiptsAsync(key));
            Assert.Empty(Items(await GetAsync(manager, $"{Materials}?search={input.Code}")));
            Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>("""
                SELECT count(*) FROM control.audit_events WHERE actor_id = $1 AND action = 'CreateMaterial'
                """, manager.Staff.Id));
        }
        finally
        {
            await database.ExecuteAsMigratorAsync($"ALTER TABLE {table} DROP CONSTRAINT test_catalogue_rollback");
        }
        var material = await CreateMaterialAsync(manager, input, key);
        Assert.Equal(1L, await CountReceiptsAsync(key));
        Assert.Equal(1L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM ims.stock_positions WHERE material_id = $1", Id(material)));

        var immutable = await Assert.ThrowsAsync<PostgresException>(() => database.ExecuteAsMigratorAsync($"""
            UPDATE control.operation_receipts SET result_metadata = jsonb_build_object() WHERE client_operation_id = '{key}'
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);
    }

    [Fact]
    public async Task DatabaseRejectsUnpairedMaterialsIncompleteReceiptsAndOutOfRangeThresholds()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var setup = await CreateOptionsAsync(manager, 2);
        var material = await CreateMaterialAsync(manager,
            new MaterialWrite($"{setup.Prefix}-schema", "Synthetic constraints", setup.Category, setup.Unit, 2));
        var id = Id(material);
        await using var runtime = new NpgsqlConnection(database.Runtime);
        await runtime.OpenAsync();
        await RequireDeferredCheckAsync(runtime, id, """
            INSERT INTO ims.materials (id, code, code_key, name, category_id, base_unit_id, allowed_decimal_places,
                is_active, version, created_by, created_at, updated_by, updated_at)
            SELECT gen_random_uuid(), 'unpaired-synthetic', 'UNPAIRED-SYNTHETIC', name, category_id, base_unit_id,
                allowed_decimal_places, is_active, version, created_by, created_at, updated_by, updated_at
            FROM ims.materials WHERE id = $1
            """);
        await RequireDeferredCheckAsync(runtime, manager.Staff.Id, """
            INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
            VALUES (gen_random_uuid(), $1, gen_random_uuid(), 'SyntheticIncomplete', repeat('f', 64), 1, CURRENT_TIMESTAMP)
            """);

        foreach (var unsafeThreshold in new[] { "-1", "0.001", "1000000000000", "'NaN'::numeric" })
        {
            await using var command = new NpgsqlCommand(
                $"UPDATE ims.materials SET low_stock_threshold = {unsafeThreshold} WHERE id = $1", runtime);
            command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            var rejected = await Assert.ThrowsAsync<PostgresException>(async () => await command.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.CheckViolation, rejected.SqlState);
        }
    }

    private static async Task RequireDeferredCheckAsync(NpgsqlConnection connection, Guid id, string sql)
    {
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        var rejected = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, rejected.SqlState);
    }

    private static async Task<SignedIn> SignInAsync(InventoryTestHost host, string role, StaffFixture? staff = null)
    {
        staff ??= await CreateStaffAsync(host, role);
        var client = CreateClient(host);
        try
        {
            using var login = await LoginAsync(client, staff, await GetCsrfAsync(client));
            return new SignedIn(client, staff, await GetCsrfAsync(client), CookieHeader(login));
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<Options> CreateOptionsAsync(SignedIn actor, int precision)
    {
        var prefix = $"s{Guid.NewGuid():N}"[..12];
        var category = await WriteJsonAsync(actor, HttpMethod.Post, Categories, new { code = $"{prefix}-cat", name = $"{prefix}-category" },
            HttpStatusCode.Created);
        var unit = await WriteJsonAsync(actor, HttpMethod.Post, Units,
            new { code = $"{prefix}-unit", name = $"{prefix}-unit", symbol = prefix, precision }, HttpStatusCode.Created);
        return new Options(prefix, Id(category), Id(unit));
    }

    private static Task<JsonElement> CreateMaterialAsync(SignedIn actor, MaterialWrite body, Guid? key = null) =>
        WriteJsonAsync(actor, HttpMethod.Post, Materials, body, HttpStatusCode.Created, key);

    private static Task<JsonElement> ArchiveAsync(SignedIn actor, string resource, Guid id, string revision) =>
        WriteJsonAsync(actor, HttpMethod.Post, $"{resource}/{id}/archive", ArchiveRequest(revision), HttpStatusCode.OK);

    private static object ArchiveRequest(string revision) => new { expectedVersion = revision, reason = "Synthetic archive" };

    private Task<long> CountReceiptsAsync(Guid key) =>
        database.ReadScalarAsMigratorAsync<long>("SELECT count(*) FROM control.operation_receipts WHERE client_operation_id = $1", key);

    private static async Task<JsonElement> GetAsync(SignedIn actor, string url)
    {
        using var response = await actor.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await ReadJsonAsync(response);
    }

    private static async Task<JsonElement> WriteJsonAsync(SignedIn actor, HttpMethod method, string url,
        object body, HttpStatusCode expected, Guid? key = null)
    {
        using var response = await WriteAsync(actor, method, url, body, key);
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await ReadJsonAsync(response);
        if (expected == HttpStatusCode.Created)
        {
            Assert.Equal($"{url}/{Id(json)}", response.Headers.Location?.OriginalString);
        }
        return json;
    }

    private static async Task AssertWriteProblemAsync(SignedIn actor, HttpMethod method, string url, object body,
        HttpStatusCode status, string code, Guid? key = null)
    {
        using var response = await WriteAsync(actor, method, url, body, key);
        await AssertProblemAsync(response, status, code);
    }

    private static async Task<HttpResponseMessage> WriteAsync(SignedIn actor, HttpMethod method, string url,
        object? body, Guid? key = null, bool useCsrf = true, bool omitKey = false)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (useCsrf) request.Headers.Add("X-CSRF-Token", actor.Csrf);
        if (!omitKey) request.Headers.Add(IdempotentOperationContract.KeyHeader, (key ?? Guid.NewGuid()).ToString());
        return await actor.Client.SendAsync(request);
    }

    private static void AssertFields(JsonElement row, params string[] allowed) =>
        Assert.Equal(allowed.Order(StringComparer.Ordinal), row.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));

    private static Guid Id(JsonElement row) => row.GetProperty("id").GetGuid();

    private static JsonElement.ArrayEnumerator Items(JsonElement page) => page.GetProperty("items").EnumerateArray();

    private sealed record Options(string Prefix, Guid Category, Guid Unit);

    private sealed record SignedIn(HttpClient Client, StaffFixture Staff, string Csrf, string Cookie) : IDisposable
    {
        public void Dispose() => Client.Dispose();
    }

    private sealed record MaterialWrite(string Code, string Name, Guid CategoryId, Guid BaseUnitId, int QuantityPrecision,
        string? LowStockThreshold = null, string? Notes = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedVersion = null);
}
