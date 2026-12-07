using System.Globalization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Stock;
using Microsoft.OpenApi;
using WriteOffDto = Inventory.Api.Stock.StockControlDetailDto<Inventory.Api.Stock.WriteOffBasisDto, Inventory.Api.Stock.WriteOffEffectDto>;
using WasteDto = Inventory.Api.Stock.StockControlDetailDto<Inventory.Api.Stock.PostIssueWasteBasisDto, Inventory.Api.Stock.PostIssueWasteEffectDto>;

namespace Inventory.Api.Stock;

internal static class StockControlEndpoints
{
    private const int MaximumRequestBytes = 131_072;
    private static readonly TimeZoneInfo Colombo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");
    private static readonly string[] Statuses = [StockControlRequest.Pending, StockControlRequest.Posted, StockControlRequest.Rejected];
    private static readonly Dictionary<string, Func<string, bool>> Filters = new(StringComparer.Ordinal)
    {
        ["scope"] = value => value is "mine" or "review",
        ["status"] = value => Statuses.Contains(value, StringComparer.Ordinal),
        ["materialId"] = value => BusinessMutationTransport.TryUuid(value, out _),
        ["requestedFrom"] = value => TryDate(value, out _),
        ["requestedTo"] = value => TryDate(value, out _)
    };

    internal static void MapStockControls(this RouteGroupBuilder stock)
    {
        var writeOff = stock.MapGroup("/write-off-requests").RequireAuthorization();
        DescribeList(writeOff.MapGet("", (HttpContext http, StockControlReads reads, CancellationToken ct) =>
            ListAsync(http, reads, false, ct)).WithName("ListInStockWriteOffRequests")
            .RequireAnyPermission(PermissionKeys.StockWriteOffRequest, PermissionKeys.DirectorDecide));
        writeOff.MapGet("/{id}", ReadWriteOffAsync).WithName("GetInStockWriteOffRequest")
            .RequireAnyPermission(PermissionKeys.StockWriteOffRequest, PermissionKeys.DirectorDecide)
            .DescribeStockDetail<WriteOffDto>("id");
        Mutation<CreateWriteOffRequest, StockControlDetail<WriteOffBasis, WriteOffEffect>, WriteOffDto>(
            writeOff, "", StockControlAccess.WriteOffSubmit,
            (commands, key, _, body, ct) => commands.CreateWriteOffAsync(key, body.ToInput(), ct), StockControlDtos.WriteOff);
        Mutation<ApproveStockControlRequest, StockControlDetail<WriteOffBasis, WriteOffEffect>, WriteOffDto>(
            writeOff, "/{id}/approve", StockControlAccess.WriteOffApprove,
            (commands, key, id, body, ct) => commands.DecideWriteOffAsync(key, id, body.ToInput(), true, ct), StockControlDtos.WriteOff);
        Mutation<RejectStockControlRequest, StockControlDetail<WriteOffBasis, WriteOffEffect>, WriteOffDto>(
            writeOff, "/{id}/reject", StockControlAccess.WriteOffReject,
            (commands, key, id, body, ct) => commands.DecideWriteOffAsync(key, id, body.ToInput(), false, ct), StockControlDtos.WriteOff);

        var waste = stock.MapGroup("/post-issue-waste-requests").RequireAuthorization();
        DescribeList(waste.MapGet("", (HttpContext http, StockControlReads reads, CancellationToken ct) =>
            ListAsync(http, reads, true, ct)).WithName("ListPostIssueWasteRequests")
            .RequireAnyPermission(PermissionKeys.StockPostIssueWasteRequest, PermissionKeys.DirectorDecide)
            .RequirePermissions(PermissionKeys.JobsRead));
        waste.MapGet("/{id}", ReadWasteAsync).WithName("GetPostIssueWasteRequest")
            .RequireAnyPermission(PermissionKeys.StockPostIssueWasteRequest, PermissionKeys.DirectorDecide)
            .RequirePermissions(PermissionKeys.JobsRead).DescribeStockDetail<WasteDto>("id");
        waste.MapGet("/contexts/{issueMovementId}", ReadSourceAsync).WithName("GetPostIssueWasteSourceContext")
            .RequireAnyPermission(PermissionKeys.StockPostIssueWasteRequest, PermissionKeys.DirectorDecide)
            .RequirePermissions(PermissionKeys.JobsRead).DescribeStockDetail<PostIssueWasteSourceDto>("issueMovementId");
        Mutation<CreatePostIssueWasteRequest, StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>, WasteDto>(
            waste, "", StockControlAccess.WasteSubmit,
            (commands, key, _, body, ct) => commands.CreateWasteAsync(key, body.ToInput(), ct), StockControlDtos.Waste);
        Mutation<ApproveStockControlRequest, StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>, WasteDto>(
            waste, "/{id}/approve", StockControlAccess.WasteApprove,
            (commands, key, id, body, ct) => commands.DecideWasteAsync(key, id, body.ToInput(), true, ct), StockControlDtos.Waste);
        Mutation<RejectStockControlRequest, StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>, WasteDto>(
            waste, "/{id}/reject", StockControlAccess.WasteReject,
            (commands, key, id, body, ct) => commands.DecideWasteAsync(key, id, body.ToInput(), false, ct), StockControlDtos.Waste);
    }

    private static async Task<IResult> ReadWriteOffAsync(string id, StockControlReads reads, CancellationToken ct)
    {
        var access = reads.DetailAccess(false);
        if (access != AccessDecision.Allowed) return Denied(access);
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var row = await reads.WriteOffAsync(key, ct);
        return row is null ? ApiProblems.ForStatus(404) : Results.Ok(StockControlDtos.WriteOff(row));
    }

