using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Stock;

internal static class StockEndpoints
{
    private const int MaximumRequestBytes = 131_072;
    private static readonly string[] BalancePermissions = [PermissionKeys.StockBalanceRead, PermissionKeys.MaterialsRead];
    private static readonly HashSet<string> DispositionSorts = [];
    private static readonly Dictionary<string, Func<string, bool>> DispositionFilters = [];

    internal static void MapStock(this RouteGroupBuilder api)
    {
        var stock = api.MapGroup("/stock").WithTags("Stock");
        stock.MapStockReconciliation();
        stock.MapStockControls();
        stock.MapReceiptCorrections();
        stock.MapPost("/receipts", PostReceiptAsync).WithName(ReceiptCommands.Post)
            .RequirePermissions(PermissionKeys.StockReceiptPost, PermissionKeys.StockBalanceRead,
                PermissionKeys.MaterialsRead, PermissionKeys.StockMovementsRead)
            .WithMetadata(new IdempotentOperationContract()).Accepts<ReceiptRequest>("application/json")
            .Produces<OperationResultDto>(201).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .DescribeReceipt();
        stock.MapPost("/issues", PostIssueAsync).WithName(IssueCommands.Post)
            .RequirePermissions(PermissionKeys.StockIssuePost, PermissionKeys.StockBalanceRead,
                PermissionKeys.MaterialsRead, PermissionKeys.StockMovementsRead)
            .WithMetadata(new IdempotentOperationContract()).Accepts<StockIssueRequest>("application/json")
            .Produces<StockIssueResultDto>(201).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .DescribeIssue();
        stock.MapPost("/returns", PostReturnAsync).WithName(ReturnCommands.Post)
            .RequirePermissions(PermissionKeys.StockReturnPost, PermissionKeys.StockBalanceRead,
                PermissionKeys.MaterialsRead, PermissionKeys.StockMovementsRead)
            .WithMetadata(new IdempotentOperationContract()).Accepts<StockReturnRequest>("application/json")
            .Produces<StockReturnResultDto>(201).ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 422, 503)
            .DescribeReturn();
        stock.MapGet("/issues/{movementId}/dispositions", DispositionsAsync).WithName("GetIssueDispositions")
            .RequirePermissions(PermissionKeys.StockMovementsRead).DescribeStockDetail<IssueDispositionsDto>("movementId")
            .DescribeDispositions();
        stock.MapGet("/balances", ListBalancesAsync).WithName("ListStockBalances")
            .RequirePermissions(BalancePermissions).Produces<PageResponse<StockBalanceDto>>().ProducesApiProblems(400, 401, 403)
            .DescribeStockList(balances: true);
        stock.MapGet("/balances/{materialId}", BalanceAsync).WithName("GetStockBalance").RequirePermissions(BalancePermissions)
            .DescribeStockDetail<StockBalanceDto>("materialId");
        stock.MapGet("/lookup", LookupAsync).WithName("LookupStockAvailability").RequirePermissions(BalancePermissions)
            .Produces<StockAvailabilityDto>().ProducesApiProblems(400, 401, 403, 404).DescribeStockLookup();
        stock.MapGet("/movements", ListMovementsAsync).WithName("ListStockMovements")
            .RequirePermissions(PermissionKeys.StockMovementsRead)
            .Produces<PageResponse<StockMovementDto>>().ProducesApiProblems(400, 401, 403).DescribeStockList(balances: false);
        stock.MapGet("/movements/{id}", MovementAsync).WithName("GetStockMovement")
            .RequirePermissions(PermissionKeys.StockMovementsRead).DescribeStockDetail<StockMovementDto>("id");
        stock.MapGet("/postings/{id}", PostingAsync).WithName("GetStockPosting")
            .RequirePermissions(PermissionKeys.StockMovementsRead).DescribeStockDetail<StockPostingDto>("id");
    }

    private static async Task<IResult> PostReceiptAsync(HttpContext http, ReceiptCommands commands, CancellationToken ct)
    {
        var (_, key, request, failure) = await BusinessMutationTransport.ReadAsync<ReceiptRequest>(
            http, create: true, MaximumRequestBytes, "receipt", ct);
        if (failure is not null) return failure;
        if (request!.ToInput() is not { } input)
            return StockQueries.Invalid("lines", "Supply a receipt line object for each row.");

        var result = await commands.PostAsync(key, input, ct);
        return BusinessMutationTransport.Write(http, result, receipt => OperationResultDto.From(receipt, key, result.CommittedAt!.Value));
    }

    private static async Task<IResult> PostIssueAsync(HttpContext http, IssueCommands commands, CancellationToken ct)
    {
        var (_, key, request, failure) = await BusinessMutationTransport.ReadAsync<StockIssueRequest>(
            http, create: true, MaximumRequestBytes, "stock issue", ct);
        if (failure is not null) return failure;
        if (!request!.TryToInput(out var input, out var fieldError))
        {
            return fieldError!.Code == "validation.failed"
                ? ApiProblems.Create(422, fieldError.Code, fieldError.Message, errors: [fieldError])
                : ApiProblems.InvalidRequest(fieldError);
        }

        var result = await commands.PostAsync(key, input!, ct);
        return BusinessMutationTransport.Write(http, result, issue => StockIssueResultDto.From(issue, key, result.CommittedAt!.Value));
    }

    private static async Task<IResult> PostReturnAsync(HttpContext http, ReturnCommands commands, CancellationToken ct)
    {
        var (_, key, request, failure) = await BusinessMutationTransport.ReadAsync<StockReturnRequest>(
            http, create: true, MaximumRequestBytes, "stock return", ct);
        if (failure is not null) return failure;
        if (request!.ToInput() is not { } input)
            return StockQueries.Invalid("lines", "Supply a return line object for each row.");

        var result = await commands.PostAsync(key, input, ct);
        return BusinessMutationTransport.Write(http, result,
            posting => StockReturnResultDto.From(posting, key, result.CommittedAt!.Value));
    }

    private static async Task<IResult> DispositionsAsync(string movementId, HttpContext http,
        StaffAuthorization authorization, IStockReader reader, CancellationToken ct)
    {
        if (!InventoryReadVisibility.StockHistory(authorization.Actor)) return ApiProblems.ForStatus(404);
        if (!BusinessMutationTransport.TryUuid(movementId, out var id))
            return StockQueries.Invalid("movementId", "Supply a nonempty original issue movement UUID.");

        var query = http.Request.Query;
        if (query.Keys.Any(key => key is not ("page" or "pageSize")))
            return StockQueries.Invalid("query", "Use page and pageSize to browse issue dispositions.");
        if (!ListQuery.TryRead(query, DispositionSorts, DispositionFilters, out var page, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());

        return await reader.DispositionsAsync(id, page!.Offset, page.PageSize,
            authorization.HasPermission(PermissionKeys.JobsRead), ct) is { } item
            ? Results.Ok(IssueDispositionsDto.From(item, page)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> ListBalancesAsync(HttpContext http, StaffAuthorization authorization,
        IStockReader reader, CancellationToken ct)
    {
        if (InventoryReadVisibility.StockBalances(authorization.Actor) != InventoryReadScope.Standard)
            return ApiProblems.ForStatus(403);
        var failure = StockQueries.ReadBalances(http.Request.Query, out var list, out var query);
        if (failure is not null) return failure;
        var page = await reader.BalancesAsync(query!, ct);
        return Results.Ok(Page(page, list!, StockBalanceDto.From));
    }

    private static async Task<IResult> BalanceAsync(string materialId, StaffAuthorization authorization,
        IStockReader reader, CancellationToken ct)
    {
        if (InventoryReadVisibility.StockBalances(authorization.Actor) != InventoryReadScope.Standard)
            return ApiProblems.ForStatus(404);
        if (!BusinessMutationTransport.TryUuid(materialId, out var key))
            return StockQueries.Invalid("materialId", "Supply a nonempty material UUID.");
        return await reader.BalanceAsync(key, ct) is { } balance
            ? Results.Ok(StockBalanceDto.From(balance)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> LookupAsync(HttpContext http, StaffAuthorization authorization,
        IStockReader reader, CancellationToken ct)
    {
        if (InventoryReadVisibility.StockBalances(authorization.Actor) == InventoryReadScope.None)
            return ApiProblems.ForStatus(403);
        var query = http.Request.Query;
        if (query.Count != 1 || !query.TryGetValue("code", out var codes) || codes.Count != 1
            || !CatalogueText.TryCreate(codes[0], CatalogueText.CodeLength, out var code))
            return StockQueries.Invalid("code", "Supply one supported material code.");
        return await reader.LookupAsync(code.Key, ct) is { } item
            ? Results.Ok(StockAvailabilityDto.From(item)) : ApiProblems.ForStatus(404);
    }

    internal static async Task<IResult> ListMovementsAsync(HttpContext http, StaffAuthorization authorization,
        IStockReader reader, CancellationToken ct)
    {
        if (!InventoryReadVisibility.StockHistory(authorization.Actor)) return ApiProblems.ForStatus(403);
        var supplierScope = authorization.HasPermission(PermissionKeys.SuppliersRead);
        if (!supplierScope && (http.Request.Query.ContainsKey("supplierId") || http.Request.Query.ContainsKey("search")))
            return ApiProblems.ForStatus(403);
        var jobScope = authorization.HasPermission(PermissionKeys.JobsRead);
        if (!jobScope && http.Request.Query.ContainsKey("jobId"))
            return ApiProblems.ForStatus(403);
        var failure = StockQueries.ReadMovements(http.Request.Query, out var list, out var query);
        if (failure is not null) return failure;
        var page = await reader.MovementsAsync(query!, supplierScope, jobScope, ct);
        return Results.Ok(Page(page, list!, StockMovementDto.From));
    }

    private static async Task<IResult> MovementAsync(string id, StaffAuthorization authorization,
        IStockReader reader, CancellationToken ct)
    {
        if (!InventoryReadVisibility.StockHistory(authorization.Actor)) return ApiProblems.ForStatus(404);
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        return await reader.MovementAsync(key, authorization.HasPermission(PermissionKeys.SuppliersRead),
            authorization.HasPermission(PermissionKeys.JobsRead), ct) is { } item
            ? Results.Ok(StockMovementDto.From(item)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> PostingAsync(string id, StaffAuthorization authorization,
        IStockReader reader, CancellationToken ct)
    {
        if (!InventoryReadVisibility.StockHistory(authorization.Actor)) return ApiProblems.ForStatus(404);
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        return await reader.PostingAsync(key, authorization.HasPermission(PermissionKeys.SuppliersRead),
            authorization.HasPermission(PermissionKeys.JobsRead), ct) is { } item
            ? Results.Ok(StockPostingDto.From(item)) : ApiProblems.ForStatus(404);
    }

    private static PageResponse<TDto> Page<T, TDto>(StockPage<T> page, ListQuery list, Func<T, TDto> convert) =>
        new(page.Items.Select(convert).ToArray(), list.Page, list.PageSize, page.TotalCount);
}
