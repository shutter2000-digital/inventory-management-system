using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Microsoft.OpenApi;

namespace Inventory.Api.Jobs;

internal static class JobWasteReplacementEndpoints
{
    internal static void MapJobWasteReplacements(this RouteGroupBuilder jobs)
    {
        var group = jobs.MapGroup("/{id}/waste-replacement-requests");
        group.MapGet("/sources/{wasteId}", SourceAsync).WithName("GetJobWasteReplacementSource")
            .RequireAnyPermission(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsExceptionApprove)
            .Produces<WasteReplacementSourceDto>().ProducesApiProblems(400, 401, 403, 404).Describe("wasteId");
        group.MapGet("/{requestId}", DetailAsync).WithName("GetJobWasteReplacement")
            .RequireAnyPermission(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsExceptionApprove)
            .Produces<WasteReplacementDto>().ProducesApiProblems(400, 401, 403, 404).Describe("requestId");

        Mutation<CreateWasteReplacementDto>(group, "", JobWasteReplacements.CreateAction, 201,
            (service, job, _, key, input, ct) => service.CreateAsync(job, input.WasteId, key,
                input.Quantity.Value, input.ExpectedBasisToken, input.Reason, ct));
        Mutation<ApproveWasteReplacementDto>(group, "/{requestId}/approve", JobWasteReplacements.ApproveAction, 200,
            (service, job, id, key, input, ct) => service.DecideAsync(job, id, key, true, input.ReviewToken, input.Reason, ct));
        Mutation<RejectWasteReplacementDto>(group, "/{requestId}/reject", JobWasteReplacements.RejectAction, 200,
            (service, job, id, key, input, ct) => service.DecideAsync(job, id, key, false, null, input.Reason, ct));
    }

    private static async Task<IResult> SourceAsync(string id, string wasteId, JobWasteReplacements service, CancellationToken ct)
    {
        var access = service.ReadAccess;
        if (access != AccessDecision.Allowed) return Denied(access);
        if (!BusinessMutationTransport.TryUuid(id, out var job) || !BusinessMutationTransport.TryUuid(wasteId, out var waste))
            return BusinessMutationTransport.InvalidId();
        return await service.ReadBasisAsync(job, waste, ct) is { } basis
            ? Results.Ok(WasteReplacementSourceDto.From(basis)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> DetailAsync(string id, string requestId, JobWasteReplacements service, CancellationToken ct)
    {
        var access = service.ReadAccess;
        if (access != AccessDecision.Allowed) return Denied(access);
        if (!BusinessMutationTransport.TryUuid(id, out var job) || !BusinessMutationTransport.TryUuid(requestId, out var request))
            return BusinessMutationTransport.InvalidId();
        return await service.ReadAsync(job, request, ct) is { } view
            ? Results.Ok(WasteReplacementDto.From(view)) : ApiProblems.ForStatus(404);
    }

    private static void Mutation<T>(RouteGroupBuilder group, string path, BusinessAction action, int status,
        Func<JobWasteReplacements, Guid, Guid, Guid, T, CancellationToken, Task<BusinessResult<WasteReplacementView>>> execute)
        where T : class
    {
        var endpoint = group.MapPost(path, async (HttpContext http, JobWasteReplacements service, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0)
                return ApiProblems.InvalidRequest(new ApiFieldError("query", ApiErrorCodes.InvalidRequest, "This endpoint does not accept query parameters."));
            var requestId = Guid.Empty;
            if (status != 201 && !BusinessMutationTransport.TryUuid(http.Request.RouteValues["requestId"] as string, out requestId))
                return BusinessMutationTransport.InvalidId();
            var (job, key, body, failure) = await BusinessMutationTransport.ReadAsync<T>(http, create: false, 16_384,
                "waste replacement", ct);
            return failure ?? BusinessMutationTransport.Write(http, await execute(service, job, requestId, key, body!, ct),
                WasteReplacementDto.From);
        }).WithName(action.Name)
            .RequirePermissions([action.Permission, .. action.AdditionalPermissions!])
            .WithMetadata(new IdempotentOperationContract()).Accepts<T>("application/json")
            .Produces<WasteReplacementDto>(status).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503);
        endpoint.Describe(status == 201 ? null : "requestId");
    }

