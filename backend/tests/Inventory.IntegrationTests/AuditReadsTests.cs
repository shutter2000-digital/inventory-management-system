using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

public sealed class AuditReadsTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Business = "/api/v1/audit/business";
    private const string Security = "/api/v1/audit/security";
    private const string SyntheticSecret = "synthetic-secret-value";
    private static readonly string[] EventFields =
        ["action", "actor", "correlationId", "id", "reason", "recordedAt", "targetId", "targetType"];

    [Fact]
    public async Task StockReceiptAuditIsCommittedWithTheOperationAndReadableOnlyWithBusinessPermission()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        var item = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(item, "1"));
        var key = Guid.NewGuid();
        var posting = PostingId(await PostResultAsync(manager, Delivery(item, "2"), key));
        // The audit event, receipt, posting and movement rows share one commit.
        await AssertCommittedAsync(database, key, 1);

        var page = await GetAsync(approver, $"{Business}?actorId={manager.Staff.Id}&action=PostStockReceipt");
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
        var row = Assert.Single(page.GetProperty("items").EnumerateArray());
        AssertFields(row, [.. EventFields, "after", "before", "redactions", "relatedReferences"]);
        Assert.Equal("stock_posting", row.GetProperty("targetType").GetString());
        Assert.Equal(posting.ToString(), row.GetProperty("targetId").GetString());
        Assert.EndsWith("Z", row.GetProperty("recordedAt").GetString());
        // Business events carry the request trace ID, which is generally not a valid RFC 4122 UUID.
        Assert.Matches("^[0-9a-f]{32}$", row.GetProperty("correlationId").GetString());
        AssertFields(row.GetProperty("actor"), ["displayName", "id"]);
        Assert.Equal(manager.Staff.Id, row.GetProperty("actor").GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Object, row.GetProperty("after").ValueKind);
        // Receipt audits record per-material position states as an array.
        Assert.Equal(JsonValueKind.Array, row.GetProperty("before").ValueKind);
        Assert.Empty(row.GetProperty("redactions").EnumerateArray());
        var reference = row.GetProperty("relatedReferences")[0];
        Assert.Equal("stock_posting", reference.GetProperty("type").GetString());
        Assert.Equal(posting, reference.GetProperty("id").GetGuid());

        // Security-audit permission does not imply business-audit access, and neither does stock authority.
        foreach (var denied in new[] { admin, manager })
            await AssertForbiddenAsync(denied, Business);
        await AssertForbiddenAsync(approver, Security);
    }

    [Fact]
    public async Task BusinessDetailsWithholdSensitiveValuesAndReportWhere()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(item, "1"));
        var key = Guid.NewGuid();
        await PostResultAsync(manager, Delivery(item), key);
        // Synthetic contamination stands in for any credential or contact value a future command might record.
        await database.ExecuteAsMigratorAsync("""
            UPDATE control.audit_events AS audit
            SET after_data = audit.after_data
                    || jsonb_build_object('password', $2::text, 'supplier', jsonb_build_object('phone', $2::text)),
                related_refs = audit.related_refs || jsonb_build_array(jsonb_build_object('type', 'note', 'id', $2::text))
            FROM control.operation_receipts AS receipt
            WHERE audit.operation_receipt_id = receipt.id AND receipt.client_operation_id = $1
            """, key, SyntheticSecret);

        using var response = await approver.Client.GetAsync($"{Business}?actorId={manager.Staff.Id}&action=PostStockReceipt");
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(SyntheticSecret, text, StringComparison.Ordinal);
        var row = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray());
        Assert.False(row.GetProperty("after").TryGetProperty("password", out _));
        Assert.Equal(JsonValueKind.Object, row.GetProperty("after").GetProperty("supplier").ValueKind);
        var notes = row.GetProperty("redactions").EnumerateArray()
            .Select(note => (note.GetProperty("path").GetString(), note.GetProperty("reason").GetString())).ToArray();
        Assert.Contains(("after.password", "sensitive"), notes);
        Assert.Contains(("after.supplier.phone", "sensitive"), notes);
        Assert.Contains(notes, note => note.Item1!.StartsWith("relatedReferences[", StringComparison.Ordinal) && note.Item2 == "unrecognized");
    }

    [Fact]
    public async Task SecurityHistoryIsReadableOnlyWithSecurityPermissionAndShowsDenials()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        await AssertForbiddenAsync(viewer, Security);
        await AssertForbiddenAsync(manager, Security);

        var signIns = await GetAsync(admin, $"{Security}?actorId={viewer.Staff.Id}&action=auth.signIn.succeeded");
        var signIn = Assert.Single(signIns.GetProperty("items").EnumerateArray());
        AssertFields(signIn, [.. EventFields, "after", "approvalReference", "before", "redactions"]);
        AssertFields(signIn.GetProperty("actor"), ["displayName", "id", "username"]);
        Assert.Equal(viewer.Staff.Username, signIn.GetProperty("actor").GetProperty("username").GetString());
        Assert.Equal("staff_session", signIn.GetProperty("targetType").GetString());

        var denials = await GetAsync(admin, $"{Security}?actorId={viewer.Staff.Id}&action=authorization.denied");
        Assert.Equal(1, denials.GetProperty("totalCount").GetInt32());
        // Business events never appear in the security resource.
        Assert.Equal(0, (await GetAsync(admin, $"{Security}?action=PostStockReceipt")).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task SecurityDetailsExposeOnlyTheAuthorizationAllowlist()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        var target = Guid.NewGuid().ToString();
        await InsertSecurityEventAsync(target, DateTimeOffset.UtcNow,
            """{"isActive":true,"roleCodes":["STAFF_VIEWER"]}""",
            $$"""{"isActive":false,"roleCodes":["STAFF_VIEWER","FACTORY_MANAGER"],"passwordHash":"{{SyntheticSecret}}","note":"x"}""",
            $$"""{"approvalReference":"SYN-APPROVAL-1","recoveryCode":"{{SyntheticSecret}}"}""");

        using var response = await admin.Client.GetAsync($"{Security}?targetId={target}");
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(SyntheticSecret, text, StringComparison.Ordinal);
        var row = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray());
        Assert.True(row.GetProperty("before").GetProperty("isActive").GetBoolean());
        Assert.False(row.GetProperty("after").GetProperty("isActive").GetBoolean());
        Assert.Equal(new[] { "FACTORY_MANAGER", "STAFF_VIEWER" },
            row.GetProperty("after").GetProperty("roleCodes").EnumerateArray().Select(code => code.GetString()));
        Assert.Equal("SYN-APPROVAL-1", row.GetProperty("approvalReference").GetString());
        Assert.Equal(new[] { ("after.note", "unrecognized"), ("after.passwordHash", "sensitive"), ("related.recoveryCode", "sensitive") },
            row.GetProperty("redactions").EnumerateArray()
                .Select(note => (note.GetProperty("path").GetString()!, note.GetProperty("reason").GetString()!)).Order());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("actor").ValueKind);
    }

    [Fact]
    public async Task PagesNewestFirstAndAppliesExactFiltersAndHalfOpenTimeRange()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        var target = Guid.NewGuid().ToString();
        var start = new DateTimeOffset(2026, 1, 31, 8, 0, 0, TimeSpan.Zero);
        var times = new[] { start, start.AddSeconds(1), start.AddSeconds(2) };
        var ids = new List<Guid>();
        foreach (var time in times) ids.Add(await InsertSecurityEventAsync(target, time));

        var filter = $"{Security}?targetId={target}&targetType=staff_account";
        var first = await GetAsync(admin, filter + "&pageSize=2");
        Assert.Equal(3, first.GetProperty("totalCount").GetInt32());
        Assert.Equal(new[] { ids[2], ids[1] }, EventIds(first));
        Assert.Equal(new[] { ids[0] }, EventIds(await GetAsync(admin, filter + "&pageSize=2&page=2")));
        Assert.Equal(ids, EventIds(await GetAsync(admin, filter + "&sort=recordedAt&direction=asc")));
        Assert.Equal(ids.AsEnumerable().Reverse(), EventIds(await GetAsync(admin, filter + "&direction=desc")));

        string At(DateTimeOffset value) => Uri.EscapeDataString(TransportDates.FormatUtcTimestamp(value));
        Assert.Equal(new[] { ids[2], ids[1] }, EventIds(await GetAsync(admin, filter + $"&from={At(times[1])}")));
        Assert.Equal(new[] { ids[0] }, EventIds(await GetAsync(admin, filter + $"&to={At(times[1])}")));
        Assert.Equal(new[] { ids[1] }, EventIds(await GetAsync(admin, filter + $"&from={At(times[1])}&to={At(times[2])}")));
        Assert.Empty(EventIds(await GetAsync(admin, filter + "&action=auth.logout")));
        Assert.Empty(EventIds(await GetAsync(admin, filter + $"&actorId={Guid.NewGuid()}")));
        Assert.Empty(EventIds(await GetAsync(admin, $"{Security}?targetId={target}&targetType=staff_session")));
    }

    [Theory]
    [InlineData("?search=synthetic")]
    [InlineData("?sort=action")]
    [InlineData("?direction=sideways")]
    [InlineData("?page=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?page=100002&pageSize=1")]
    [InlineData("?actorId=not-a-uuid")]
    [InlineData("?actorId=11111111-1111-1111-1111-111111111111&actorId=22222222-2222-2222-2222-222222222222")]
    [InlineData("?action=has%20space")]
    [InlineData("?action=.leading")]
    [InlineData("?targetType=Staff_Account")]
    [InlineData("?targetId=%00")]
    [InlineData("?from=2026-01-31")]
    [InlineData("?from=2026-01-31T08:00:00%2B05:30")]
    [InlineData("?from=2026-01-31T08:00:00Z&to=2026-01-31T08:00:00Z")]
    [InlineData("?from=2026-01-31T09:00:00Z&to=2026-01-31T08:00:00Z")]
    [InlineData("?scope=business")]
    [InlineData("?operationReceiptId=11111111-1111-1111-1111-111111111111")]
    public async Task RejectsUnsupportedOrMalformedQueriesOnBothResources(string query)
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        foreach (var (actor, path) in new[] { (approver, Business), (admin, Security) })
        {
            using var response = await actor.Client.GetAsync(path + query);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "request.invalid");
        }
    }

    [Fact]
    public async Task RejectsOverlongExactFilters()
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        foreach (var query in new[] { "?action=a" + new string('b', 128), "?targetType=a" + new string('b', 64),
                     "?targetId=" + new string('x', 129) })
        {
            using var response = await admin.Client.GetAsync(Security + query);
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "request.invalid");
        }
    }

    [Theory]
    [InlineData(StaffRoles.StaffViewer)]
    [InlineData(StaffRoles.OperationalViewer)]
    [InlineData(StaffRoles.FactoryManager)]
    [InlineData(null)]
    public async Task DeniesBundlesWithoutEitherAuditPermission(string? role)
    {
        await using var host = database.CreateHost();
        using var staff = await SignInAsync(host, role!);
        foreach (var path in new[] { Business, Security, Business + "?page=0", Security + "?search=x" })
            await AssertForbiddenAsync(staff, path);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task HistoryCannotBeChangedThroughTheApi(string method)
    {
        await using var host = database.CreateHost();
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        const string history = "SELECT count(*) FROM control.audit_events WHERE action <> 'authorization.denied'";
        var before = await database.ReadScalarAsMigratorAsync<long>(history);
        foreach (var (actor, path) in new[] { (approver, Business), (admin, Security) })
        {
            // No mutation route exists; the deny-by-default policy refuses the framework's method-mismatch endpoint.
            using var response = await WriteAsync(actor, new HttpMethod(method), path, new { reason = "changed" });
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        }
        using var item = await WriteAsync(admin, new HttpMethod(method), $"{Security}/{Guid.NewGuid()}", new { reason = "changed" });
        Assert.Equal(HttpStatusCode.NotFound, item.StatusCode);
        Assert.Equal(before, await database.ReadScalarAsMigratorAsync<long>(history));
    }

    private async Task<Guid> InsertSecurityEventAsync(string target, DateTimeOffset at,
        string? before = null, string? after = null, string? related = null)
    {
        var id = Guid.NewGuid();
        await database.ExecuteAsMigratorAsync("""
            INSERT INTO control.audit_events
                (id, scope, action, target_type, target_id, recorded_at, before_data, after_data, related_refs)
            VALUES ($1, 'security', 'authorization.account.changed', 'staff_account', $2, $3, $4::jsonb, $5::jsonb, $6::jsonb)
            """, id, target, at, (object?)before ?? DBNull.Value, (object?)after ?? DBNull.Value, (object?)related ?? DBNull.Value);
        return id;
    }

    private static Guid[] EventIds(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();

    private static void AssertFields(JsonElement row, string[] fields) =>
        Assert.Equal(fields.Order(StringComparer.Ordinal), row.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

    private static async Task AssertForbiddenAsync(SignedIn actor, string path)
    {
        using var response = await actor.Client.GetAsync(path);
        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
    }
}

// Authentication must reject these requests before any database access is needed.
public sealed class AuditAnonymousTests
{
    [Theory]
    [InlineData("/api/v1/audit/business")]
    [InlineData("/api/v1/audit/security")]
    [InlineData("/api/v1/audit/security?page=0")]
    public async Task AnonymousRequestsCannotReadAuditHistory(string path)
    {
        await using var host = new InventoryTestHost("Development");
        using var client = CreateClient(host);
        using var response = await client.GetAsync(path);
        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "auth.required");
    }
}
