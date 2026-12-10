using System.Text.Json.Nodes;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Domain.Jobs;
using Microsoft.OpenApi;

namespace Inventory.Api.Jobs;

internal static class JobEndpoints
{
    private const int MaximumRequestBytes = 131_072;
    private static readonly string[] Statuses = ["draft", "active", "completed", "cancelled"];
    private static readonly HashSet<string> Sorts = new(StringComparer.Ordinal) { "updatedAt", "jobCardReference" };
    private static readonly Dictionary<string, Func<string, bool>> Filters = new(StringComparer.Ordinal)
    {
        ["status"] = static value => Statuses.Contains(value, StringComparer.Ordinal)
    };

    internal static void MapJobs(this RouteGroupBuilder api)
    {
        var jobs = api.MapGroup("/jobs").WithTags("Jobs");

        jobs.MapGet("", ListAsync).WithName("ListJobs").RequirePermissions(PermissionKeys.JobsRead)
            .Produces<PageResponse<JobSummaryDto>>().ProducesApiProblems(400, 401, 403)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribeList(operation);
                return Task.CompletedTask;
            });
        jobs.MapGet("/{id}", ReadAsync).WithName("GetJob").RequirePermissions(PermissionKeys.JobsRead)
            .Produces<JobDetailDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id", Uuid());
                return Task.CompletedTask;
            });
        jobs.MapGet("/{id}/requirement-revisions/{revision}", ReadRevisionAsync)
            .WithName("GetJobRequirementRevision").RequirePermissions(PermissionKeys.JobsRead)
            .Produces<JobRequirementRevisionDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id", Uuid());
                DescribePath(operation, "revision", new OpenApiSchema { Type = JsonSchemaType.String, Pattern = RevisionString.Pattern });
                return Task.CompletedTask;
            });
        jobs.MapPost("", CreateAsync).WithName(JobCommands.Create)
            .RequirePermissions(PermissionKeys.JobsCreate, PermissionKeys.JobsRead).WithMetadata(new IdempotentOperationContract())
            .Accepts<CreateJobRequest>("application/json").Produces<JobDetailDto>(201)
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Description = "Create a draft and its initial requirement snapshot. The requirements array may be empty.";
                if (operation.Responses?["201"] is OpenApiResponse success)
                {
                    success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    success.Headers["Location"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                        Description = "Application-relative URL of the committed draft job." };
                }
                return Task.CompletedTask;
            });
        jobs.MapPut("/{id}/requirements/{materialId}", SetRequirementAsync).WithName(JobCommands.SetRequirement)
            .RequirePermissions(PermissionKeys.JobsUpdate, PermissionKeys.JobsRead).WithMetadata(new IdempotentOperationContract())
            .Accepts<SetJobRequirementRequest>("application/json").Produces<JobDetailDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribePath(operation, "id", Uuid());
                DescribePath(operation, "materialId", Uuid());
                operation.Description = "Append a draft snapshot. Supply null expectedRequirementVersion to add an absent material, or the current line version to edit it.";
                return Task.CompletedTask;
            });

        jobs.MapJobReservations();
        jobs.MapJobClosure();
        jobs.MapJobReductions();
        jobs.MapJobOverruns();
        jobs.MapExceptionalJobClosures();
        jobs.MapJobWasteReplacements();
    }

    private static async Task<IResult> ListAsync(HttpContext http, IJobStore jobs, CancellationToken ct)
    {
        if (!ListQuery.TryRead(http.Request.Query, Sorts, Filters, out var list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());

        var status = list!.Filters.TryGetValue("status", out var value) ? Enum.Parse<JobStatus>(value, true) : (JobStatus?)null;
        var byReference = list.Sort == "jobCardReference";
        var descending = http.Request.Query.ContainsKey("direction")
            ? list.Direction == SortDirection.Descending
            : !byReference;
        var page = await jobs.ListAsync(new JobQuery(list.Offset, list.PageSize, list.Search, status, byReference, descending), ct);
        return Results.Ok(new PageResponse<JobSummaryDto>(page.Items.Select(JobSummaryDto.From).ToArray(),
            list.Page, list.PageSize, page.TotalCount));
    }

    private static async Task<IResult> ReadAsync(string id, IJobStore jobs, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var jobId)) return BusinessMutationTransport.InvalidId();
        return await jobs.ReadAsync(jobId, ct) is { } job ? Results.Ok(JobDetailDto.From(job)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> ReadRevisionAsync(string id, string revision, IJobStore jobs, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var jobId)) return BusinessMutationTransport.InvalidId();
        if (!RevisionString.TryParse(revision, out var version) || version.Value == 0)
            return ApiProblems.InvalidRequest(new ApiFieldError("revision", ApiErrorCodes.InvalidRequest, "Supply a positive revision."));
        return await jobs.ReadRevisionAsync(jobId, version.Value, ct) is { } snapshot
            ? Results.Ok(JobRequirementRevisionDto.From(snapshot)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> CreateAsync(HttpContext http, JobCommands commands, CancellationToken ct)
    {
        var (_, key, request, failure) = await BusinessMutationTransport.ReadAsync<CreateJobRequest>(http, true, MaximumRequestBytes, "job", ct);
        if (failure is not null) return failure;
        if (request!.Input is not { } input)
            return ApiProblems.InvalidRequest(new ApiFieldError("requirements", ApiErrorCodes.InvalidRequest, "Supply an array of requirement objects."));
        var result = await commands.CreateAsync(key, input, ct);
        return BusinessMutationTransport.Write(http, result, JobDetailDto.From);
    }

    private static async Task<IResult> SetRequirementAsync(HttpContext http, JobCommands commands, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(http.Request.RouteValues["materialId"] as string, out var materialId))
            return ApiProblems.InvalidRequest(new ApiFieldError("materialId", ApiErrorCodes.InvalidRequest, "Supply a nonempty material UUID."));
        var (id, key, request, failure) =
            await BusinessMutationTransport.ReadAsync<SetJobRequirementRequest>(http, false, MaximumRequestBytes, "job requirement", ct);
        if (failure is not null) return failure;
        var result = await commands.SetRequirementAsync(key, id, materialId, request!.Input, ct);
        return BusinessMutationTransport.Write(http, result, JobDetailDto.From);
    }

    internal static OpenApiSchema StatusSchema() => Choices(Statuses);

    private static OpenApiSchema Uuid() => new() { Type = JsonSchemaType.String, Format = "uuid" };

    private static OpenApiSchema Choices(params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Enum = values.Select(value => (JsonNode)JsonValue.Create(value)).ToList()
    };

    internal static void DescribePath(OpenApiOperation operation, string name, OpenApiSchema schema)
    {
        operation.Parameters ??= [];
        if (operation.Parameters.FirstOrDefault(parameter => parameter.In == ParameterLocation.Path && parameter.Name == name)
            is OpenApiParameter path)
            path.Schema = schema;
        else
            operation.Parameters.Add(new OpenApiParameter { In = ParameterLocation.Path, Name = name, Required = true, Schema = schema });
    }

    private static void DescribeList(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(Query("page", new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Default = JsonValue.Create(1) },
            "Positive page with an offset of at most 100,000."));
        operation.Parameters.Add(Query("pageSize", new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100",
            Default = JsonValue.Create(ListQuery.DefaultPageSize) }, "Page size from 1 to 100."));
        operation.Parameters.Add(Query("search", new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = ListQuery.MaximumSearchLength },
            "Literal case-insensitive search of external reference and title."));
        operation.Parameters.Add(Query("status", StatusSchema(), "Filter by lifecycle state."));
        operation.Parameters.Add(Query("sort", Choices("updatedAt", "jobCardReference"), "Defaults to updatedAt."));
        operation.Parameters.Add(Query("direction", Choices("asc", "desc"),
            "Defaults to descending for updatedAt and ascending for jobCardReference. UUID breaks ties."));
    }

    private static OpenApiParameter Query(string name, OpenApiSchema schema, string description) =>
        new() { In = ParameterLocation.Query, Name = name, Schema = schema, Description = description };
}
