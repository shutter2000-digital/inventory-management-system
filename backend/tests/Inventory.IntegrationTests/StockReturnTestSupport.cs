using System.Net;
using System.Text.Json;
using Xunit;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.JobReservationTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockIssueTests;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

internal static class StockReturnTestSupport
{
    internal const string Returns = Stock + "/returns";

    internal sealed record ReturnLine(Guid IssueMovementId, string Quantity, string Reason = "Verified reusable material");
    internal sealed record ReturnBody(ReturnLine[] Lines, DateOnly? EffectiveDate = null);

    internal static Task<HttpResponseMessage> PostReturnAsync(SignedIn actor, object body, Guid? key = null, bool omitKey = false) =>
        WriteAsync(actor, HttpMethod.Post, Returns, body, key, omitKey: omitKey);

    internal static async Task<JsonElement> ReturnOkAsync(SignedIn actor, ReturnBody body, Guid? key = null)
    {
        using var response = await PostReturnAsync(actor, body, key);
        var result = await RequireJsonAsync(response, HttpStatusCode.Created);
        Assert.Equal($"{Postings}/{PostingId(result)}", response.Headers.Location?.OriginalString);
        return result;
    }

    internal static Guid IssueId(JsonElement issue) =>
        Assert.Single(issue.GetProperty("movementIds").EnumerateArray()).GetGuid();

    internal static string History(Guid issueId) => $"{Issues}/{issueId}/dispositions";

    internal static async Task<(Guid Job, Guid Requirement)> ActivateWithoutAllocationsAsync(SignedIn manager, Item material, string quantity)
    {
        var draft = await CreateDraftAsync(manager, NewDraft(new DraftLine(material.Material, quantity)));
        var job = JobId(draft);
        await ActivateFromPreviewAsync(manager, job, signOffReference: null);
        return (job, Id(LineFor(Snapshot(draft), material.Material)));
    }

    internal static Guid ReservationId(JsonElement result) =>
        Assert.Single(result.GetProperty("reservations").EnumerateArray()).GetProperty("reservationId").GetGuid();

    internal static async Task<JsonElement> RequirementAsync(SignedIn actor, Guid jobId) =>
        Assert.Single((await ReadReservationsAsync(actor, jobId)).GetProperty("requirements").EnumerateArray());
}