    private static RouteHandlerBuilder Describe(this RouteHandlerBuilder route, string? second) =>
        route.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            JobEndpoints.DescribePath(operation, "id", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" });
            if (second is not null)
                JobEndpoints.DescribePath(operation, second, new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" });
            return Task.CompletedTask;
        });

    private static IResult Denied(AccessDecision access)
    {
        var failure = BusinessFailure.Denied(access);
        return ApiProblems.Create(failure.Status, failure.Code, failure.Title);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateWasteReplacementDto([property: JsonRequired] Guid WasteId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ExpectedBasisToken,
    [property: JsonRequired, StringLength(1000, MinimumLength = 1)] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ApproveWasteReplacementDto(
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ReviewToken,
    [property: JsonRequired, StringLength(1000, MinimumLength = 1)] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RejectWasteReplacementDto([property: JsonRequired, StringLength(1000, MinimumLength = 1)] string Reason);

internal sealed record WasteReplacementSourceDto(Guid WasteId, Guid JobId, Guid RequirementId, Guid MaterialId,
    Guid BaseUnitId, short Precision, RevisionString JobVersion, RevisionString OriginalApprovedRevision, RevisionString ApprovedRevision,
    RevisionString RequirementVersion, RevisionString StockVersion, RevisionString PhysicalVersion, DecimalString ApprovedQuantity,
    DecimalString OrdinaryNetIssued, DecimalString OutstandingReserved, DecimalString WasteQuantity, DecimalString UnusedWasteQuantity,
    DecimalString EffectiveReplacements, DecimalString RemainingUsableDemand, DecimalString Available, bool Eligible, string BasisToken)
{
    internal static WasteReplacementSourceDto From(WasteReplacementBasis row) => new(row.WasteId!.Value, row.JobId, row.RequirementId,
        row.MaterialId, row.BaseUnitId, row.Precision, new(row.JobVersion), new(row.OriginalRevision), new(row.ApprovedRevision),
        new(row.RequirementVersion), new(row.StockVersion), new(row.PhysicalVersion), new(row.Approved), new(row.OrdinaryIssued),
        new(row.ReservedForRequirement), new(row.WasteQuantity), new(row.SourceRemaining), new(row.EffectiveReplacements),
        new(row.Shortfall), new(row.Available), row.Eligible && row.Approved == row.OrdinaryIssued && row.ReservedForRequirement == 0
            && row.SourceRemaining > 0 && row.Shortfall > 0 && row.Available > 0, row.Token);
}

internal sealed record WasteReplacementDecisionDto(Guid ActorId, DateTimeOffset RecordedAt, string Reason,
    [property: JsonRequired] Guid? PostingId, [property: JsonRequired] Guid? MovementId);

internal sealed record WasteReplacementDto(Guid Id, Guid JobId, Guid WasteId, Guid RequirementId, Guid MaterialId, Guid BaseUnitId,
    DecimalString Quantity, RevisionString ApprovedRevision, RevisionString ReviewedStockVersion, RevisionString ReviewedPhysicalVersion,
    DecimalString ReviewedOnHand, DecimalString ReviewedReserved,
    Guid RequestedBy, DateTimeOffset RequestedAt, string Reason, string Status,
    [property: JsonRequired] string? ReviewToken, [property: JsonRequired] string? ApprovalBlocker,
    [property: JsonRequired] WasteReplacementDecisionDto? Decision)
{
    internal static WasteReplacementDto From(WasteReplacementView view)
    {
        var row = view.Request;
        var decision = view.Decision;
        return new(row.Id, row.JobId, row.WasteId!.Value, row.RequirementId, row.MaterialId, row.BaseUnitId,
            new(row.Quantity), new(row.ApprovedRevision), new(row.StockVersion), new(row.PhysicalVersion),
            new(row.ReviewedOnHand), new(row.ReviewedReserved), row.RequestedBy, row.RequestedAt, row.Reason,
            decision is null ? "pending" : decision.PostingId is null ? "rejected" : "posted", view.ReviewToken, view.ApprovalBlocker,
            decision is null ? null : new(decision.ActorId, decision.RecordedAt, decision.Reason, decision.PostingId, decision.MovementId));
    }
}