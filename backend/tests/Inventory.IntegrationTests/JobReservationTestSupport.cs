using System.Net;
using System.Text.Json;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Inventory.IntegrationTests.AuthenticationTests;
using static Inventory.IntegrationTests.CatalogueTests;
using static Inventory.IntegrationTests.JobDraftTestSupport;
using static Inventory.IntegrationTests.OpeningTestSupport;
using static Inventory.IntegrationTests.StockReceiptTestSupport;

namespace Inventory.IntegrationTests;

internal static class JobReservationTestSupport
{
    internal const string TestActivatePrefix = "/api/v1/test-jobs";
    internal const string ReallocatePath = "/api/v1/jobs/reservations/reallocate";

    internal sealed record ReserveLine(Guid RequirementId, Guid MaterialId, string Quantity, string? ExpectedStockVersion = null);
    internal sealed record ReserveBody(string ExpectedJobVersion, string ExpectedApprovedRevision, ReserveLine[] Lines, string? Reason = null);
    internal sealed record ReleaseLine(Guid ReservationId, Guid RequirementId, Guid MaterialId, string Quantity, string ExpectedReservationVersion);
    internal sealed record ReleaseBody(string ExpectedJobVersion, string Reason, ReleaseLine[] Lines);
    internal sealed record ReallocateLine(Guid SourceReservationId, Guid SourceRequirementId, Guid DestinationRequirementId,
        Guid MaterialId, string Quantity, string ExpectedSourceReservationVersion);
    internal sealed record ReallocateBody(Guid SourceJobId, string ExpectedSourceJobVersion,
        Guid DestinationJobId, string ExpectedDestinationJobVersion, string ExpectedDestinationApprovedRevision,
        string Reason, ReallocateLine[] Lines);
    internal sealed record ActivationLine(Guid RequirementId, Guid MaterialId, string RequiredQuantity,
        string ProposedAllocation, string ExpectedStockVersion);
    internal sealed record ActivationBody(string ExpectedJobVersion, string ExpectedRequirementRevision,
        string Reason, string SignOffReference, ActivationLine[] Allocations);

    internal static InventoryTestHost CreateActivationCandidateHost(AuthenticationDatabaseFixture database, TimeProvider? clock = null,
        Action<IServiceCollection>? configureServices = null) =>
        // Owner connection is used strictly inside isolated tests to verify the gated atomic activation candidate
        // while ims_runtime stays without job lifecycle or approval column write privileges pending Q-05 review.
        new("Development", database.Migration, timeProvider: clock,
            mapTestEndpoints: endpoints => endpoints.MapPost(TestActivatePrefix + "/{id}/activate", ExecuteCandidateAsync)
                .RequirePermissions(PermissionKeys.JobsActivate, PermissionKeys.JobsReserve, PermissionKeys.JobsRead),
            configureServices: services =>
            {
                services.AddScoped<JobActivationCandidate>();
                services.AddSingleton(JobActivationCandidate.Action);
                configureServices?.Invoke(services);
            });

