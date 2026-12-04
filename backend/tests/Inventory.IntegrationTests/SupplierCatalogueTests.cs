using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Microsoft.Net.Http.Headers;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;

namespace Inventory.IntegrationTests;

public sealed class SupplierCatalogueTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    internal const string Suppliers = "/api/v1/suppliers";
    internal const string Operations = "/api/v1/operations/";

    internal static SupplierWrite Sample(string code) => new(code, "Synthetic supplier",
        "Synthetic contact", "+94 00 000 0000", "orders@example.test", "Synthetic internal note");

    [Fact]
    public async Task CreatesUpdatesAndArchivesWithAttributableAuditAndReceipts()
    {
        await using var host = database.CreateHost();
        using var preparer = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var input = Sample($"  s{Guid.NewGuid():N}  ") with { ContactName = " Synthetic contact " };
        var created = await CreateAsync(preparer, input);
        var id = Id(created);
        Assert.Equal(input.Code.Trim(), created.GetProperty("code").GetString());
        Assert.Equal("0", created.GetProperty("version").GetString());
        Assert.EndsWith("Z", created.GetProperty("createdAt").GetString());
        Assert.EndsWith("Z", created.GetProperty("updatedAt").GetString());
        Assert.True(created.GetProperty("active").GetBoolean());
        Assert.Equal("Synthetic contact", created.GetProperty("contactName").GetString());
        Assert.Equal(input.Phone, created.GetProperty("phone").GetString());
        Assert.Equal(input.Email, created.GetProperty("email").GetString());
        Assert.Equal(input.Notes, created.GetProperty("notes").GetString());
        Assert.Equal(preparer.Staff.Id, await database.ReadScalarAsMigratorAsync<Guid>(
            "SELECT created_by FROM ims.suppliers WHERE id = $1", id));

        var revised = input with { Name = "Synthetic renamed supplier", Phone = " 011 000 0000 ", Notes = null, ExpectedVersion = "0" };
        var edited = await WriteJsonAsync(approver, HttpMethod.Put, $"{Suppliers}/{id}", revised, HttpStatusCode.OK);
        Assert.Equal("1", edited.GetProperty("version").GetString());
        Assert.Equal(revised.Name, edited.GetProperty("name").GetString());
        Assert.Equal("011 000 0000", edited.GetProperty("phone").GetString());
        Assert.Equal(JsonValueKind.Null, edited.GetProperty("notes").ValueKind);
        Assert.Equal(revised.Email, edited.GetProperty("email").GetString());
        var detail = await GetAsync(preparer, $"{Suppliers}/{id}");
        Assert.Equal("1", detail.GetProperty("version").GetString());
        Assert.Equal(revised.Name, detail.GetProperty("name").GetString());
        await AssertWriteProblemAsync(preparer, HttpMethod.Put, $"{Suppliers}/{id}", revised,
            HttpStatusCode.Conflict, "resource.staleVersion");
        await AssertWriteProblemAsync(preparer, HttpMethod.Post, $"{Suppliers}/{id}/archive", ArchiveAt("0"),
            HttpStatusCode.Conflict, "resource.staleVersion");

        var archived = await WriteJsonAsync(approver, HttpMethod.Post, $"{Suppliers}/{id}/archive", ArchiveAt("1"), HttpStatusCode.OK);
        Assert.False(archived.GetProperty("active").GetBoolean());
        Assert.Equal("2", archived.GetProperty("version").GetString());
        var historical = await GetAsync(preparer, $"{Suppliers}/{id}");
        Assert.Equal("2", historical.GetProperty("version").GetString());
        Assert.False(historical.GetProperty("active").GetBoolean());
        await AssertWriteProblemAsync(preparer, HttpMethod.Put, $"{Suppliers}/{id}", revised with { ExpectedVersion = "2" },
            HttpStatusCode.Conflict, "catalogue.inactive");
        await AssertWriteProblemAsync(preparer, HttpMethod.Post, $"{Suppliers}/{id}/archive", ArchiveAt("2"),
            HttpStatusCode.Conflict, "catalogue.inactive");
        Assert.Equal(approver.Staff.Id, await database.ReadScalarAsMigratorAsync<Guid>(
            "SELECT updated_by FROM ims.suppliers WHERE id = $1", id));

        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT count(*) = 3 AND bool_and(event.actor_id = receipt.actor_id
                AND event.action = receipt.action AND event.recorded_at = receipt.created_at
                AND receipt.committed_at IS NOT NULL
                AND coalesce(event.before_data::text, '') NOT LIKE '%example.test%'
                AND event.after_data::text NOT LIKE '%example.test%'
                AND event.after_data::text NOT LIKE '%Synthetic contact%'
                AND event.after_data::text NOT LIKE '%000 0000%'
                AND event.after_data::text NOT LIKE '%Synthetic internal note%')
                AND count(*) FILTER (WHERE event.action = 'CreateSupplier' AND event.before_data IS NULL) = 1
                AND count(*) FILTER (WHERE event.action = 'UpdateSupplier'
                    AND event.before_data->>'name' = 'Synthetic supplier'
                    AND event.after_data->>'name' = 'Synthetic renamed supplier'
                    AND event.after_data->'changedFields' = '["name","phone","notes"]'::jsonb) = 1
                AND count(*) FILTER (WHERE event.action = 'ArchiveSupplier' AND event.reason = 'Synthetic archive'
                    AND event.after_data->>'active' = 'false') = 1
            FROM control.audit_events AS event
            JOIN control.operation_receipts AS receipt ON receipt.id = event.operation_receipt_id
            WHERE event.scope = 'business' AND event.target_type = 'supplier' AND event.target_id = $1::text
            """, id));
    }

    [Fact]
    public async Task ListsWithLiteralNameAndCodeSearchAndBoundedStablePagination()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var prefix = Guid.NewGuid().ToString("N");
        var literal = $"{prefix} 10%_synthetic";
        var first = await CreateAsync(manager, new SupplierWrite($"{prefix}_a", literal));
        var second = await CreateAsync(manager, new SupplierWrite($"{prefix}_b", literal));
        var lookalike = await CreateAsync(manager, new SupplierWrite($"{prefix}xa", $"{prefix} 10xxsynthetic"));
        AssertDetailsHidden(first);
        var search = $"{Suppliers}?search={Uri.EscapeDataString(literal.ToUpperInvariant())}";
        var byName = await GetAsync(manager, search);
        Assert.Equal(new[] { Id(first), Id(second) }.Order(), Items(byName).Select(Id));
        Assert.Equal(25, byName.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, byName.GetProperty("totalCount").GetInt32());
        var byCode = search + "&sort=code&direction=desc&pageSize=1";
        Assert.Equal(Id(second), Id(Assert.Single(Items(await GetAsync(manager, byCode)))));
        Assert.Equal(Id(first), Id(Assert.Single(Items(await GetAsync(manager, byCode + "&page=2")))));
        Assert.Equal(Id(first), Id(Assert.Single(Items(await GetAsync(manager, $"{Suppliers}?search={prefix.ToUpperInvariant()}_A")))));
        Assert.NotEqual(Id(first), Id(lookalike));

        await WriteJsonAsync(manager, HttpMethod.Post, $"{Suppliers}/{Id(first)}/archive", ArchiveAt("0"), HttpStatusCode.OK);
        Assert.Equal(Id(second), Id(Assert.Single(Items(await GetAsync(manager, search + "&active=true")))));
        Assert.Equal(Id(first), Id(Assert.Single(Items(await GetAsync(manager, search + "&active=false")))));
        Assert.Empty(Items(await GetAsync(manager, $"{Suppliers}?search=orders%40example.test")));

        foreach (var query in new[] { "pageSize=101", "page=100002&pageSize=1", "active=yes", "active=true&active=false", "sort=phone" })
        {
            using var invalid = await manager.Client.GetAsync(Suppliers + "?" + query);
            await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        }
        using var invalidId = await manager.Client.GetAsync(Suppliers + "/no-id");
        await AssertProblemAsync(invalidId, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        using var missing = await manager.Client.GetAsync($"{Suppliers}/{Guid.NewGuid()}");
        await AssertProblemAsync(missing, HttpStatusCode.NotFound, "resource.notFound");
    }

    [Fact]
    public async Task NormalizesReferenceAndRejectsDuplicateArchivedAndOversizedKeys()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var prefix = Guid.NewGuid().ToString("N");
        var input = Sample($"  {prefix}-e\u0301  ");
        var supplier = await CreateAsync(manager, input);
        var id = Id(supplier);
        Assert.Equal($"{prefix}-\u00e9", supplier.GetProperty("code").GetString());
        Assert.Equal($"{prefix.ToUpperInvariant()}-\u00c9", await database.ReadScalarAsMigratorAsync<string>(
            "SELECT reference_key FROM ims.suppliers WHERE id = $1", id));
        var duplicate = input with { Code = $" {prefix.ToUpperInvariant()}-\u00c9 " };
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, duplicate, HttpStatusCode.Conflict, "catalogue.duplicateCode");
        await WriteJsonAsync(manager, HttpMethod.Post, $"{Suppliers}/{id}/archive", ArchiveAt("0"), HttpStatusCode.OK);
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, duplicate, HttpStatusCode.Conflict, "catalogue.duplicateCode");
        var other = await CreateAsync(manager, input with { Code = prefix });
        await AssertWriteProblemAsync(manager, HttpMethod.Put, $"{Suppliers}/{Id(other)}", duplicate with { ExpectedVersion = "0" },
            HttpStatusCode.Conflict, "catalogue.duplicateCode");

        var longest = prefix.PadRight(128, 'x');
        Assert.Equal(longest, (await CreateAsync(manager, input with { Code = longest })).GetProperty("code").GetString());
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, input with { Code = longest + "x" },
            HttpStatusCode.UnprocessableEntity, "validation.failed");
        var afterNfc = new string('\u0344', 65);
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, input with { Code = afterNfc },
            HttpStatusCode.UnprocessableEntity, "validation.failed");
    }

    [Fact]
    public async Task RejectsUnknownFieldsInvalidContactsAndNonStringRevisions()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var input = Sample(Guid.NewGuid().ToString("N"));
        var key = Guid.NewGuid();
        foreach (var invalid in new[]
        {
            input with { Code = " " }, input with { Name = " " }, input with { Name = new string('m', 201) },
            input with { ContactName = "Line\nBreak" }, input with { ContactName = new string('m', 201) },
            input with { Phone = "invalid" }, input with { Phone = new string('1', 65) },
            input with { Email = "bad address" }, input with { Email = "Name <orders@example.test>" },
            input with { Email = new string('m', 254) + "@example.test" },
            input with { Notes = new string('m', 1001) }
        })
        {
            await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, invalid,
                HttpStatusCode.UnprocessableEntity, "validation.failed", key);
        }
        foreach (var field in new[] { "address", "reference", "actorId", "active", "version" })
        {
            var invented = new Dictionary<string, string> { ["code"] = input.Code, ["name"] = input.Name, [field] = "unexpected" };
            await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, invented,
                HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, key);
        }
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, new { code = input.Code },
            HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, key);
        Assert.Equal(0L, await CountReceiptsAsync(key));

        var supplier = await CreateAsync(manager, input with { ContactName = "  ", Phone = null, Email = "\t", Notes = null }, key);
        AssertDetailsHidden(supplier);
        var id = Id(supplier);
        await AssertWriteProblemAsync(manager, HttpMethod.Put, $"{Suppliers}/{id}", new { code = input.Code, name = input.Name, expectedVersion = 0 },
            HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        await AssertWriteProblemAsync(manager, HttpMethod.Post, $"{Suppliers}/{id}/archive", new { expectedVersion = "0", reason = "  " },
            HttpStatusCode.UnprocessableEntity, "validation.failed");
    }

    [Fact]
    public async Task EnforcesCurrentRolesContactScopeAntiforgeryAndOperationKey()
    {
        await using var host = database.CreateHost();
        using var anonymous = CreateClient(host);
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        var input = Sample(Guid.NewGuid().ToString("N"));
        var id = Id(await CreateAsync(manager, input));
        var detail = $"{Suppliers}/{id}";
        var key = Guid.NewGuid();

        using var signedOut = await anonymous.GetAsync(Suppliers);
        await AssertProblemAsync(signedOut, HttpStatusCode.Unauthorized, "auth.required");
        using var unsignedWrite = await anonymous.PostAsJsonAsync(Suppliers, input);
        await AssertProblemAsync(unsignedWrite, HttpStatusCode.Unauthorized, "auth.required");
        foreach (var unauthorized in new[] { operational, admin })
        {
            using var list = await unauthorized.Client.GetAsync(Suppliers);
            using var read = await unauthorized.Client.GetAsync(detail);
            await AssertProblemAsync(list, HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertProblemAsync(read, HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertWriteProblemAsync(unauthorized, HttpMethod.Post, Suppliers, input, HttpStatusCode.Forbidden, "auth.forbidden", key);
        }
        AssertDetailsHidden(await GetAsync(viewer, detail));
        AssertDetailsHidden(Assert.Single(Items(await GetAsync(viewer, $"{Suppliers}?search={input.Code}"))));
        await AssertWriteProblemAsync(viewer, HttpMethod.Post, Suppliers, input, HttpStatusCode.Forbidden, "auth.forbidden", key);
        await AssertWriteProblemAsync(viewer, HttpMethod.Put, detail, input with { ExpectedVersion = "0" },
            HttpStatusCode.Forbidden, "auth.forbidden", key);
        await AssertWriteProblemAsync(viewer, HttpMethod.Post, detail + "/archive", ArchiveAt("0"),
            HttpStatusCode.Forbidden, "auth.forbidden", key);

        using var noCsrf = await WriteAsync(manager, HttpMethod.Post, Suppliers, input, key, useCsrf: false);
        using var badCsrf = await WriteAsync(manager with { Csrf = "invalid" }, HttpMethod.Put, detail,
            input with { ExpectedVersion = "0" }, key);
        using var archiveWithoutCsrf = await WriteAsync(manager, HttpMethod.Post, detail + "/archive", ArchiveAt("0"), key, useCsrf: false);
        await AssertProblemAsync(noCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        await AssertProblemAsync(badCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        await AssertProblemAsync(archiveWithoutCsrf, HttpStatusCode.BadRequest, "csrf.invalid");
        using var noKey = await WriteAsync(manager, HttpMethod.Post, Suppliers, input, omitKey: true);
        using var badKey = await WriteAsync(manager, HttpMethod.Post, Suppliers, input, Guid.Empty);
        await AssertProblemAsync(noKey, HttpStatusCode.BadRequest, "operation.keyRequired");
        await AssertProblemAsync(badKey, HttpStatusCode.BadRequest, "operation.invalidKey");
        Assert.Equal(0L, await CountReceiptsAsync(key));

        await ChangeStaffAsync(host, operational.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.StaffViewer)).Succeeded));
        AssertDetailsHidden(await GetAsync(operational, detail));
        await ChangeStaffAsync(host, operational.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.FactoryManager)).Succeeded));
        Assert.Equal(input.Email, (await GetAsync(operational, detail)).GetProperty("email").GetString());
        await WriteJsonAsync(operational, HttpMethod.Post, detail + "/archive", ArchiveAt("0"), HttpStatusCode.OK);
        var archived = await GetAsync(viewer, detail);
        Assert.False(archived.GetProperty("active").GetBoolean());
        AssertDetailsHidden(archived);
    }

    [Fact]
    public async Task ReplaysTheOriginalAuthorizedOutcomeAndRecoversOnlyReferencesAfterRestart()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var key = Guid.NewGuid();
        var input = Sample($" {Guid.NewGuid():N}-e\u0301 ") with { Notes = null };
        using var original = await WriteAsync(manager, HttpMethod.Post, Suppliers, input, key);
        Assert.Equal(HttpStatusCode.Created, original.StatusCode);
        var saved = await ReadJsonAsync(original);
        var id = Id(saved);

        var normalized = input with { Code = input.Code.Trim().Normalize(), Notes = "  " };
        using var replay = await WriteAsync(manager, HttpMethod.Post, Suppliers, normalized, key);
        Assert.Equal(original.Headers.Location, replay.Headers.Location);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(saved.GetRawText(), (await ReadJsonAsync(replay)).GetRawText());
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, normalized with { Name = "Changed payload" },
            HttpStatusCode.Conflict, "operation.keyConflict", key);
        await AssertWriteProblemAsync(manager, HttpMethod.Post, $"{Suppliers}/{id}/archive", ArchiveAt("0"),
            HttpStatusCode.Conflict, "operation.keyConflict", key);
        using var foreign = await approver.Client.GetAsync(Operations + key);
        await AssertProblemAsync(foreign, HttpStatusCode.NotFound, "resource.notFound");
        var other = await CreateAsync(approver, normalized with { Code = Guid.NewGuid().ToString("N") }, key);
        Assert.NotEqual(id, Id(other));
        Assert.Equal(2L, await CountReceiptsAsync(key));

        await WriteJsonAsync(manager, HttpMethod.Put, $"{Suppliers}/{id}",
            normalized with { Email = "changed@example.test", ExpectedVersion = "0" }, HttpStatusCode.OK);
        await using var restarted = database.CreateHost();
        using var renewed = await SignInAsync(restarted, StaffRoles.FactoryManager, manager.Staff);
        using var replayed = await WriteAsync(renewed, HttpMethod.Post, Suppliers, normalized, key);
        Assert.Equal(HttpStatusCode.Created, replayed.StatusCode);
        Assert.Equal(saved.GetRawText(), (await ReadJsonAsync(replayed)).GetRawText());
        var recovery = await GetAsync(renewed, Operations + key);
        Assert.Equal("CreateSupplier", recovery.GetProperty("operation").GetString());
        var reference = Assert.Single(recovery.GetProperty("resultReferences").EnumerateArray());
        Assert.Equal("supplier", reference.GetProperty("type").GetString());
        Assert.Equal(id, Id(reference));
        Assert.DoesNotContain("example.test", recovery.GetRawText(), StringComparison.Ordinal);

        await RemoveManagerUpdateGrantAsync(database);
        try
        {
            AssertDetailsHidden(await GetAsync(renewed, $"{Suppliers}/{id}"));
            await AssertWriteProblemAsync(renewed, HttpMethod.Post, Suppliers, normalized, HttpStatusCode.Forbidden, "auth.forbidden", key);
            using var revokedScope = await renewed.Client.GetAsync(Operations + key);
            await AssertProblemAsync(revokedScope, HttpStatusCode.NotFound, "resource.notFound");
        }
        finally
        {
            await RestoreManagerUpdateGrantAsync(database);
        }

        using var logout = await WriteAsync(renewed, HttpMethod.Post, "/api/v1/auth/logout", null, omitKey: true);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var raw = CreateClient(restarted, handleCookies: false);
        using var revoked = new HttpRequestMessage(HttpMethod.Post, Suppliers) { Content = JsonContent.Create(normalized) };
        revoked.Headers.Add(HeaderNames.Cookie, renewed.Cookie);
        revoked.Headers.Add(IdempotentOperationContract.KeyHeader, key.ToString());
        using var denied = await raw.SendAsync(revoked);
        await AssertProblemAsync(denied, HttpStatusCode.Unauthorized, "auth.required");
        Assert.Equal(2L, await CountReceiptsAsync(key));
    }

    internal static object ArchiveAt(string revision) => new { expectedVersion = revision, reason = "Synthetic archive" };
    internal static Task<JsonElement> CreateAsync(SignedIn actor, SupplierWrite input, Guid? key = null) =>
        WriteJsonAsync(actor, HttpMethod.Post, Suppliers, input, HttpStatusCode.Created, key);

    internal static Task RemoveManagerUpdateGrantAsync(AuthenticationDatabaseFixture fixture) =>
        fixture.ExecuteAsMigratorAsync("""
            DELETE FROM identity.role_permissions WHERE permission_key = 'suppliers.update'
                AND role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER')
            """);

    internal static Task RestoreManagerUpdateGrantAsync(AuthenticationDatabaseFixture fixture) =>
        fixture.ExecuteAsMigratorAsync("""
            INSERT INTO identity.role_permissions (role_id, permission_key)
            SELECT id, 'suppliers.update' FROM identity.roles WHERE code = 'FACTORY_MANAGER' ON CONFLICT DO NOTHING
            """);

    private Task<long> CountReceiptsAsync(Guid key) => database.ReadScalarAsMigratorAsync<long>(
        "SELECT count(*) FROM control.operation_receipts WHERE client_operation_id = $1", key);

    private static JsonElement.ArrayEnumerator Items(JsonElement page) => page.GetProperty("items").EnumerateArray();

    private static void AssertDetailsHidden(JsonElement supplier)
    {
        foreach (var field in new[] { "contactName", "phone", "email", "notes" })
            Assert.Equal(JsonValueKind.Null, supplier.GetProperty(field).ValueKind);
        Assert.False(supplier.TryGetProperty("referenceKey", out _));
        Assert.False(supplier.TryGetProperty("createdBy", out _));
    }

    internal sealed record SupplierWrite(string Code, string Name, string? ContactName = null, string? Phone = null,
        string? Email = null, string? Notes = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExpectedVersion = null);
}
