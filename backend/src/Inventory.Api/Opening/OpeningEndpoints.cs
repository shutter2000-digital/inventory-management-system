using System.Text.Json.Nodes;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Opening;
using Inventory.Application.Transactions;
using Inventory.Domain.Opening;
using Microsoft.OpenApi;

namespace Inventory.Api.Opening;

internal static class OpeningEndpoints
{
    private const int MaximumRequestBytes = 131_072;
    private static readonly string[] StatusValues = ["draft", "pending", "posted", "rejected"];
    private static readonly HashSet<string> SortKeys = new(StringComparer.Ordinal) { "preparedAt" };
    private static readonly Dictionary<string, Func<string, bool>> Filters = new(StringComparer.Ordinal)
    {
        ["status"] = static value => StatusValues.Contains(value, StringComparer.Ordinal)
    };

    internal static void MapOpening(this RouteGroupBuilder api)
    {
        var batches = api.MapGroup("/opening/batches").WithTags("Opening stock");
        batches.MapGet("", ListAsync).WithName("ListOpeningBatches")
            .RequireAnyPermission(PermissionKeys.OpeningPrepare, PermissionKeys.OpeningApprove)
            .Produces<PageResponse<OpeningBatchSummaryDto>>().ProducesApiProblems(400, 401, 403)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                AddListParameters(operation);
                return Task.CompletedTask;
            });
        batches.MapGet("/{id}", ReadAsync).WithName("GetOpeningBatch")
            .RequireAnyPermission(PermissionKeys.OpeningPrepare, PermissionKeys.OpeningApprove)
            .Produces<OpeningBatchDto>().ProducesApiProblems(400, 401, 403, 404)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                DescribeId(operation);
                return Task.CompletedTask;
            });

        Mutation<OpeningCreateRequest, OpeningBatchView, OpeningBatchDto>(batches, "", HttpMethods.Post, OpeningCommands.Create,
            PermissionKeys.OpeningPrepare, (commands, key, _, request, ct) => request.Input is { } input
                ? commands.CreateAsync(key, input, ct) : Malformed<OpeningBatchView>(), static (view, _, _) => new OpeningBatchDto(view));
        Mutation<OpeningReplaceRequest, OpeningBatchView, OpeningBatchDto>(batches, "/{id}", HttpMethods.Put, OpeningCommands.Replace,
            PermissionKeys.OpeningPrepare, (commands, key, id, request, ct) => request.Input is { } input
                ? commands.ReplaceAsync(key, id, request.ExpectedVersion.Value, input, ct) : Malformed<OpeningBatchView>(),
            static (view, _, _) => new OpeningBatchDto(view));
        Mutation<OpeningSubmitRequest, OpeningBatchView, OpeningBatchDto>(batches, "/{id}/submit", HttpMethods.Post, OpeningCommands.Submit,
            PermissionKeys.OpeningPrepare, (commands, key, id, request, ct) => commands.SubmitAsync(key, id, request.ExpectedVersion.Value, ct),
            static (view, _, _) => new OpeningBatchDto(view));
        Mutation<OpeningApproveRequest, OpeningDecisionView, OpeningDecisionDto>(batches, "/{id}/approve", HttpMethods.Post, OpeningCommands.Approve,
            PermissionKeys.OpeningApprove, (commands, key, id, request, ct) => commands.DecideAsync(key, id,
                new OpeningDecision(request.ExpectedVersion.Value, request.Reason, request.SignOffReference), approve: true, ct), OpeningDecisionDto.From);
        Mutation<OpeningRejectRequest, OpeningDecisionView, OpeningDecisionDto>(batches, "/{id}/reject", HttpMethods.Post, OpeningCommands.Reject,
            PermissionKeys.OpeningApprove, (commands, key, id, request, ct) => commands.DecideAsync(key, id,
                new OpeningDecision(request.ExpectedVersion.Value, request.Reason), approve: false, ct), OpeningDecisionDto.From);
    }

    private static async Task<IResult> ListAsync(HttpContext http, IOpeningStore store, CancellationToken ct)
    {
        var query = http.Request.Query;
        if (!ListQuery.TryRead(query, SortKeys, Filters, out var list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (query.ContainsKey("search"))
            return ApiProblems.InvalidRequest(new ApiFieldError("search", ApiErrorCodes.InvalidRequest, "Use the opening status filter."));
        var status = list!.Filters.TryGetValue("status", out var filter) ? Enum.Parse<OpeningStatus>(filter, true) : (OpeningStatus?)null;
        var descending = !query.ContainsKey("direction") || list.Direction == SortDirection.Descending;
        var page = await store.ListAsync(list.Offset, list.PageSize, status, descending, ct);
        return Results.Ok(new PageResponse<OpeningBatchSummaryDto>(page.Items.Select(OpeningBatchSummaryDto.From).ToArray(),
            list.Page, list.PageSize, page.TotalCount));
    }

    private static async Task<IResult> ReadAsync(string id, IOpeningStore store, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        return await store.FindAsync(key, ct) is { } batch ? Results.Ok(new OpeningBatchDto(batch)) : ApiProblems.ForStatus(404);
    }

    private static void Mutation<TRequest, TView, TDto>(RouteGroupBuilder batches, string path, string verb, string operation,
        string permission, Func<OpeningCommands, Guid, Guid, TRequest, CancellationToken, Task<BusinessResult<TView>>> execute,
        Func<TView, Guid, DateTimeOffset?, TDto> project) where TRequest : class
    {
        var create = path.Length == 0;
        batches.MapMethods(path, [verb], async (HttpContext http, OpeningCommands commands, CancellationToken ct) =>
            {
                var (id, key, request, failure) = await BusinessMutationTransport.ReadAsync<TRequest>(http, create, MaximumRequestBytes, "opening", ct);
                if (failure is not null) return failure;
                var result = await execute(commands, key, id, request!, ct);
                return BusinessMutationTransport.Write(http, result, view => project(view, key, result.CommittedAt));
            })
            .WithName(operation).RequirePermissions(permission).WithMetadata(new IdempotentOperationContract())
            .Accepts<TRequest>("application/json").Produces<TDto>(create ? 201 : 200).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((endpoint, _, _) =>
            {
                if (create && endpoint.Responses?["201"] is OpenApiResponse success)
                {
                    success.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    success.Headers["Location"] = new OpenApiHeader
                    {
                        Description = "Application-relative URL of the opening batch.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                    };
                }
                if (!create) DescribeId(endpoint);
                return Task.CompletedTask;
            });
    }

    internal static OpenApiSchema StatusSchema() => Choices(StatusValues);

    private static Task<BusinessResult<T>> Malformed<T>() => Task.FromResult(BusinessResult<T>.Reject(
        new BusinessFailure(400, ApiErrorCodes.InvalidRequest, "Supply an opening line object for each row.", "lines")));

    private static void DescribeId(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        var schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" };
        if (operation.Parameters.FirstOrDefault(parameter => parameter.Name == "id") is OpenApiParameter id) id.Schema = schema;
        else operation.Parameters.Add(new OpenApiParameter { Name = "id", In = ParameterLocation.Path, Required = true, Schema = schema });
    }

    private static void AddListParameters(OpenApiOperation operation)
    {
        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter { Name = "page", In = ParameterLocation.Query,
            Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Default = JsonValue.Create(1) }, Description = "Positive page with a bounded offset." });
        operation.Parameters.Add(new OpenApiParameter { Name = "pageSize", In = ParameterLocation.Query,
            Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Default = JsonValue.Create(25) }, Description = "Page size from 1 to 100." });
        operation.Parameters.Add(new OpenApiParameter { Name = "status", In = ParameterLocation.Query, Schema = StatusSchema() });
        operation.Parameters.Add(new OpenApiParameter { Name = "sort", In = ParameterLocation.Query, Schema = Choices("preparedAt") });
        operation.Parameters.Add(new OpenApiParameter { Name = "direction", In = ParameterLocation.Query, Schema = Choices("asc", "desc"),
            Description = "Defaults to descending on preparation time and UUID." });
    }

    private static OpenApiSchema Choices(params string[] values) => new()
    {
        Type = JsonSchemaType.String,
        Enum = values.Select(value => (JsonNode)JsonValue.Create(value)).ToList()
    };
}