    private static async Task<IResult> ExecuteCandidateAsync(HttpContext http, JobActivationCandidate candidate, CancellationToken ct)
    {
        if (!Guid.TryParseExact(http.Request.RouteValues["id"] as string, "D", out var id) || id == Guid.Empty)
            return ApiProblems.InvalidRequest(new ApiFieldError("id", ApiErrorCodes.InvalidRequest, "Supply a valid UUID."));
        var keys = http.Request.Headers[IdempotentOperationContract.KeyHeader];
        if (keys.Count == 0)
            return ApiProblems.Create(400, ApiErrorCodes.OperationKeyRequired, "Supply an Idempotency-Key header.");
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var key) || key == Guid.Empty)
            return ApiProblems.Create(400, ApiErrorCodes.InvalidOperationKey, "Supply one nonempty operation UUID.");
        var request = await http.Request.ReadFromJsonAsync<ActivationBody>(ct);
        if (request is null || request.Allocations is null || request.Allocations.Any(line => line is null))
            return ApiProblems.InvalidRequest(new ApiFieldError("allocations", ApiErrorCodes.InvalidRequest, "Supply allocation lines."));
        if (!RevisionString.TryParse(request.ExpectedJobVersion, out var jobVer)
            || !RevisionString.TryParse(request.ExpectedRequirementRevision, out var reqRev))
            return ApiProblems.InvalidRequest(new ApiFieldError("expectedJobVersion", ApiErrorCodes.InvalidRequest, "Supply valid revision tokens."));

        var lines = new ActivationAllocationLineInput[request.Allocations.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            var item = request.Allocations[i];
            if (!DecimalString.TryParse(item.RequiredQuantity, out var required)
                || !DecimalString.TryParse(item.ProposedAllocation, out var proposed)
                || !RevisionString.TryParse(item.ExpectedStockVersion, out var stockVer))
                return ApiProblems.InvalidRequest(new ApiFieldError($"allocations[{i}]", ApiErrorCodes.InvalidRequest, "Supply exact decimal and revision strings."));
            lines[i] = new ActivationAllocationLineInput(item.RequirementId, item.MaterialId, required.Value, proposed.Value, stockVer.Value);
        }

        var result = await candidate.ActivateAsync(key, id,
            new ActivateJobInput(jobVer.Value, reqRev.Value, request.Reason, request.SignOffReference, lines), ct);
        if (result.Failure is { } error)
        {
            return ApiProblems.Create(error.Status, error.Code, error.Title,
                errors: error.Field is null ? null : [new ApiFieldError(error.Field, error.Code, error.Title)]);
        }
        var outcome = result.Outcome!;
        var view = outcome.Body;
        if (result.Replayed) http.Response.Headers[IdempotentOperationContract.ReplayHeader] = "true";
        return Results.Ok(new
        {
            operationId = key,
            committedAt = result.CommittedAt!.Value,
            reviewedDraftRevision = view.ReviewedDraftRevision.ToString(),
            effectiveDate = view.EffectiveDate,
            reason = view.Reason,
            signOffReference = view.SignOffReference,
            approvedBy = view.ApprovedBy,
            approvedAt = view.ApprovedAt,
            job = new
            {
                id = view.Job.Job.Id,
                status = view.Job.Job.Status.ToString().ToLowerInvariant(),
                version = view.Job.Job.Version.ToString(),
                currentRequirementRevision = view.Job.Job.CurrentRequirementRevision.ToString(),
                originalApprovedRevision = view.Job.Job.OriginalApprovedRevision?.ToString(),
                currentApprovedRevision = view.Job.Job.CurrentApprovedRevision?.ToString(),
            },
            allocations = view.Allocations.Select(line => new
            {
                requirementId = line.RequirementId,
                materialId = line.MaterialId,
                baseUnitId = line.BaseUnitId,
                unitSymbol = line.UnitSymbol,
                quantityPrecision = line.QuantityPrecision,
                requiredQuantity = new DecimalString(line.RequiredQuantity).ToString(),
                allocatedQuantity = new DecimalString(line.AllocatedQuantity).ToString(),
                shortage = new DecimalString(line.Shortage).ToString(),
                reservationId = line.ReservationId,
                eventId = line.EventId,
                positionVersion = line.PositionVersion.ToString(),
                positionPhysicalVersion = line.PositionPhysicalVersion.ToString()
            }).ToArray(),
            resultReferences = view.ResultReferences
        });
    }

    internal static Task<HttpResponseMessage> CallCandidateActivateAsync(SignedIn actor, Guid jobId, ActivationBody body, Guid? key = null) =>
        WriteAsync(actor, HttpMethod.Post, $"{TestActivatePrefix}/{jobId}/activate", body, key);

    internal static async Task<JsonElement> PreviewAsync(SignedIn actor, Guid jobId) =>
        await GetAsync(actor, $"{Jobs}/{jobId}/allocation-plan");

    internal static ActivationBody BuildPlanFromPreview(JsonElement preview, Func<JsonElement, string>? overrideProposed = null,
        string reason = "Synthetic Factory Manager BOM sign-off", string signOffReference = "SYN-FM-001")
    {
        var lines = preview.GetProperty("lines").EnumerateArray().Select(line => new ActivationLine(
            line.GetProperty("requirementId").GetGuid(),
            line.GetProperty("material").GetProperty("materialId").GetGuid(),
            line.GetProperty("requiredQuantity").GetString()!,
            overrideProposed is null ? line.GetProperty("proposedAllocation").GetString()! : overrideProposed(line),
            line.GetProperty("stockVersion").GetString()!)).ToArray();

        return new ActivationBody(
            preview.GetProperty("jobVersion").GetString()!,
            preview.GetProperty("requirementRevision").GetString()!,
            reason,
            signOffReference,
            lines);
    }

    internal static async Task<JsonElement> ActivateFromPreviewAsync(SignedIn candidateActor, Guid jobId,
        Func<JsonElement, string>? overrideProposed = null, Guid? key = null,
        string reason = "Synthetic Factory Manager BOM sign-off", string signOffReference = "SYN-FM-001")
    {
        var preview = await PreviewAsync(candidateActor, jobId);
        var plan = BuildPlanFromPreview(preview, overrideProposed, reason, signOffReference);
        using var response = await CallCandidateActivateAsync(candidateActor, jobId, plan, key);
        return await RequireJsonAsync(response, HttpStatusCode.OK);
    }

    internal static Task<HttpResponseMessage> ReserveAsync(SignedIn actor, Guid jobId, object body, Guid? key = null, bool omitKey = false) =>
        WriteAsync(actor, HttpMethod.Post, $"{Jobs}/{jobId}/reservations", body, key, omitKey: omitKey);

    internal static async Task<JsonElement> ReserveOkAsync(SignedIn actor, Guid jobId, ReserveBody body, Guid? key = null)
    {
        using var response = await ReserveAsync(actor, jobId, body, key);
        var json = await RequireJsonAsync(response, HttpStatusCode.Created);
        Assert.Equal($"{Jobs}/{jobId}/reservations", response.Headers.Location?.OriginalString);
        return json;
    }

    internal static Task<HttpResponseMessage> ReleaseAsync(SignedIn actor, Guid jobId, object body, Guid? key = null, bool omitKey = false) =>
        WriteAsync(actor, HttpMethod.Post, $"{Jobs}/{jobId}/reservations/release", body, key, omitKey: omitKey);

    internal static async Task<JsonElement> ReleaseOkAsync(SignedIn actor, Guid jobId, ReleaseBody body, Guid? key = null)
    {
        using var response = await ReleaseAsync(actor, jobId, body, key);
        return await RequireJsonAsync(response, HttpStatusCode.OK);
    }

    internal static Task<HttpResponseMessage> ReallocateAsync(SignedIn actor, object body, Guid? key = null, bool omitKey = false) =>
        WriteAsync(actor, HttpMethod.Post, ReallocatePath, body, key, omitKey: omitKey);

    internal static async Task<JsonElement> ReallocateOkAsync(SignedIn actor, ReallocateBody body, Guid? key = null)
    {
        using var response = await ReallocateAsync(actor, body, key);
        return await RequireJsonAsync(response, HttpStatusCode.OK);
    }

    internal static async Task<JsonElement> ReadReservationsAsync(SignedIn actor, Guid jobId, string query = "") =>
        await GetAsync(actor, $"{Jobs}/{jobId}/reservations{query}");

    internal static async Task<JsonElement> ReadEventsAsync(SignedIn actor, Guid jobId, Guid reservationId, string query = "") =>
        await GetAsync(actor, $"{Jobs}/{jobId}/reservations/{reservationId}/events{query}");

    internal static async Task AssertReconciledAsync(AuthenticationDatabaseFixture database, Guid materialId,
        decimal onHand, decimal reserved, long physicalVersion, long version)
    {
        var raw = await database.ReadScalarAsMigratorAsync<string>("""
            SELECT jsonb_build_object(
                'onHand', p.on_hand,
                'reserved', p.reserved,
                'available', p.on_hand - p.reserved,
                'physicalVersion', p.physical_version,
                'version', p.version,
                'sumRemaining', coalesce((SELECT sum(r.remaining_quantity) FROM ims.reservations r WHERE r.material_id = p.material_id), 0),
                'allEventsReconcile', NOT EXISTS (
                    SELECT 1 FROM ims.reservations r
                    WHERE r.material_id = p.material_id
                      AND r.remaining_quantity <> r.allocated_quantity - coalesce(
                          (SELECT sum(e.quantity) FROM ims.reservation_events e WHERE e.reservation_id = r.id AND e.kind = 'released'), 0)
                )
            )::text
            FROM ims.stock_positions p WHERE p.material_id = $1
            """, materialId);

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        Assert.Equal(onHand, root.GetProperty("onHand").GetDecimal());
        Assert.Equal(reserved, root.GetProperty("reserved").GetDecimal());
        Assert.Equal(onHand - reserved, root.GetProperty("available").GetDecimal());
        Assert.Equal(physicalVersion, root.GetProperty("physicalVersion").GetInt64());
        Assert.Equal(version, root.GetProperty("version").GetInt64());
        Assert.Equal(reserved, root.GetProperty("sumRemaining").GetDecimal());
        Assert.True(root.GetProperty("allEventsReconcile").GetBoolean());
    }

    internal static async Task AssertReservationOperationEvidenceAsync(AuthenticationDatabaseFixture database, Guid key,
        Guid targetJobId, string action, int expectedEventCount, string? expectedReason)
    {
        Assert.True(await database.ReadScalarAsMigratorAsync<bool>("""
            SELECT EXISTS (
                SELECT 1
                FROM control.operation_receipts r
                JOIN control.audit_events a ON a.operation_receipt_id = r.id
                WHERE r.client_operation_id = $1
                  AND r.action = $3
                  AND r.committed_at IS NOT NULL
                  AND a.scope = 'business'
                  AND a.action = $3
                  AND a.target_type = 'job'
                  AND a.target_id = $2::text
                  AND a.actor_id = r.actor_id
                  AND a.reason IS NOT DISTINCT FROM NULLIF($5::text, '')
                  AND (SELECT count(*) FROM ims.reservation_events e WHERE e.operation_receipt_id = r.id) = $4
                  AND NOT EXISTS (SELECT 1 FROM ims.stock_postings p WHERE p.operation_receipt_id = r.id)
                  AND NOT EXISTS (
                      SELECT 1 FROM ims.reservation_events e
                      WHERE e.operation_receipt_id = r.id
                        AND e.effective_date <> (e.recorded_at AT TIME ZONE 'Asia/Colombo')::date
                  )
            )
            """, key, targetJobId, action, expectedEventCount, expectedReason ?? ""));
    }

    internal static async Task<Item> EstablishWithReceiptAsync(SignedIn manager, SignedIn approver, int precision,
        string openingQty, string? receiptQty = null, string? threshold = null)
    {
        var setup = await CreateOptionsAsync(manager, precision);
        var created = await CreateMaterialAsync(manager, new MaterialWrite($"{setup.Prefix}-m", "Synthetic material",
            setup.Category, setup.Unit, precision, LowStockThreshold: threshold));
        var item = new Item(Id(created), setup.Unit);
        await EstablishAsync(manager, approver, OpeningLine(item, openingQty));
        if (receiptQty is not null)
            await PostResultAsync(manager, Delivery(item, receiptQty));
        return item;
    }
}
