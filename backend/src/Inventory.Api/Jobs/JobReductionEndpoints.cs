using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Microsoft.OpenApi;

namespace Inventory.Api.Jobs;

internal static class JobReductionEndpoints
{
    internal static void MapJobReductions(this RouteGroupBuilder jobs)
    {
        var group = jobs.MapGroup("/{id}/requirement-reduction-requests");
        group.MapPost("", SubmitAsync).WithName(JobRequirementReductions.Create)
            .RequirePermissions(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsActivate, PermissionKeys.JobsRead)
            .WithMetadata(new IdempotentOperationContract()).Accepts<CreateJobReductionRequest>("application/json")
            .Produces<JobReductionRequestDto>(201).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                operation.Description = "Records a Factory Manager's documented reduction request against current approved commitments.";
                return Task.CompletedTask;
            });

        group.MapGet("/{requestId}", DetailAsync).WithName("GetJobRequirementReduction")
            .RequirePermissions(PermissionKeys.JobsRead)
            .RequireAnyPermission(PermissionKeys.JobsExceptionRequest, PermissionKeys.JobsExceptionApprove)
            .Produces<JobReductionRequestDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id");
                DescribePath(operation, "requestId");
                operation.Description = "Reads pending reduction evidence as its requester or an appointed Director.";
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> SubmitAsync(HttpContext http, JobRequirementReductions reductions, CancellationToken ct)
    {
        if (http.Request.Query.Count != 0)
            return ApiProblems.InvalidRequest(new ApiFieldError("query", ApiErrorCodes.InvalidRequest, "This endpoint does not accept query parameters."));
        var (id, key, body, failure) = await BusinessMutationTransport.ReadAsync<CreateJobReductionRequest>(http,
            create: false, 16_384, "requirement reduction", ct);
        return failure ?? BusinessMutationTransport.Write(http, await reductions.CreateAsync(id, key, body!.ToInput(), ct),
            JobReductionRequestDto.From);
    }

    private static async Task<IResult> DetailAsync(string id, string requestId, JobRequirementReductions reductions, CancellationToken ct)
    {
        if (reductions.ReadAccess != AccessDecision.Allowed)
        {
            var failure = BusinessFailure.Denied(reductions.ReadAccess);
            return ApiProblems.Create(failure.Status, failure.Code, failure.Title);
        }
        if (!BusinessMutationTransport.TryUuid(id, out var jobId) || !BusinessMutationTransport.TryUuid(requestId, out var reductionId))
            return BusinessMutationTransport.InvalidId();
        return await reductions.ReadAsync(jobId, reductionId, ct) is { } request
            ? Results.Ok(JobReductionRequestDto.From(request)) : ApiProblems.ForStatus(404);
    }

    private static void DescribePath(OpenApiOperation operation, string name) =>
        JobEndpoints.DescribePath(operation, name, new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" });
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateJobReductionRequest(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired] RevisionString ExpectedApprovedRevision,
    [property: JsonRequired] RevisionString ExpectedRequirementVersion,
    [property: JsonRequired, RegularExpression(JobClosureCommands.ReviewTokenPattern)] string ReviewToken,
    [property: JsonRequired] DecimalString ProposedApprovedQuantity,
    [property: JsonRequired] bool ConfirmScopeRevision,
    [property: JsonRequired, StringLength(Reservation.SignOffReferenceLength, MinimumLength = 1)] string ScopeReference,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason)
{
    internal CreateJobReductionInput ToInput() => new(RequirementId, ExpectedJobVersion.Value, ExpectedApprovedRevision.Value,
        ExpectedRequirementVersion.Value, ReviewToken, ProposedApprovedQuantity.Value, ConfirmScopeRevision, ScopeReference, Reason);
}

internal sealed record JobReductionRequestDto(
    Guid Id, Guid JobId, Guid RequirementId, RevisionString JobVersion, RevisionString OriginalApprovedRevision,
    RevisionString ApprovedRevision, RevisionString RequirementVersion, DecimalString PreviousQuantity,
    DecimalString ProposedQuantity, DecimalString EffectiveNetIssued, DecimalString OutstandingReserved,
    string ScopeReference, string Reason, Guid RequestedBy, DateTimeOffset RequestedAt, [property: JsonRequired] string Status)
{
    internal static JobReductionRequestDto From(JobReductionRequest row) => new(row.Id, row.JobId, row.RequirementId,
        new(row.JobVersion), new(row.OriginalApprovedRevision), new(row.ApprovedRevision), new(row.RequirementVersion),
        new(row.PreviousQuantity), new(row.ProposedQuantity), new(row.EffectiveNetIssued), new(row.OutstandingReserved),
        row.ScopeReference, row.Reason, row.RequestedBy, row.RequestedAt, "pending");
}