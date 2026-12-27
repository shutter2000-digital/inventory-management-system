using System.Net;
using System.Text;
using System.Text.Json;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Npgsql;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;
using static Inventory.IntegrationTests.SupplierCatalogueTests;

namespace Inventory.IntegrationTests;

public sealed class StockReceiptTests(AuthenticationDatabaseFixture database) : IClassFixture<AuthenticationDatabaseFixture>
{
    private const string Operations = OpeningTestSupport.Operations;
    private const HttpStatusCode Invalid = HttpStatusCode.UnprocessableEntity;
    private const HttpStatusCode Conflict = HttpStatusCode.Conflict;
    private const HttpStatusCode BadRequest = HttpStatusCode.BadRequest;

    [Fact]
    public async Task PostsExactQuantitiesAndKeepsOrderedHistoryAndOriginalReplay()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        var integer = await CreateItemAsync(manager, precision: 0);
        var fractional = await CreateItemAsync(manager);
        var batch = await EstablishAsync(manager, approver, OpeningLine(integer, "0"), OpeningLine(fractional, "10.125"));
        var supplier = Id(await CreateAsync(manager, Sample(Guid.NewGuid().ToString("N"))));
        var key = Guid.NewGuid();
        var delivery = Delivery(integer, "2") with
        {
            SupplierId = supplier, Notes = null,
            Lines = [new(integer.Material, "2"), new(fractional.Material, "0.125"), new(integer.Material, "3")]
        };
        var result = await PostResultAsync(manager, delivery, key);
        var posting = PostingId(result);
        Assert.Equal(key, result.GetProperty("operationId").GetGuid());
        Assert.EndsWith("Z", result.GetProperty("committedAt").GetString());
        Assert.All(new[] { "reservationEventIds", "dispositionIds", "affectedJobs" },
            field => Assert.Empty(result.GetProperty(field).EnumerateArray()));
        var balances = result.GetProperty("balances").EnumerateArray().ToDictionary(row => row.GetProperty("materialId").GetGuid());
        AssertBalance(balances[integer.Material], 5, "1", "2");
        AssertBalance(balances[fractional.Material], 10.250m, "2", "2");
        await AssertPositionAsync(database, integer, 5, opened: true, physical: 1, version: 2);
        await AssertPositionAsync(database, fractional, 10.250m, opened: true, physical: 2, version: 2);
        await AssertEvidenceAsync(database, batch, 2, 1, 1);
        await AssertCommittedAsync(database, key, 3);