    private static async Task<IResult> ReadWasteAsync(string id, StockControlReads reads, CancellationToken ct)
    {
        var access = reads.DetailAccess(true);
        if (access != AccessDecision.Allowed) return Denied(access);
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var row = await reads.WasteAsync(key, ct);
        return row is null ? ApiProblems.ForStatus(404) : Results.Ok(StockControlDtos.Waste(row));
    }

    private static async Task<IResult> ReadSourceAsync(string issueMovementId, StockControlReads reads, CancellationToken ct)
    {
        var access = reads.DetailAccess(true);
        if (access != AccessDecision.Allowed) return Denied(access);
        if (!BusinessMutationTransport.TryUuid(issueMovementId, out var key)) return BusinessMutationTransport.InvalidId();
        var row = await reads.SourceAsync(key, ct);
        return row is null ? ApiProblems.ForStatus(404) : Results.Ok(PostIssueWasteSourceDto.From(row));
    }

    private static async Task<IResult> ListAsync(HttpContext http, StockControlReads reads, bool waste, CancellationToken ct)
    {
        var detailAccess = reads.DetailAccess(waste);
        if (detailAccess != AccessDecision.Allowed) return Denied(detailAccess);
        var parameters = http.Request.Query;
        if (!ListQuery.TryRead(parameters, new HashSet<string>(StringComparer.Ordinal), Filters, out var page, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (parameters.Keys.Any(key => key is "search" or "sort" or "direction"))
            return StockQueries.Invalid("sort", "Stock control requests are ordered by submission time.");

        var filters = page!.Filters;
        var review = filters.GetValueOrDefault("scope") == "review";
        var access = reads.ListAccess(waste, review);
        if (access != AccessDecision.Allowed) return Denied(access);
        var material = filters.TryGetValue("materialId", out var id) ? Guid.Parse(id) : (Guid?)null;
        var from = TryDate(filters.GetValueOrDefault("requestedFrom"), out var first) ? first : (DateOnly?)null;
        var to = TryDate(filters.GetValueOrDefault("requestedTo"), out var last) ? last : (DateOnly?)null;
        if (from > to) return StockQueries.Invalid("requestedTo", "Use a date on or after requestedFrom.");
        var query = new StockControlPageQuery(page.Offset, page.PageSize, review, material, filters.GetValueOrDefault("status"),
            from is { } start ? StartOfDay(start) : null, to is { } end && end < DateOnly.MaxValue ? StartOfDay(end.AddDays(1)) : null);

        var rows = await reads.ListAsync(waste, query, ct);
        return Results.Ok(new PageResponse<StockControlSummaryDto>(rows.Items.Select(StockControlSummaryDto.From).ToArray(),
            page.Page, page.PageSize, rows.TotalCount));
    }

    private static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static DateTimeOffset StartOfDay(DateOnly date) =>
        new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Colombo));

    private static IResult Denied(AccessDecision access)
    {
        var failure = BusinessFailure.Denied(access);
        return ApiProblems.Create(failure.Status, failure.Code, failure.Title);
    }

    private static void Mutation<TRequest, TView, TDto>(RouteGroupBuilder group, string path, BusinessAction action,
        Func<StockControlCommands, Guid, Guid, TRequest, CancellationToken, Task<BusinessResult<TView>>> apply,
        Func<TView, TDto> project) where TRequest : class
    {
        var create = path.Length == 0;
        group.MapPost(path, async (HttpContext http, StockControlCommands commands, StaffAuthorization authorization, CancellationToken ct) =>
            {
                var access = action.Check(authorization.Actor);
                if (access != AccessDecision.Allowed) return Denied(access);
                var (id, key, request, failure) = await BusinessMutationTransport.ReadAsync<TRequest>(
                    http, create, MaximumRequestBytes, "stock control request", ct);
                if (failure is not null) return failure;
                return BusinessMutationTransport.Write(http, await apply(commands, key, id, request!, ct), project);
            })
            .WithName(action.Name)
            .RequirePermissions([action.Permission, .. action.AdditionalPermissions ?? []])
            .WithMetadata(new IdempotentOperationContract()).Accepts<TRequest>("application/json")
            .Produces<TDto>(create ? 201 : 200).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                if (!create)
                {
                    operation.Parameters ??= [];
                    operation.Parameters.Add(new OpenApiParameter { Name = "id", In = ParameterLocation.Path, Required = true,
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" } });
                }
                else if (operation.Responses?["201"] is OpenApiResponse response)
                {
                    response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    response.Headers["Location"] = new OpenApiHeader { Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
                }
                return Task.CompletedTask;
            });
    }

    private static void DescribeList(RouteHandlerBuilder endpoint) =>
        endpoint.Produces<PageResponse<StockControlSummaryDto>>().ProducesApiProblems(400, 401, 403)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                void Add(string name, OpenApiSchema schema) =>
                    operation.Parameters.Add(new OpenApiParameter { Name = name, In = ParameterLocation.Query, Schema = schema });
                Add("page", new() { Type = JsonSchemaType.Integer, Minimum = "1" });
                Add("pageSize", new() { Type = JsonSchemaType.Integer, Minimum = "1", Maximum = "100" });
                Add("scope", StockOpenApi.Choices("mine", "review"));
                Add("status", StockOpenApi.Choices(Statuses));
                Add("materialId", new() { Type = JsonSchemaType.String, Format = "uuid" });
                Add("requestedFrom", new() { Type = JsonSchemaType.String, Format = "date" });
                Add("requestedTo", new() { Type = JsonSchemaType.String, Format = "date" });
                return Task.CompletedTask;
            });
}
