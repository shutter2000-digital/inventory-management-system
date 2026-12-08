using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Microsoft.OpenApi;

namespace Inventory.Api.Jobs;

internal static class JobOverrunEndpoints
{
    internal static void MapJobOverruns(this RouteGroupBuilder jobs)
    {
        var group = jobs.MapGroup("/{id}/overrun-requests");
        group.MapGet("/requirements/{requirementId}", BasisAsync).WithName("GetJobOverrunBasis")
            .RequireAnyPermission(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsExceptionApprove)
            .Produces<JobOverrunBasisDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((op, _, _) => Describe(op, "requirementId"));
        group.MapGet("/{requestId}", DetailAsync).WithName("GetJobOverrun")
            .RequireAnyPermission(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsExceptionApprove)
            .Produces<JobOverrunDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((op, _, _) => Describe(op, "requestId"));
        Mutation<CreateJobOverrunDto>(group, "", JobWasteReplacements.CreateOverrunAction, 201,
            (service, job, _, key, body, ct) => service.CreateAsync(job, body.RequirementId, key,
                body.Quantity.Value, body.ExpectedBasisToken, body.Reason, ct, overrun: true));
        Mutation<ApproveWasteReplacementDto>(group, "/{requestId}/approve", JobWasteReplacements.ApproveOverrunAction, 200,
            (service, job, request, key, body, ct) => service.DecideAsync(job, request, key, true,
                body.ReviewToken, body.Reason, ct, overrun: true));
        Mutation<RejectWasteReplacementDto>(group, "/{requestId}/reject", JobWasteReplacements.RejectOverrunAction, 200,
            (service, job, request, key, body, ct) => service.DecideAsync(job, request, key, false, null, body.Reason, ct, overrun: true));
    }

    private static async Task<IResult> BasisAsync(string id, string requirementId, JobWasteReplacements service, CancellationToken ct)
    {
        if (Denied(service) is { } denied) return denied;
        if (!BusinessMutationTransport.TryUuid(id, out var job) || !BusinessMutationTransport.TryUuid(requirementId, out var requirement))
            return BusinessMutationTransport.InvalidId();
        return await service.ReadOverrunBasisAsync(job, requirement, ct) is { } basis
            ? Results.Ok(JobOverrunBasisDto.From(basis)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> DetailAsync(string id, string requestId, JobWasteReplacements service, CancellationToken ct)
    {
        if (Denied(service) is { } denied) return denied;
        if (!BusinessMutationTransport.TryUuid(id, out var job) || !BusinessMutationTransport.TryUuid(requestId, out var request))
            return BusinessMutationTransport.InvalidId();
        return await service.ReadAsync(job, request, ct, overrun: true) is { } view
            ? Results.Ok(JobOverrunDto.From(view)) : ApiProblems.ForStatus(404);
    }

    private static void Mutation<T>(RouteGroupBuilder group, string path, BusinessAction action, int status,
        Func<JobWasteReplacements, Guid, Guid, Guid, T, CancellationToken, Task<BusinessResult<WasteReplacementView>>> execute) where T : class
    {
        group.MapPost(path, async (HttpContext http, JobWasteReplacements service, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0)
                return ApiProblems.InvalidRequest(new ApiFieldError("query", ApiErrorCodes.InvalidRequest, "This endpoint does not accept query parameters."));
            var request = Guid.Empty;
            if (status != 201 && !BusinessMutationTransport.TryUuid(http.Request.RouteValues["requestId"] as string, out request))
                return BusinessMutationTransport.InvalidId();
            var (job, key, body, failure) = await BusinessMutationTransport.ReadAsync<T>(http, false, 16_384, "job overrun", ct);
            return failure ?? BusinessMutationTransport.Write(http, await execute(service, job, request, key, body!, ct), JobOverrunDto.From);
        }).WithName(action.Name)
            .RequirePermissions([action.Permission, .. action.AdditionalPermissions!])
            .WithMetadata(new IdempotentOperationContract()).Accepts<T>("application/json")
            .Produces<JobOverrunDto>(status).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((op, _, _) => Describe(op, status == 201 ? null : "requestId"));
    }

    private static Task Describe(OpenApiOperation operation, string? second)
    {
        var uuid = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
        JobEndpoints.DescribePath(operation, "id", uuid);
        if (second is not null) JobEndpoints.DescribePath(operation, second, uuid);
        return Task.CompletedTask;
    }

    private static IResult? Denied(JobWasteReplacements service)
    {
        if (service.ReadAccess == AccessDecision.Allowed) return null;
        var failure = BusinessFailure.Denied(service.ReadAccess);
        return ApiProblems.Create(failure.Status, failure.Code, failure.Title);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateJobOverrunDto([property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ExpectedBasisToken,
    [property: JsonRequired, StringLength(1000, MinimumLength = 1)] string Reason);

internal sealed record JobOverrunBasisDto(Guid JobId, Guid RequirementId, Guid MaterialId, Guid BaseUnitId, short Precision,
    RevisionString JobVersion, RevisionString OriginalApprovedRevision, RevisionString ApprovedRevision,
    RevisionString RequirementVersion, RevisionString StockVersion, RevisionString PhysicalVersion,
    DecimalString ApprovedQuantity, DecimalString OrdinaryNetIssued, DecimalString OutstandingReserved,
    string ExecutedOverrun, string EffectiveOverrun, DecimalString Available, bool Eligible, string BasisToken)
{
    internal static JobOverrunBasisDto From(WasteReplacementBasis row) => new(row.JobId, row.RequirementId,
        row.MaterialId, row.BaseUnitId, row.Precision, new(row.JobVersion), new(row.OriginalRevision), new(row.ApprovedRevision),
        new(row.RequirementVersion), new(row.StockVersion), new(row.PhysicalVersion), new(row.Approved), new(row.OrdinaryIssued),
        new(row.ReservedForRequirement), ClosureMaterialDto.Total(row.OverrunExecuted), ClosureMaterialDto.Total(row.EffectiveOverrun), new(row.Available),
        row.Eligible && row.Approved == row.OrdinaryIssued && row.ReservedForRequirement == 0 && row.Available > 0, row.Token);
}

internal sealed record JobOverrunDto(Guid Id, Guid JobId, Guid RequirementId, Guid MaterialId, Guid BaseUnitId,
    DecimalString Quantity, RevisionString ApprovedRevision, RevisionString ReviewedStockVersion, RevisionString ReviewedPhysicalVersion,
    DecimalString ReviewedOnHand, DecimalString ReviewedReserved, Guid RequestedBy, DateTimeOffset RequestedAt, string Reason, string Status,
    [property: JsonRequired] string? ReviewToken, [property: JsonRequired] string? ApprovalBlocker,
    [property: JsonRequired] WasteReplacementDecisionDto? Decision)
{
    internal static JobOverrunDto From(WasteReplacementView view)
    {
        var row = view.Request;
        var decision = view.Decision;
        return new(row.Id, row.JobId, row.RequirementId, row.MaterialId, row.BaseUnitId, new(row.Quantity),
            new(row.ApprovedRevision), new(row.StockVersion), new(row.PhysicalVersion), new(row.ReviewedOnHand),
            new(row.ReviewedReserved), row.RequestedBy, row.RequestedAt, row.Reason,
            decision is null ? "pending" : decision.PostingId is null ? "rejected" : "posted", view.ReviewToken, view.ApprovalBlocker,
            decision is null ? null : new(decision.ActorId, decision.RecordedAt, decision.Reason, decision.PostingId, decision.MovementId));
    }
}