        var history = await GetAsync(viewer, $"{Postings}/{posting}");
        Assert.Equal(supplier, history.GetProperty("supplierId").GetGuid());
        Assert.Equal(delivery.DeliveryReference, history.GetProperty("deliveryReference").GetString());
        Assert.Equal(JsonValueKind.Null, history.GetProperty("reason").ValueKind);
        Assert.Equal(manager.Staff.Id, Id(history.GetProperty("actor")));
        Assert.False(history.GetProperty("actor").TryGetProperty("username", out _));
        var movements = history.GetProperty("movements").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, movements.Select(row => row.GetProperty("lineNo").GetInt32()));
        Assert.Equal(new[] { 2m, 0.125m, 3m }, movements.Select(row => Quantity(row, "quantityDelta")));
        Assert.Equal(new[] { integer.Unit, fractional.Unit, integer.Unit }, movements.Select(row => row.GetProperty("baseUnitId").GetGuid()));
        Assert.Equal(result.GetProperty("movementIds").EnumerateArray().Select(id => id.GetGuid()), movements.Select(Id));
        var details = await GetAsync(viewer, $"{Movements}/{Id(movements[1])}");
        Assert.Equal(posting, PostingId(details));
        Assert.Equal("receipt", details.GetProperty("kind").GetString());
        Assert.Equal(delivery.DeliveryReference, details.GetProperty("reference").GetString());
        Assert.Equal(JsonValueKind.Null, details.GetProperty("jobId").ValueKind);
        var effective = history.GetProperty("effectiveDate").GetString();
        var filter = $"supplierId={supplier}&type=receipt&from={effective}&to={effective}&search={Uri.EscapeDataString(delivery.DeliveryReference)}";
        var page = await GetAsync(viewer, $"{Movements}?{filter}&pageSize=1&page=2");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(Id(movements[1]), Id(Assert.Single(Items(page))));
        var opening = Assert.Single(Items(await GetAsync(viewer, $"{Movements}?type=opening&materialId={fractional.Material}")));
        Assert.Equal(batch, opening.GetProperty("openingBatchId").GetGuid());
        Assert.Equal(10.125m, Quantity(opening, "quantityDelta"));
        Assert.Empty(Items(await GetAsync(viewer, $"{Movements}?type=opening&materialId={integer.Material}")));

        await WriteJsonAsync(manager, HttpMethod.Post, $"{Suppliers}/{supplier}/archive", ArchiveAt("0"), HttpStatusCode.OK);
        Assert.Equal(supplier, (await GetAsync(viewer, $"{Movements}/{Id(movements[0])}")).GetProperty("supplierId").GetGuid());
        var later = await PostResultAsync(approver, Delivery(fractional, "1.25"));
        Assert.Equal(11.500m, Quantity(Assert.Single(later.GetProperty("balances").EnumerateArray()), "onHand"));
        var laterHistory = await GetAsync(viewer, $"{Postings}/{PostingId(later)}");
        Assert.Equal("Synthetic delivery exception", laterHistory.GetProperty("reason").GetString());
        var scope = $"{Movements}?materialId={fractional.Material}";
        var expected = new[] { Id(opening), Id(movements[1]), Id(Assert.Single(laterHistory.GetProperty("movements").EnumerateArray())) };
        var first = await GetAsync(viewer, $"{scope}&pageSize=2");
        Assert.Equal(3, first.GetProperty("totalCount").GetInt32());
        Assert.Equal(expected.Reverse().Take(2), Items(first).Select(Id));
        Assert.Equal(expected, Items(await GetAsync(viewer, $"{scope}&direction=asc")).Select(Id));
        var pastEnd = await GetAsync(viewer, $"{scope}&pageSize=2&page=3");
        Assert.Empty(Items(pastEnd));
        Assert.Equal(3, pastEnd.GetProperty("totalCount").GetInt32());
        Assert.Equal(movements.Select(Id), Items(await GetAsync(viewer, $"{Movements}?{filter}")).Select(Id));
        var equivalent = delivery with { Lines = [delivery.Lines[0], new(fractional.Material, "0.125"), delivery.Lines[2]] };
        await using var restarted = database.CreateHost();
        using var renewed = await SignInAsync(restarted, StaffRoles.FactoryManager, manager.Staff);
        using var replay = await PostAsync(renewed, equivalent with { DeliveryReference = " " + delivery.DeliveryReference + " " }, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        Assert.Equal(result.GetRawText(), (await RequireJsonAsync(replay, HttpStatusCode.Created)).GetRawText());
        await AssertCommittedAsync(database, key, 3);
        var recovery = await GetAsync(renewed, Operations + key);
        Assert.Equal("PostStockReceipt", recovery.GetProperty("operation").GetString());
        Assert.Equal(result.GetProperty("resultReferences").GetRawText(), recovery.GetProperty("resultReferences").GetRawText());
        await AssertGetProblemAsync(approver, Operations + key, HttpStatusCode.NotFound, "resource.notFound");
        Assert.Empty(Items(await GetAsync(manager, $"{Movements}?jobId={Guid.NewGuid()}")));
        await AssertGetProblemAsync(manager, $"{Movements}?unsupportedFilter=1", BadRequest, "request.invalid");
        await AssertGetProblemAsync(manager, $"{Movements}?from=2026-06-02&to=2026-06-01", BadRequest, "request.invalid");
    }

    [Fact]
    public async Task InvalidReceiptsRollBackAndLeaveTheirOperationKeysUnresolved()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(manager);
        var integer = await CreateItemAsync(manager, precision: 0);
        var pending = await CreateItemAsync(manager);
        var syntheticOpening = await CreateItemAsync(manager);
        var archived = await CreateItemAsync(manager);
        var nearlyFull = await CreateItemAsync(manager, precision: 6);
        await EstablishAsync(manager, approver, OpeningLine(item, "0"), OpeningLine(integer, "0"),
            OpeningLine(nearlyFull, "999999999999.999998"));
        await database.SetSyntheticPositionAsync(syntheticOpening.Material, 0);
        await WriteJsonAsync(manager, HttpMethod.Post, $"/api/v1/materials/{archived.Material}/archive", ArchiveAt("0"), HttpStatusCode.OK);
        var supplier = Id(await CreateAsync(manager, Sample(Guid.NewGuid().ToString("N"))));
        await WriteJsonAsync(manager, HttpMethod.Post, $"{Suppliers}/{supplier}/archive", ArchiveAt("0"), HttpStatusCode.OK);
        var delivery = Delivery(item);
        var valid = delivery.Lines[0];
        var today = TransportDates.ColomboBusinessDate(DateTimeOffset.UtcNow);
        (object Input, HttpStatusCode Status, string Code, string? Field)[] cases =
        [
            (delivery with { Lines = [valid, new(Guid.NewGuid(), "1")] }, HttpStatusCode.NotFound, "resource.notFound", null),
            (delivery with { Lines = [valid, new(archived.Material, "1")] }, Conflict, "stock.materialInactive", "lines"),
            (delivery with { Lines = [valid, new(pending.Material, "1")] }, Conflict, "stock.openingRequired", "lines[1].materialId"),
            (delivery with { Lines = [valid, new(syntheticOpening.Material, "1")] }, Conflict, "stock.openingRequired", "lines[1].materialId"),
            (delivery with { SupplierId = supplier }, Conflict, "catalogue.inactive", "supplierId"),
            (delivery with { SupplierId = Guid.NewGuid() }, HttpStatusCode.NotFound, "resource.notFound", "supplierId"),
            (delivery with { DeliveryReference = "  " }, Invalid, "validation.failed", "deliveryReference"),
            (new { delivery.Lines, delivery.Notes }, BadRequest, "request.invalid", "body"),
            (delivery with { Notes = "  " }, Invalid, "validation.failed", "notes"),
            (delivery with { Lines = [] }, Invalid, "validation.failed", "lines"),
            (delivery with { Lines = Enumerable.Repeat(valid, 101).ToArray() }, Invalid, "validation.failed", "lines"),
            (delivery with { EffectiveDate = today.AddDays(-2) }, Invalid, "validation.failed", "effectiveDate"),
            (delivery with { EffectiveDate = today.AddDays(2) }, Invalid, "validation.failed", "effectiveDate"),
            (delivery with { Lines = [valid, new(item.Material, "0")] }, Invalid, "quantity.invalid", "lines[1].quantity"),
            (delivery with { Lines = [valid, new(item.Material, "-1")] }, Invalid, "quantity.invalid", "lines[1].quantity"),
            (delivery with { Lines = [valid, new(integer.Material, "1.0")] }, Invalid, "quantity.precision", "lines[1].quantity"),
            (delivery with { Lines = [valid, new(item.Material, "1e0")] }, BadRequest, "request.invalid", "body"),
            (delivery with { Lines = [valid, new(item.Material, "1000000000000")] }, BadRequest, "request.invalid", "body"),
            (delivery with { Lines = [valid, new(nearlyFull.Material, "0.000001"), new(nearlyFull.Material, "0.000001")] },
                Invalid, "quantity.invalid", "lines"),
            (new { delivery.DeliveryReference, delivery.Lines, delivery.Notes, ActorId = manager.Staff.Id },
                BadRequest, "request.invalid", "body"),
            (new { delivery.DeliveryReference, delivery.Notes, Lines = new[] { new { valid.MaterialId, Quantity = 1 } } },
                BadRequest, "request.invalid", "body"),
            (new { delivery.DeliveryReference, delivery.Notes, Lines = new[] { new { valid.MaterialId, valid.Quantity, BaseUnitId = item.Unit } } },
                BadRequest, "request.invalid", "body")
        ];
        foreach (var (input, status, code, field) in cases)
        {
            var key = Guid.NewGuid();
            using var response = await PostAsync(manager, input, key);
            await AssertProblemAsync(response, status, code);
            if (field is not null)
                Assert.Equal(field, Assert.Single((await ReadJsonAsync(response)).GetProperty("errors").EnumerateArray()).GetProperty("path").GetString());
            await AssertNoReceiptAsync(database, key);
            await AssertGetProblemAsync(manager, Operations + key, HttpStatusCode.NotFound, "resource.notFound");
        }

        using var oversized = new HttpRequestMessage(HttpMethod.Post, Receipts)
        {
            Content = new StringContent(JsonSerializer.Serialize(delivery with { Notes = new string('x', 131_072) }),
                Encoding.UTF8, "application/json")
        };
        oversized.Headers.Add("X-CSRF-Token", manager.Csrf);
        var oversizedKey = Guid.NewGuid();
        oversized.Headers.Add(IdempotentOperationContract.KeyHeader, oversizedKey.ToString());
        using var rejected = await manager.Client.SendAsync(oversized);
        await AssertProblemAsync(rejected, HttpStatusCode.RequestEntityTooLarge, "request.tooLarge");
        await AssertNoReceiptAsync(database, oversizedKey);
        await AssertPositionAsync(database, item, opened: true, version: 1);
        await AssertPositionAsync(database, nearlyFull, 999999999999.999998m, opened: true, physical: 1, version: 1);
        Assert.Empty(Items(await GetAsync(manager, $"{Movements}?materialId={item.Material}")));
    }

    [Fact]
    public async Task BalancesDistinguishOpeningAndThresholdStatesAndRestrictAvailabilityToActiveCodes()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var operational = await SignInAsync(host, StaffRoles.OperationalViewer);
        var setup = await CreateOptionsAsync(manager, 3);
        var code = setup.Prefix;
        var pending = await Create("a/%?", "0");
        var zero = await Create("b", "0");
        var below = await Create("c", "5");
        var unconfigured = await Create("d", null);
        var archived = await Create("e", "0");
        var above = await Create("f", "1");
        await EstablishAsync(manager, approver, OpeningLine(zero, "0"), OpeningLine(below, "2"),
            OpeningLine(unconfigured, "0"), OpeningLine(archived, "0"), OpeningLine(above, "2"));
        await WriteJsonAsync(manager, HttpMethod.Post, $"/api/v1/materials/{archived.Material}/archive", ArchiveAt("0"), HttpStatusCode.OK);

        var query = $"{Balances}?categoryId={setup.Category}";
        var all = Items(await GetAsync(viewer, $"{query}&sort=code")).ToDictionary(row => row.GetProperty("materialId").GetGuid());
        Assert.Equal("uninitialized", all[pending.Material].GetProperty("lowStockStatus").GetString());
        Assert.False(all[pending.Material].GetProperty("openingEstablished").GetBoolean());
        Assert.Equal("low", all[zero.Material].GetProperty("lowStockStatus").GetString());
        Assert.True(all[zero.Material].GetProperty("openingEstablished").GetBoolean());
        Assert.Equal(0m, Quantity(all[zero.Material], "lowStockThreshold"));
        Assert.Equal("low", all[below.Material].GetProperty("lowStockStatus").GetString());
        Assert.Equal("normal", all[above.Material].GetProperty("lowStockStatus").GetString());
        Assert.Equal("unconfigured", all[unconfigured.Material].GetProperty("lowStockStatus").GetString());
        Assert.Equal(JsonValueKind.Null, all[unconfigured.Material].GetProperty("lowStockThreshold").ValueKind);
        Assert.Equal("normal", all[archived.Material].GetProperty("lowStockStatus").GetString());
        Assert.False(all[archived.Material].GetProperty("active").GetBoolean());
        Assert.Equal(all[zero.Material].GetProperty("asOf").GetString(), all[above.Material].GetProperty("asOf").GetString());
        var low = $"{query}&active=true&openingStatus=established&lowStock=low&sort=name&pageSize=1";
        var sortedLow = new[] { zero.Material, below.Material }.Order().ToArray();
        for (var i = 0; i < sortedLow.Length; i++)
        {
            var page = await GetAsync(viewer, $"{low}&page={i + 1}");
            Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
            Assert.Equal(sortedLow[i], Assert.Single(Items(page)).GetProperty("materialId").GetGuid());
        }
        Assert.Equal(pending.Material, Assert.Single(Items(await GetAsync(viewer, $"{query}&openingStatus=pending&search={Uri.EscapeDataString("/%?")}")))
            .GetProperty("materialId").GetGuid());
        Assert.Equal(archived.Material, Assert.Single(Items(await GetAsync(viewer, $"{query}&active=false"))).GetProperty("materialId").GetGuid());
        var posted = await PostResultAsync(manager, Delivery(zero));
        AssertBalance(Assert.Single(posted.GetProperty("balances").EnumerateArray()), 1m, "1", "2");
        AssertBalance(await GetAsync(viewer, $"{Balances}/{zero.Material}"), 1m, "1", "2");
        Assert.Equal("normal", (await GetAsync(viewer, $"{Balances}/{zero.Material}")).GetProperty("lowStockStatus").GetString());

        var lookup = Stock + "/lookup?code=";
        var pendingRead = await GetAsync(operational, lookup + Uri.EscapeDataString($"{code}-a/%?".ToUpperInvariant()));
        Assert.Equal(new[] { "available", "code", "name", "unit" },
            pendingRead.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.Null, pendingRead.GetProperty("available").ValueKind);
        Assert.Equal(0m, Quantity(await GetAsync(operational, lookup + $"{code}-d"), "available"));
        Assert.Equal(1m, Quantity(await GetAsync(operational, lookup + $"{code}-b"), "available"));
        await AssertGetProblemAsync(operational, lookup + $"{code}-e", HttpStatusCode.NotFound, "resource.notFound");
        await AssertGetProblemAsync(operational, lookup + $"{code}-b&materialId={zero.Material}", BadRequest, "request.invalid");
        await AssertGetProblemAsync(operational, $"{Balances}?categoryId={setup.Category}", HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertGetProblemAsync(operational, $"{Balances}/{zero.Material}", HttpStatusCode.NotFound, "resource.notFound");
        await AssertGetProblemAsync(operational, $"{Postings}/{PostingId(posted)}", HttpStatusCode.Forbidden, "auth.forbidden");
        async Task<Item> Create(string suffix, string? threshold)
        {
            var material = await CreateMaterialAsync(manager,
                new MaterialWrite($"{code}-{suffix}", $"{code} panel", setup.Category, setup.Unit, 3, threshold));
            return new Item(Id(material), setup.Unit);
        }
    }

    [Fact]
    public async Task ReceiptPreservesAnExistingReservedQuantityAndUsesAvailableForLowStock()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var setup = await CreateOptionsAsync(manager, 2);
        var material = await CreateMaterialAsync(manager, new MaterialWrite($"{setup.Prefix}-reserved", "Synthetic reserved stock",
            setup.Category, setup.Unit, 2, LowStockThreshold: "10"));
        var item = new Item(Id(material), setup.Unit);
        await EstablishAsync(manager, approver, OpeningLine(item, "10"));
        // Set an isolated fixture value for the reservation projection before its workflows exist.
        await database.SetSyntheticPositionAsync(item.Material, 10, reserved: 2, revision: 1);
        var result = await PostResultAsync(manager, Delivery(item, "2"));
        foreach (var balance in new[] { Assert.Single(result.GetProperty("balances").EnumerateArray()),
            await GetAsync(manager, $"{Balances}/{item.Material}") })
        {
            Assert.Equal(12m, Quantity(balance, "onHand"));
            Assert.Equal(2m, Quantity(balance, "reserved"));
            Assert.Equal(10m, Quantity(balance, "available"));
            Assert.Equal("low", balance.GetProperty("lowStockStatus").GetString());
            Assert.Equal("2", balance.GetProperty("physicalVersion").GetString());
            Assert.Equal("2", balance.GetProperty("version").GetString());
        }
        var available = await GetAsync(manager, $"{Stock}/lookup?code={setup.Prefix}-reserved");
        Assert.Equal(10m, Quantity(available, "available"));
    }

    [Fact]
    public async Task ChecksCsrfCurrentPermissionsAndScopeForWritesReplayRecoveryAndHistory()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        using var viewer = await SignInAsync(host, StaffRoles.StaffViewer);
        using var admin = await SignInAsync(host, StaffRoles.SystemAdmin);
        using var anonymous = AuthenticationTests.CreateClient(host);
        var item = await CreateItemAsync(manager);
        await EstablishAsync(manager, approver, OpeningLine(item, "0"));
        var supplier = Id(await CreateAsync(manager, Sample(Guid.NewGuid().ToString("N"))));
        var request = Delivery(item) with { SupplierId = supplier, Notes = null };
        var key = Guid.NewGuid();
        using var signedOut = await anonymous.GetAsync(Balances);
        await AssertProblemAsync(signedOut, HttpStatusCode.Unauthorized, "auth.required");
        using var missingCsrf = await WriteAsync(manager, HttpMethod.Post, Receipts, request, key, useCsrf: false);
        using var invalidCsrf = await PostAsync(manager with { Csrf = "invalid" }, request, key);
        await AssertProblemAsync(missingCsrf, BadRequest, "csrf.invalid");
        await AssertProblemAsync(invalidCsrf, BadRequest, "csrf.invalid");
        using var missingKey = await WriteAsync(manager, HttpMethod.Post, Receipts, request, omitKey: true);
        using var invalidKey = await PostAsync(manager, request, Guid.Empty);
        await AssertProblemAsync(missingKey, BadRequest, "operation.keyRequired");
        await AssertProblemAsync(invalidKey, BadRequest, "operation.invalidKey");
        foreach (var actor in new[] { viewer, admin })
            await AssertWriteProblemAsync(actor, HttpMethod.Post, Receipts, request, HttpStatusCode.Forbidden, "auth.forbidden", key);
        await AssertGetProblemAsync(admin, Balances, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertGetProblemAsync(admin, Movements, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertNoReceiptAsync(database, key);
        var result = await PostResultAsync(manager, request, key);

        await ChangeStaffAsync(host, admin.Staff, async (users, user) =>
            Assert.True((await users.AddToRoleAsync(user, StaffRoles.StaffViewer)).Succeeded));
        using var combined = await SignInAsync(host, StaffRoles.SystemAdmin, admin.Staff);
        await GetAsync(combined, $"{Balances}/{item.Material}");
        await GetAsync(combined, $"{Postings}/{PostingId(result)}");
        await AssertWriteProblemAsync(combined, HttpMethod.Post, Receipts, request, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Receipts, request with { DeliveryReference = "Different document" },
            Conflict, "operation.keyConflict", key);
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Suppliers, Sample(Guid.NewGuid().ToString("N")),
            Conflict, "operation.keyConflict", key);

        await SetManagerGrantAsync(PermissionKeys.SuppliersRead, false);
        try
        {
            await AssertWriteProblemAsync(manager, HttpMethod.Post, Receipts, request, HttpStatusCode.Forbidden, "auth.forbidden", key);
            var historical = await GetAsync(manager, $"{Postings}/{PostingId(result)}");
            Assert.Equal(JsonValueKind.Null, historical.GetProperty("supplierId").ValueKind);
            Assert.Equal(JsonValueKind.Null, historical.GetProperty("deliveryReference").ValueKind);
            Assert.Equal(JsonValueKind.Null, historical.GetProperty("movements")[0].GetProperty("reference").ValueKind);
            await AssertGetProblemAsync(manager, $"{Movements}?supplierId={supplier}", HttpStatusCode.Forbidden, "auth.forbidden");
            await AssertGetProblemAsync(manager, $"{Movements}?search=Synthetic", HttpStatusCode.Forbidden, "auth.forbidden");
        }
        finally
        {
            await SetManagerGrantAsync(PermissionKeys.SuppliersRead, true);
        }

        await SetManagerGrantAsync(PermissionKeys.StockBalanceRead, false);
        try
        {
            await AssertWriteProblemAsync(manager, HttpMethod.Post, Receipts, request, HttpStatusCode.Forbidden, "auth.forbidden", key);
            await AssertGetProblemAsync(manager, Operations + key, HttpStatusCode.NotFound, "resource.notFound");
        }
        finally
        {
            await SetManagerGrantAsync(PermissionKeys.StockBalanceRead, true);
        }
        using var otherSession = await SignInAsync(host, StaffRoles.FactoryManager, manager.Staff);
        using var logout = await WriteAsync(otherSession, HttpMethod.Post, "/api/v1/auth/logout", null, omitKey: true);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var oldCookie = AuthenticationTests.CreateClient(host, handleCookies: false);
        oldCookie.DefaultRequestHeaders.Add("Cookie", otherSession.Cookie);
        using var revoked = await oldCookie.GetAsync($"{Balances}/{item.Material}");
        await AssertProblemAsync(revoked, HttpStatusCode.Unauthorized, "auth.required");
        await AssertPositionAsync(database, item, 1, opened: true, physical: 1, version: 2);
        await AssertCommittedAsync(database, key, 1);
    }

    [Fact]
    public async Task DatabaseEnforcesReceiptReferencesAndDurableOpeningWithoutChangingLegacyBalances()
    {
        await using var host = database.CreateHost();
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        var item = await CreateItemAsync(manager);
        await database.SetSyntheticPositionAsync(item.Material, 0);
        await using var connection = new NpgsqlConnection(database.Runtime);
        await connection.OpenAsync();

        await RejectedAsync("", "Synthetic exception", "ck_stock_postings_receipt_delivery");
        await RejectedAsync("Synthetic delivery", "", "ck_stock_postings_reason");
        await RejectedAsync("Synthetic delivery", "Synthetic exception", null);
        await AssertPositionAsync(database, item, opened: true);

        async Task RejectedAsync(string delivery, string notes, string? constraint)
        {
            var key = Guid.NewGuid();
            await using var transaction = await connection.BeginTransactionAsync();
            await using var command = new NpgsqlCommand("""
                INSERT INTO control.operation_receipts (id, actor_id, client_operation_id, action, payload_hash, hash_version, created_at)
                VALUES (@key, @actor, @key, 'PostStockReceipt', repeat('a', 64), 1, transaction_timestamp());
                INSERT INTO ims.stock_postings (id, operation_receipt_id, actor_id, kind, effective_date, recorded_at, delivery_reference, reason)
                VALUES (@key, @key, @actor, 'receipt', (transaction_timestamp() AT TIME ZONE 'Asia/Colombo')::date,
                    transaction_timestamp(), @reference, @notes);
                INSERT INTO ims.stock_movements (id, posting_id, line_no, material_id, base_unit_id, quantity_delta, kind, position_physical_version)
                VALUES (@key, @key, 1, @material, @unit, 1, 'receipt', 1);
                """, connection, transaction);
            command.Parameters.AddWithValue("key", key);
            command.Parameters.AddWithValue("actor", manager.Staff.Id);
            command.Parameters.AddWithValue("reference", delivery);
            command.Parameters.AddWithValue("notes", notes);
            command.Parameters.AddWithValue("material", item.Material);
            command.Parameters.AddWithValue("unit", item.Unit);
            var rejected = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.CheckViolation, rejected.SqlState);
            if (constraint is not null) Assert.Equal(constraint, rejected.ConstraintName);
            else Assert.Equal("A verified receipt requires approved opening evidence", rejected.MessageText);
            await transaction.RollbackAsync();
            await AssertNoReceiptAsync(database, key);
        }
    }

    [Fact]
    public async Task ValidatesSubmittedScaleBeforeReplayAndResolvesColomboDateOnlyOnFirstCommit()
    {
        var recorded = new DateTimeOffset(2026, 12, 3, 18, 29, 0, TimeSpan.Zero);
        var clock = new ReceiptClock(recorded.AddTicks(7));
        await using var host = database.CreateHost(clock);
        using var manager = await SignInAsync(host, StaffRoles.FactoryManager);
        using var approver = await SignInAsync(host, StaffRoles.ManagementApprover);
        var item = await CreateItemAsync(manager, precision: 2);
        await EstablishAsync(manager, approver, OpeningLine(item, "0"));
        var delivery = Delivery(item, "1");
        var key = Guid.NewGuid();
        using (var lost = await PostAsync(manager, delivery, key))
            Assert.Equal(HttpStatusCode.Created, lost.StatusCode);
        clock.Current = clock.Current.AddMinutes(2);
        var recovered = await GetAsync(manager, Operations + key);
        Assert.Equal(recorded, recovered.GetProperty("committedAt").GetDateTimeOffset());
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Receipts, delivery with { Lines = [new(item.Material, "1.000")] },
            Invalid, "quantity.precision", key);
        using var replay = await PostAsync(manager, delivery with { Lines = [new(item.Material, "1.00")] }, key);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues(IdempotentOperationContract.ReplayHeader)));
        var original = await RequireJsonAsync(replay, HttpStatusCode.Created);
        Assert.Equal(recorded, original.GetProperty("committedAt").GetDateTimeOffset());
        var posting = await GetAsync(manager, $"{Postings}/{PostingId(original)}");
        Assert.Equal("2026-12-03", posting.GetProperty("effectiveDate").GetString());
        await AssertWriteProblemAsync(manager, HttpMethod.Post, Receipts, delivery with { EffectiveDate = new DateOnly(2026, 12, 3) },
            Invalid, "validation.failed");
        var distinct = await PostResultAsync(approver, delivery, key);
        Assert.NotEqual(PostingId(original), PostingId(distinct));
        var today = await GetAsync(approver, $"{Postings}/{PostingId(distinct)}");
        Assert.Equal("2026-12-04", today.GetProperty("effectiveDate").GetString());
        await AssertPositionAsync(database, item, 2, opened: true, physical: 2, version: 3);
    }

    private static void AssertBalance(JsonElement value, decimal onHand, string physical, string version)
    {
        Assert.Equal(onHand, Quantity(value, "onHand"));
        Assert.Equal(onHand, Quantity(value, "available"));
        Assert.Equal(0m, Quantity(value, "reserved"));
        Assert.Equal(physical, value.GetProperty("physicalVersion").GetString());
        Assert.Equal(version, value.GetProperty("version").GetString());
        Assert.EndsWith("Z", value.GetProperty("asOf").GetString());
    }

    internal static async Task AssertGetProblemAsync(SignedIn actor, string url, HttpStatusCode status, string code)
    {
        using var reply = await actor.Client.GetAsync(url);
        await AssertProblemAsync(reply, status, code);
    }

    private Task SetManagerGrantAsync(string permission, bool enabled) => database.ExecuteAsMigratorAsync(enabled
        ? $"INSERT INTO identity.role_permissions (role_id, permission_key) SELECT id, '{permission}' FROM identity.roles WHERE code = 'FACTORY_MANAGER'"
        : $"DELETE FROM identity.role_permissions WHERE role_id = (SELECT id FROM identity.roles WHERE code = 'FACTORY_MANAGER') AND permission_key = '{permission}'");

    private sealed class ReceiptClock(DateTimeOffset current) : TimeProvider
    {
        internal DateTimeOffset Current { get; set; } = current;
        public override DateTimeOffset GetUtcNow() => Current;
    }
}
