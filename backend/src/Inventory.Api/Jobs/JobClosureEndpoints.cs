using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Microsoft.OpenApi;

namespace Inventory.Api.Jobs;

internal static class JobClosureEndpoints
{
    private const int MaximumRequestBytes = 131_072;

    internal static void MapJobClosure(this RouteGroupBuilder jobs)
    {
        jobs.MapGet("/{id}/readiness", ReadAsync).WithName("GetJobReadiness")
            .RequirePermissions(PermissionKeys.JobsRead).Produces<JobReadinessDto>().ProducesApiProblems(400, 401, 403, 404)
            .Describe("Reads approved material coverage, remaining issue demand and closure review evidence in one snapshot. " +
                "Stock availability requires standard stock scope. Drafts have no approved commitments. Terminal jobs show historical consumption.");

        jobs.MapPost("/{id}/complete", CompleteAsync).WithName(JobClosureCommands.Complete)
            .RequirePermissions(PermissionKeys.JobsClose, PermissionKeys.JobsRead)
            .WithMetadata(new IdempotentOperationContract()).Accepts<CompleteJobRequest>("application/json")
            .Produces<JobClosureResultDto>().ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .Describe("Completes an active, reconciled job using current readiness review evidence and authenticated digital handover confirmation. " +
                "Any unused reservations are released in the same operation.");

        jobs.MapPost("/{id}/cancel", CancelAsync).WithName(JobClosureCommands.Cancel)
            .RequirePermissions(PermissionKeys.JobsClose, PermissionKeys.JobsRead)
            .WithMetadata(new IdempotentOperationContract()).Accepts<CancelJobRequest>("application/json")
            .Produces<JobClosureResultDto>().ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .Describe("Cancels a draft or an active job with no outstanding issued material. Supply the current readiness review token and a reason. " +
                "Unused reservations are released atomically.");
    }

    private static async Task<IResult> ReadAsync(string id, JobReadiness readiness, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var jobId)) return BusinessMutationTransport.InvalidId();
        return await readiness.ReadAsync(jobId, ct) is { } view
            ? Results.Ok(JobReadinessDto.From(view)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> CompleteAsync(HttpContext http, JobClosureCommands commands, CancellationToken ct)
    {
        var (id, key, request, failure) = await BusinessMutationTransport.ReadAsync<CompleteJobRequest>(http,
            create: false, MaximumRequestBytes, "job completion", ct);
        if (failure is not null) return failure;
        var result = await commands.CompleteAsync(id, key, request!.ToInput(), ct);
        return BusinessMutationTransport.Write(http, result, row => JobClosureResultDto.From(row, key, result.CommittedAt!.Value));
    }

    private static async Task<IResult> CancelAsync(HttpContext http, JobClosureCommands commands, CancellationToken ct)
    {
        var (id, key, request, failure) = await BusinessMutationTransport.ReadAsync<CancelJobRequest>(http,
            create: false, MaximumRequestBytes, "job cancellation", ct);
        if (failure is not null) return failure;
        var result = await commands.CancelAsync(id, key, request!.ToInput(), ct);
        return BusinessMutationTransport.Write(http, result, row => JobClosureResultDto.From(row, key, result.CommittedAt!.Value));
    }

    private static RouteHandlerBuilder Describe(this RouteHandlerBuilder endpoint, string description) =>
        endpoint.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            JobEndpoints.DescribePath(operation, "id", new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" });
            operation.Description = description;
            return Task.CompletedTask;
        });
}
