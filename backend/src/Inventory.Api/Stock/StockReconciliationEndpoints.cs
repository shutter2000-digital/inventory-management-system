using System.Globalization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Stock;
using Microsoft.OpenApi;

namespace Inventory.Api.Stock;

internal static class StockReconciliationEndpoints
{
    private const int MaximumRequestBytes = 131_072;
    private static readonly TimeZoneInfo Colombo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");
    private static readonly string[] Statuses = [AdjustmentRequest.Pending, AdjustmentRequest.Posted, AdjustmentRequest.Rejected];
    private static readonly HashSet<string> CountSorts = ["recordedAt"];
    private static readonly HashSet<string> AdjustmentSorts = ["requestedAt"];
    private static readonly Dictionary<string, Func<string, bool>> CountFilters = new(StringComparer.Ordinal)
    {
        ["materialId"] = value => BusinessMutationTransport.TryUuid(value, out _),
        ["from"] = value => TryDate(value, out _),
        ["to"] = value => TryDate(value, out _)
    };
    private static readonly Dictionary<string, Func<string, bool>> AdjustmentFilters = new(CountFilters, StringComparer.Ordinal)
    {
        ["status"] = value => Statuses.Contains(value, StringComparer.Ordinal)
    };

    internal static void MapStockReconciliation(this RouteGroupBuilder stock)
    {
        var counts = stock.MapGroup("/counts");
        DescribeList<StockCountDto>(counts.MapGet("", ListCountsAsync).WithName("ListStockCounts")
            .RequirePermissions(PermissionKeys.CountsRead), false);
        counts.MapGet("/{id}", GetCountAsync).WithName("GetStockCount")
            .RequirePermissions(PermissionKeys.CountsRead).DescribeStockDetail<StockCountDto>("id");
        Mutation<RecordStockCountRequest, StockCountView, StockCountDto>(counts, "", StockReconciliationCommands.RecordAction,
            (commands, key, _, request, ct) => commands.RecordAsync(key, new(request.MaterialId,
                request.ObservedQuantity.Value, request.ExpectedPhysicalVersion.Value, request.Notes), ct), StockCountDto.From);

        var adjustments = stock.MapGroup("/adjustments");
        DescribeList<AdjustmentDto>(adjustments.MapGet("", ListAdjustmentsAsync).WithName("ListStockAdjustments")
            .RequirePermissions(PermissionKeys.AdjustmentsRead), true);
        adjustments.MapGet("/{id}", GetAdjustmentAsync).WithName("GetStockAdjustment")
            .RequirePermissions(PermissionKeys.AdjustmentsRead).DescribeStockDetail<AdjustmentDto>("id");
        Mutation<CreateAdjustmentRequest, AdjustmentView, AdjustmentDto>(adjustments, "", StockReconciliationCommands.RequestAction,
            (commands, key, _, request, ct) => commands.RequestAsync(key, new(request.CountId, request.Reason), ct), AdjustmentDto.From);
        Mutation<DecideAdjustmentRequest, AdjustmentView, AdjustmentDto>(adjustments, "/{id}/approve", StockReconciliationCommands.ApproveAction,
            (commands, key, id, request, ct) => commands.DecideAsync(key, id, new(request.ExpectedVersion.Value, request.Reason), true, ct), AdjustmentDto.From);
        Mutation<DecideAdjustmentRequest, AdjustmentView, AdjustmentDto>(adjustments, "/{id}/reject", StockReconciliationCommands.RejectAction,
            (commands, key, id, request, ct) => commands.DecideAsync(key, id, new(request.ExpectedVersion.Value, request.Reason), false, ct), AdjustmentDto.From);
    }

    private static async Task<IResult> GetCountAsync(string id, IStockReconciliationStore store, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var count = await store.FindCountAsync(key, ct);
        return count is null ? ApiProblems.ForStatus(404) : Results.Ok(StockCountDto.From(StockCountView.From(count)));
    }

    private static async Task<IResult> GetAdjustmentAsync(string id, IStockReconciliationStore store, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var adjustment = await store.ReadAdjustmentAsync(key, ct);
        return adjustment is null ? ApiProblems.ForStatus(404) : Results.Ok(AdjustmentDto.From(adjustment));
    }

    internal static async Task<IResult> ListCountsAsync(HttpContext http, IStockReconciliationStore store, CancellationToken ct)
    {
        if (ReadList(http.Request.Query, false, out var page, out var query) is { } failure) return failure;
        var rows = await store.ListCountsAsync(query!, ct);
        return Results.Ok(new PageResponse<StockCountDto>(rows.Items.Select(StockCountDto.From).ToArray(),
            page!.Page, page.PageSize, rows.TotalCount));
    }

