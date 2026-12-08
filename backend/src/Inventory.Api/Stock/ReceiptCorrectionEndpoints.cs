using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Microsoft.OpenApi;

namespace Inventory.Api.Stock;

internal static class ReceiptCorrectionEndpoints
{
    private static readonly Dictionary<string, Func<string, bool>> Filters = new(StringComparer.Ordinal)
    {
        ["scope"] = value => value is "mine" or "review",
        ["status"] = value => value is "pending" or "posted" or "rejected"
    };

    internal static void MapReceiptCorrections(this RouteGroupBuilder stock)
    {
        var group = stock.MapGroup("/corrections");
        group.MapGet("/targets/movements/{movementId}", TargetAsync).WithName("GetReceiptCorrectionTarget")
            .RequireAnyPermission(PermissionKeys.StockCorrectionRequest, PermissionKeys.StockCorrectionApprove)
            .DescribeStockDetail<ReceiptCorrectionTargetDto>("movementId");
        group.MapGet("/{id}", DetailAsync).WithName("GetCorrectionRequest")
            .RequireAnyPermission(PermissionKeys.StockCorrectionRequest, PermissionKeys.StockCorrectionApprove)
            .DescribeStockDetail<ReceiptCorrectionDto>("id");
        group.MapGet("", ListAsync).WithName("ListCorrectionRequests")
            .RequireAnyPermission(PermissionKeys.StockCorrectionRequest, PermissionKeys.StockCorrectionApprove)
            .Produces<PageResponse<ReceiptCorrectionSummaryDto>>().ProducesApiProblems(400, 401, 403)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new OpenApiParameter { Name = "page", In = ParameterLocation.Query,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1" } });
                operation.Parameters.Add(new OpenApiParameter { Name = "pageSize", In = ParameterLocation.Query,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100" } });
                operation.Parameters.Add(new OpenApiParameter { Name = "scope", In = ParameterLocation.Query, Schema = StockOpenApi.Choices("mine", "review") });
                operation.Parameters.Add(new OpenApiParameter { Name = "status", In = ParameterLocation.Query, Schema = StockOpenApi.Choices("pending", "posted", "rejected") });
                return Task.CompletedTask;
            });
        MapMutation<ReceiptCorrectionCreateDto>(group, "", ReceiptCorrections.Create, SubmitAsync);
        MapMutation<ApproveStockControlRequest>(group, "/{id}/approve", ReceiptCorrections.Approve,
            (service, key, id, input, ct) => service.DecideAsync(key, id, input.ExpectedVersion.Value, input.ReviewToken, input.Reason, true, ct));
        MapMutation<RejectStockControlRequest>(group, "/{id}/reject", ReceiptCorrections.Reject,
            (service, key, id, input, ct) => service.DecideAsync(key, id, input.ExpectedVersion.Value, null, input.Reason, false, ct));
    }

    private static async Task<IResult> TargetAsync(string movementId, ReceiptCorrections service, CancellationToken ct)
    {
        if (service.ReadAccess != AccessDecision.Allowed) return Denied(service.ReadAccess);
        if (!BusinessMutationTransport.TryUuid(movementId, out var id)) return BusinessMutationTransport.InvalidId();
        return await service.ReadTargetAsync(id, ct) is { } row
            ? Results.Ok(ReceiptCorrectionTargetDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> DetailAsync(string id, ReceiptCorrections service, CancellationToken ct)
    {
        if (service.ReadAccess != AccessDecision.Allowed) return Denied(service.ReadAccess);
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        return await service.ReadAsync(key, ct) is { } row ? Results.Ok(ReceiptCorrectionDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> ListAsync(HttpContext http, ReceiptCorrections service, CancellationToken ct)
    {
        if (service.ReadAccess != AccessDecision.Allowed) return Denied(service.ReadAccess);
        if (!ListQuery.TryRead(http.Request.Query, new HashSet<string>(StringComparer.Ordinal), Filters, out var page, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (http.Request.Query.Keys.Any(key => key is "search" or "sort" or "direction"))
            return StockQueries.Invalid("sort", "Corrections are ordered by submission time.");
        var review = page!.Filters.GetValueOrDefault("scope") == "review";
        var access = service.ListAccess(review);
        if (access != AccessDecision.Allowed) return Denied(access);
        var rows = await service.ListAsync(review, page.Filters.GetValueOrDefault("status"), page.Offset, page.PageSize, ct);
        return Results.Ok(new PageResponse<ReceiptCorrectionSummaryDto>(rows.Items.Select(ReceiptCorrectionSummaryDto.From).ToArray(),
            page.Page, page.PageSize, rows.TotalCount));
    }

    private static Task<BusinessResult<ReceiptCorrectionView>> SubmitAsync(ReceiptCorrections service, Guid key, Guid _,
        ReceiptCorrectionCreateDto input, CancellationToken ct)
    {
        if (input.Lines is not { Count: 1 } || input.Lines[0] is not { ReservationTreatment: "none" } line
            || input.Evidence is not { Kind: "delivery" })
            return Task.FromResult(BusinessResult<ReceiptCorrectionView>.Reject(BusinessFailure.Invalid(
                "lines", "Use one receipt movement, delivery evidence, and no reservation treatment.")));

        return service.CreateAsync(key, new(line.TargetMovementId, line.Quantity.Value, line.ExpectedStockVersion.Value,
            line.ExpectedPhysicalVersion.Value, line.ExpectedTargetToken, input.Reason, input.Evidence.Reference,
            line.ReconciliationReference), ct);
    }

    private static void MapMutation<T>(RouteGroupBuilder group, string path, BusinessAction action,
        Func<ReceiptCorrections, Guid, Guid, T, CancellationToken, Task<BusinessResult<ReceiptCorrectionView>>> execute) where T : class
    {
        var create = path.Length == 0;
        var endpoint = group.MapPost(path, async (HttpContext http, ReceiptCorrections service, StaffAuthorization authorization, CancellationToken ct) =>
        {
            var access = action.Check(authorization.Actor);
            if (access != AccessDecision.Allowed) return Denied(access);
            if (http.Request.Query.Count != 0) return StockQueries.Invalid("query", "This endpoint does not accept query parameters.");
            var (id, key, body, failure) = await BusinessMutationTransport.ReadAsync<T>(http, create, 131_072, "receipt correction", ct);
            return failure ?? BusinessMutationTransport.Write(http, await execute(service, key, id, body!, ct), ReceiptCorrectionDto.From);
        }).WithName(action.Name)
            .RequirePermissions([action.Permission, .. action.AdditionalPermissions ?? []])
            .WithMetadata(new IdempotentOperationContract()).Accepts<T>("application/json")
            .Produces<ReceiptCorrectionDto>(create ? 201 : 200).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503);
        if (!create) endpoint.DescribeStockDetail<ReceiptCorrectionDto>("id");
    }

    private static IResult Denied(AccessDecision access)
    {
        var failure = BusinessFailure.Denied(access);
        return ApiProblems.Create(failure.Status, failure.Code, failure.Title);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiptCorrectionCreateDto([property: JsonRequired] IReadOnlyList<ReceiptCorrectionLineDto> Lines,
    [property: JsonRequired] ReceiptCorrectionEvidenceDto Evidence, [property: JsonRequired] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiptCorrectionEvidenceDto([property: JsonRequired] string Kind, [property: JsonRequired] string Reference);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiptCorrectionLineDto(
    [property: JsonRequired] Guid TargetMovementId, [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] RevisionString ExpectedStockVersion, [property: JsonRequired] RevisionString ExpectedPhysicalVersion,
    [property: JsonRequired] string ExpectedTargetToken, [property: JsonRequired] string ReservationTreatment,
    [property: JsonRequired] string ReconciliationReference);

internal sealed record ReceiptCorrectionTargetDto(
    [property: JsonRequired] Guid MovementId,
    [property: JsonRequired] Guid PostingId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] short Precision,
    [property: JsonRequired] DecimalString ReceivedQuantity,
    [property: JsonRequired] DecimalString RemainingCorrectionQuantity,
    [property: JsonRequired] DecimalString Available,
    [property: JsonRequired] RevisionString StockVersion,
    [property: JsonRequired] RevisionString PhysicalVersion,
    [property: JsonRequired] bool Eligible,
    [property: JsonRequired] bool LaterDeduction,
    [property: JsonRequired] string TargetToken)
{
    internal static ReceiptCorrectionTargetDto From(ReceiptCorrectionTarget value) =>
        new(value.MovementId, value.PostingId, value.MaterialId, value.BaseUnitId, value.Precision, new(value.Received),
            new(value.Remaining), new(value.Available), new(value.StockVersion), new(value.PhysicalVersion),
            value.IsEligible && !value.HasLaterDeduction && value.Remaining > 0 && value.Available > 0, value.HasLaterDeduction, value.Token);
}

internal sealed record ReceiptCorrectionSummaryDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] Guid MovementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] Guid RequestedBy,
    [property: JsonRequired] DateTimeOffset RequestedAt,
    [property: JsonRequired] string Status)
{
    internal static ReceiptCorrectionSummaryDto From(ReceiptCorrectionSummary value) =>
        new(value.Id, value.MovementId, value.MaterialId, new(value.Quantity), value.RequestedBy, value.RequestedAt, value.Status);
}

internal sealed record ReceiptCorrectionDecisionDto(
    [property: JsonRequired] Guid ActorId,
    [property: JsonRequired] DateTimeOffset RecordedAt,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] Guid? PostingId,
    [property: JsonRequired] Guid? MovementId,
    [property: JsonRequired] DecimalString? QuantityDelta,
    [property: JsonRequired] DecimalString? OnHandAfter,
    [property: JsonRequired] DecimalString? ReservedAfter,
    [property: JsonRequired] DecimalString? AvailableAfter);

internal sealed record ReceiptCorrectionDto(
    [property: JsonRequired] ReceiptCorrectionSummaryDto Summary,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] RevisionString ReviewedStockVersion,
    [property: JsonRequired] RevisionString ReviewedPhysicalVersion,
    [property: JsonRequired] DecimalString ReviewedOnHand,
    [property: JsonRequired] DecimalString ReviewedReserved,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] ReceiptCorrectionEvidenceDto Evidence,
    [property: JsonRequired] string ReconciliationReference,
    [property: JsonRequired] string? ReviewToken,
    [property: JsonRequired] string? ApprovalBlocker,
    [property: JsonRequired] ReceiptCorrectionTargetDto? CurrentTarget,
    [property: JsonRequired] ReceiptCorrectionDecisionDto? Decision)
{
    internal static ReceiptCorrectionDto From(ReceiptCorrectionView view)
    {
        var row = view.Record.Request;
        var summary = new ReceiptCorrectionSummary(row.Id, row.MovementId, row.MaterialId, row.Quantity, row.RequestedBy,
            row.RequestedAt, view.Record.Status);
        return new(ReceiptCorrectionSummaryDto.From(summary), row.BaseUnitId, new(view.Record.Version), new(row.StockVersion),
            new(row.PhysicalVersion), new(row.OnHand), new(row.Reserved), row.Reason, new("delivery", row.DeliveryEvidenceReference),
            row.ReconciliationReference, view.ReviewToken, view.ApprovalBlocker,
            view.CurrentTarget is { } target ? ReceiptCorrectionTargetDto.From(target) : null,
            view.Record.Decision is { } decision ? new(decision.ActorId, decision.RecordedAt, decision.Reason, decision.PostingId,
                decision.MovementId, decision.PostingId.HasValue ? new(-row.Quantity) : null,
                decision.PostingId.HasValue ? new(row.OnHand - row.Quantity) : null,
                decision.PostingId.HasValue ? new(row.Reserved) : null,
                decision.PostingId.HasValue ? new(row.OnHand - row.Reserved - row.Quantity) : null) : null);
    }
}
