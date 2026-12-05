using System.Globalization;
using System.Net;
using System.Text.Json;
using Xunit;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

internal static class StockReceiptTestSupport
{
    internal const string Stock = "/api/v1/stock";
    internal const string Receipts = Stock + "/receipts";
    internal const string Balances = Stock + "/balances";
    internal const string Movements = Stock + "/movements";
    internal const string Postings = Stock + "/postings";

    internal sealed record ReceiptLine(Guid MaterialId, string Quantity);
    internal sealed record ReceiptBody(string DeliveryReference, ReceiptLine[] Lines, string? Notes = "Synthetic delivery exception",
        Guid? SupplierId = null, DateOnly? EffectiveDate = null);

    internal static ReceiptBody Delivery(Item item, string quantity = "1") =>
        new("Synthetic delivery " + Guid.NewGuid().ToString("N"), [new ReceiptLine(item.Material, quantity)]);

    internal static Task<HttpResponseMessage> PostAsync(SignedIn actor, object input, Guid? key = null) =>
        WriteAsync(actor, HttpMethod.Post, Receipts, input, key);

    internal static async Task<JsonElement> PostResultAsync(SignedIn actor, ReceiptBody input, Guid? key = null)
    {
        using var reply = await PostAsync(actor, input, key);
        var result = await RequireJsonAsync(reply, HttpStatusCode.Created);
        Assert.Equal($"{Postings}/{PostingId(result)}", reply.Headers.Location?.OriginalString);
        return result;
    }

    internal static Guid PostingId(JsonElement body) => body.GetProperty("postingId").GetGuid();
    internal static JsonElement[] Items(JsonElement page) => page.GetProperty("items").EnumerateArray().ToArray();

    internal static decimal Quantity(JsonElement body, string field) =>
        decimal.Parse(body.GetProperty(field).GetString()!, CultureInfo.InvariantCulture);

    internal static async Task<Guid> EstablishAsync(SignedIn manager, SignedIn approver, params Line[] lines)
    {
        var id = Id(await CreateDraftAsync(manager, OpeningDraft(lines)));
        await SubmitAsync(manager, id);
        using var approval = await ApproveAsync(approver, id);
        await RequireJsonAsync(approval, HttpStatusCode.OK);
        return id;
    }

    internal static async Task AssertCommittedAsync(AuthenticationDatabaseFixture database, Guid operation, long lines)
    {
        var json = await database.ReadScalarAsMigratorAsync<string>("""
            SELECT jsonb_build_array(
                (SELECT count(*) FROM control.operation_receipts
                    WHERE client_operation_id = $1 AND committed_at IS NOT NULL AND action = 'PostStockReceipt'),
                (SELECT count(*) FROM control.audit_events AS audit JOIN control.operation_receipts AS receipt
                    ON audit.operation_receipt_id = receipt.id
                    WHERE receipt.client_operation_id = $1 AND audit.action = 'PostStockReceipt' AND audit.scope = 'business'),
                (SELECT count(*) FROM ims.stock_postings AS posting JOIN control.operation_receipts AS receipt
                    ON posting.operation_receipt_id = receipt.id WHERE receipt.client_operation_id = $1),
                (SELECT count(*) FROM ims.stock_movements AS line JOIN ims.stock_postings AS posting ON posting.id = line.posting_id
                    JOIN control.operation_receipts AS receipt ON posting.operation_receipt_id = receipt.id
                    WHERE receipt.client_operation_id = $1)
            )::text
            """, operation);
        using var evidence = JsonDocument.Parse(json);
        Assert.Equal(new[] { 1L, 1L, 1L, lines }, evidence.RootElement.EnumerateArray().Select(value => value.GetInt64()));
    }
}