    internal static async Task<IResult> ListAdjustmentsAsync(HttpContext http, IStockReconciliationStore store, CancellationToken ct)
    {
        if (ReadList(http.Request.Query, true, out var page, out var query) is { } failure) return failure;
        var rows = await store.ListAdjustmentsAsync(query!, ct);
        return Results.Ok(new PageResponse<AdjustmentDto>(rows.Items.Select(AdjustmentDto.From).ToArray(),
            page!.Page, page.PageSize, rows.TotalCount));
    }

    private static IResult? ReadList(IQueryCollection parameters, bool adjustments, out ListQuery? page,
        out ReconciliationPageQuery? query)
    {
        query = null;
        if (!ListQuery.TryRead(parameters, adjustments ? AdjustmentSorts : CountSorts,
            adjustments ? AdjustmentFilters : CountFilters, out page, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (parameters.ContainsKey("search"))
            return StockQueries.Invalid("search", "Use the reconciliation list filters.");

        var filters = page!.Filters;
        Guid? material = filters.TryGetValue("materialId", out var materialId) ? Guid.Parse(materialId) : null;
        DateOnly? from = TryDate(filters.GetValueOrDefault("from"), out var first) ? first : null;
        DateOnly? to = TryDate(filters.GetValueOrDefault("to"), out var last) ? last : null;
        if (from > to) return StockQueries.Invalid("to", "Use a date on or after from.");

        query = new(page.Offset, page.PageSize, !parameters.ContainsKey("direction") || page.Direction == SortDirection.Descending,
            material, filters.GetValueOrDefault("status"), from is { } start ? StartOfDay(start) : null,
            to is { } end && end < DateOnly.MaxValue ? StartOfDay(end.AddDays(1)) : null);
        return null;
    }

    private static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static DateTimeOffset StartOfDay(DateOnly date) =>
        new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Colombo));

    private static void Mutation<TRequest, TView, TDto>(RouteGroupBuilder group, string path, BusinessAction action,
        Func<StockReconciliationCommands, Guid, Guid, TRequest, CancellationToken, Task<BusinessResult<TView>>> execute,
        Func<TView, TDto> project) where TRequest : class
    {
        var create = path.Length == 0;
        group.MapPost(path, async (HttpContext http, StockReconciliationCommands commands, CancellationToken ct) =>
            {
                var (id, key, body, failure) = await BusinessMutationTransport.ReadAsync<TRequest>(
                    http, create, MaximumRequestBytes, "stock reconciliation", ct);
                if (failure is not null) return failure;
                return BusinessMutationTransport.Write(http, await execute(commands, key, id, body!, ct), project);
            })
            .WithName(action.Name)
            .RequirePermissions([action.Permission, .. action.AdditionalPermissions!])
            .WithMetadata(new IdempotentOperationContract()).Accepts<TRequest>("application/json")
            .Produces<TDto>(create ? 201 : 200).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                if (!create)
                {
                    operation.Parameters ??= [];
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = "id",
                        In = ParameterLocation.Path,
                        Required = true,
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }
                    });
                }
                else if (operation.Responses?["201"] is OpenApiResponse response)
                {
                    response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    response.Headers["Location"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
                }
                return Task.CompletedTask;
            });
    }

    internal static void DescribeList<T>(RouteHandlerBuilder endpoint, bool adjustments) =>
        endpoint.Produces<PageResponse<T>>().ProducesApiProblems(400, 401, 403)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                void Add(string name, OpenApiSchema schema) => operation.Parameters.Add(
                    new OpenApiParameter { Name = name, In = ParameterLocation.Query, Schema = schema });
                Add("page", new() { Type = JsonSchemaType.Integer, Minimum = "1" });
                Add("pageSize", new() { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100" });
                Add("materialId", new() { Type = JsonSchemaType.String, Format = "uuid" });
                Add("from", new() { Type = JsonSchemaType.String, Format = "date" });
                Add("to", new() { Type = JsonSchemaType.String, Format = "date" });
                Add("sort", StockOpenApi.Choices(adjustments ? "requestedAt" : "recordedAt"));
                Add("direction", StockOpenApi.Choices("asc", "desc"));
                if (adjustments) Add("status", StockOpenApi.Choices(Statuses));
                return Task.CompletedTask;
            });
}
