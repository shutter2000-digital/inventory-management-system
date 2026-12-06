using System.Net;
using System.Text.Json;
using Xunit;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.OpeningTestSupport;

namespace Inventory.IntegrationTests;

internal static class JobDraftTestSupport
{
    internal const string Jobs = "/api/v1/jobs";
    internal sealed record DraftLine(Guid MaterialId, string RequiredQuantity);
    internal sealed record Draft(string JobCardReference, string Title, DraftLine[] Requirements);
    internal sealed record Edit(string RequiredQuantity, string ExpectedJobVersion, string? ExpectedRequirementVersion,
        string Reason = "Synthetic revised dimensions");

    internal static Draft NewDraft(params DraftLine[] requirements) =>
        new($"JOB-DEMO-{Guid.NewGuid():N}", "Synthetic fabrication exercise", requirements);

    internal static string Revision(Guid jobId, int revision) => $"{Jobs}/{jobId}/requirement-revisions/{revision}";

    internal static Task<HttpResponseMessage> CreateAsync(SignedIn actor, object draft, Guid? key = null) =>
        WriteAsync(actor, HttpMethod.Post, Jobs, draft, key);

    internal static async Task<JsonElement> CreateDraftAsync(SignedIn actor, Draft draft, Guid? key = null)
    {
        using var response = await CreateAsync(actor, draft, key);
        var result = await RequireJsonAsync(response, HttpStatusCode.Created);
        Assert.Equal($"{Jobs}/{JobId(result)}", response.Headers.Location?.OriginalString);
        return result;
    }

    internal static Task<HttpResponseMessage> EditAsync(SignedIn actor, Guid jobId, Guid materialId, Edit edit, Guid? key = null) =>
        WriteAsync(actor, HttpMethod.Put, $"{Jobs}/{jobId}/requirements/{materialId}", edit, key);

    internal static JsonElement Summary(JsonElement body) => body.GetProperty("job");
    internal static Guid JobId(JsonElement body) => Id(Summary(body));
    internal static JsonElement Snapshot(JsonElement body) => body.GetProperty("requirementRevision");

    internal static JsonElement LineFor(JsonElement snapshot, Guid materialId) =>
        Assert.Single(snapshot.GetProperty("lines").EnumerateArray(),
            line => line.GetProperty("material").GetProperty("materialId").GetGuid() == materialId);

    internal static async Task AssertJobEvidenceAsync(AuthenticationDatabaseFixture database, Guid key, Guid jobId,
        string action, string? reason)
    {
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM ims.job_requirement_revisions AS revision
                JOIN control.operation_receipts AS receipt ON receipt.id = revision.operation_receipt_id
                JOIN control.audit_events AS event ON event.operation_receipt_id = receipt.id
                WHERE receipt.client_operation_id = $1 AND revision.job_id = $2 AND receipt.action = $3
                AND event.action = receipt.action AND event.scope = 'business' AND event.target_type = 'job'
                AND event.target_id = $2::text AND event.actor_id = revision.created_by
                AND event.recorded_at = revision.created_at AND event.reason IS NOT DISTINCT FROM NULLIF($4::text, '')
                AND (event.after_data->>'revision')::bigint = revision.revision AND receipt.committed_at IS NOT NULL)
            """, key, jobId, action, reason ?? ""));
    }
}
