using System.Net;
using System.Text.Json;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;

namespace Inventory.IntegrationTests;

internal static class OpeningTestSupport
{
    internal const string Batches = "/api/v1/opening/batches";
    internal const string Operations = "/api/v1/operations/";
    internal static readonly DateOnly ObservationDate = new(2026, 6, 10);

    internal sealed record Item(Guid Material, Guid Unit);
    internal sealed record Line(Guid MaterialId, Guid BaseUnitId, string Quantity, string? SourceRowReference = null);
    internal sealed record Draft(DateOnly BaselineDate, string SourceReference, IReadOnlyList<Line> Lines);

    internal static async Task<Item> CreateItemAsync(SignedIn staff, int precision = 3)
    {
        var setup = await CreateOptionsAsync(staff, precision);
        var row = await CreateMaterialAsync(staff, new MaterialWrite($"{setup.Prefix}-opening", "Synthetic opening material",
            setup.Category, setup.Unit, precision));
        return new Item(Id(row), setup.Unit);
    }

    internal static Line OpeningLine(Item item, string quantity) => new(item.Material, item.Unit, quantity, "Synthetic row");
    internal static Draft OpeningDraft(params Line[] lines) => new(ObservationDate, "Synthetic count sheet", lines);

    internal static async Task<JsonElement> CreateDraftAsync(SignedIn preparer, Draft draft, Guid? key = null)
    {
        using var reply = await WriteAsync(preparer, HttpMethod.Post, Batches, draft, key);
        var result = await RequireJsonAsync(reply, HttpStatusCode.Created);
        Assert.Equal(Batches + "/" + Id(result), reply.Headers.Location?.OriginalString);
        return result;
    }

    internal static async Task<JsonElement> SubmitAsync(SignedIn preparer, Guid id, string revision = "0")
    {
        using var reply = await CommandAsync(preparer, id, "submit", new { expectedVersion = revision });
        return await RequireJsonAsync(reply, HttpStatusCode.OK);
    }

    internal static Task<HttpResponseMessage> ApproveAsync(SignedIn approver, Guid id, Guid? key = null, string revision = "1") =>
        CommandAsync(approver, id, "approve", Approval(revision), key);

    internal static object Approval(string revision = "1") =>
        new { expectedVersion = revision, reason = "Synthetic physical count checked", signOffReference = "Synthetic sign-off #1" };

    internal static Task<HttpResponseMessage> CommandAsync(SignedIn actor, Guid id, string verb, object body, Guid? key = null) =>
        WriteAsync(actor, HttpMethod.Post, $"{Batches}/{id}/{verb}", body, key);

    internal static async Task<JsonElement> ReadBatchAsync(SignedIn actor, Guid id)
    {
        using var response = await actor.Client.GetAsync(Batches + "/" + id);
        return await RequireJsonAsync(response, HttpStatusCode.OK);
    }

    internal static async Task<JsonElement> RequireJsonAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await ReadJsonAsync(response);
    }

    internal static async Task AssertPositionAsync(AuthenticationDatabaseFixture database, Item item, decimal quantity = 0,
        bool opened = false, long physical = 0, long version = 0)
    {
        var json = await database.ReadScalarAsMigratorAsync<string>("""
            SELECT jsonb_build_array(on_hand, reserved, opening_established, physical_version, version)::text
            FROM ims.stock_positions WHERE material_id = $1
            """, item.Material);
        using var snapshot = JsonDocument.Parse(json);
        var values = snapshot.RootElement;
        Assert.Equal(quantity, values[0].GetDecimal());
        Assert.Equal(0m, values[1].GetDecimal());
        Assert.Equal(opened, values[2].GetBoolean());
        Assert.Equal(physical, values[3].GetInt64());
        Assert.Equal(version, values[4].GetInt64());
    }

    internal static async Task AssertEvidenceAsync(AuthenticationDatabaseFixture database, Guid batch, long establishments, long postings, long movements)
    {
        var json = await database.ReadScalarAsMigratorAsync<string>("""
            SELECT jsonb_build_array(
                (SELECT count(*) FROM ims.opening_establishments AS event
                    JOIN ims.opening_lines AS line ON line.id = event.opening_line_id WHERE line.batch_id = $1),
                (SELECT count(*) FROM ims.stock_postings WHERE opening_batch_id = $1),
                (SELECT count(*) FROM ims.stock_movements AS movement
                    JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id WHERE posting.opening_batch_id = $1)
            )::text
            """, batch);
        using var evidence = JsonDocument.Parse(json);
        Assert.Equal(new[] { establishments, postings, movements }, evidence.RootElement.EnumerateArray().Select(value => value.GetInt64()));
    }

    internal static async Task AssertNoReceiptAsync(AuthenticationDatabaseFixture database, Guid id)
    {
        Assert.Equal(0L, await database.ReadScalarAsMigratorAsync<long>(
            "SELECT count(*) FROM control.operation_receipts WHERE client_operation_id = $1", id));
    }
}
