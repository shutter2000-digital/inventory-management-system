using System.Net;
using System.Text.Json;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

internal static class JobClosureTestSupport
{
    internal sealed record CompletionBody(string ExpectedJobVersion, string ExpectedApprovedRevision,
        string ReviewToken, string Reason = "Verified installation and customer handover",
        bool InstallationConfirmed = true, bool CustomerHandoverConfirmed = true,
        bool MaterialReconciliationConfirmed = true, string SupervisorConfirmation = "Supervisor confirmed handover in the site log",
        string? ExternalHandoverReference = null);

    internal sealed record CancellationBody(string ExpectedJobVersion, string ReviewToken,
        string Reason = "Customer confirmed cancellation", string? ExpectedApprovedRevision = null);

    internal static Task<JsonElement> ReadinessAsync(SignedIn actor, Guid job) => GetAsync(actor, $"{Jobs}/{job}/readiness");

    internal static CompletionBody CompleteFrom(JsonElement readiness) =>
        new(readiness.GetProperty("jobVersion").GetString()!, readiness.GetProperty("currentApprovedRevision").GetString() ?? "1",
            readiness.GetProperty("reviewToken").GetString()!);

    internal static CancellationBody CancelFrom(JsonElement readiness) =>
        new(readiness.GetProperty("jobVersion").GetString()!, readiness.GetProperty("reviewToken").GetString()!,
            ExpectedApprovedRevision: readiness.GetProperty("currentApprovedRevision").GetString());

    internal static Task<HttpResponseMessage> CloseAsync(SignedIn actor, Guid job, string action, object body,
        Guid? key = null, bool omitKey = false) => WriteAsync(actor, HttpMethod.Post, $"{Jobs}/{job}/{action}", body, key, omitKey: omitKey);

    internal static async Task<JsonElement> CloseOkAsync(SignedIn actor, Guid job, string action, object body, Guid? key = null)
    {
        using var response = await CloseAsync(actor, job, action, body, key);
        return await RequireJsonAsync(response, HttpStatusCode.OK);
    }
}
