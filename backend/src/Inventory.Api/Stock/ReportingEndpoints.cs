using System.Globalization;
using System.Text.Json.Serialization;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Microsoft.OpenApi;

namespace Inventory.Api.Stock;

internal static class ReportingEndpoints
{
    private static readonly HashSet<string> NoSort = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<string, bool>> JobFilters = new(StringComparer.Ordinal)
    {
        ["jobId"] = static value => BusinessMutationTransport.TryUuid(value, out _),
        ["materialId"] = static value => BusinessMutationTransport.TryUuid(value, out _),
        ["shortagesOnly"] = static value => value is "true" or "false"
    };
    private static readonly HashSet<string> ReturnsWasteSorts = new(StringComparer.Ordinal) { StockQueries.MovementSort };
    private static readonly Dictionary<string, Func<string, bool>> ReturnsWasteFilters = new(StringComparer.Ordinal)
    {
        ["materialId"] = static value => BusinessMutationTransport.TryUuid(value, out _),
        ["type"] = static value => ReturnsWasteKinds.All.Contains(value, StringComparer.Ordinal),
        ["from"] = static value => TransportDates.TryParseBusinessDate(value, out _),
        ["to"] = static value => TransportDates.TryParseBusinessDate(value, out _)
    };

    internal static void MapStockReports(this RouteGroupBuilder api)
    {
        var reports = api.MapGroup("/reports").WithTags("Reporting");
        reports.MapGet("/stock-balances", BalancesAsync).WithName("ReportStockBalances")
            .RequirePermissions(PermissionKeys.ReportsRead, PermissionKeys.StockBalanceRead, PermissionKeys.MaterialsRead)
            .Produces<CurrentBalanceReport>().ProducesApiProblems(400, 401, 403)
            .DescribeStockList(balances: true)
            .WithDescription("Current balances for Management and Factory Manager. Historical cutoffs are unavailable.");
        reports.MapGet("/movements", MovementsAsync).WithName("ReportStockMovements")
            .RequirePermissions(PermissionKeys.ReportsRead, PermissionKeys.StockMovementsRead)
            .Produces<PageResponse<StockMovementDto>>().ProducesApiProblems(400, 401, 403)
            .DescribeStockList(balances: false)
            .WithDescription("Committed movement lines filtered by inclusive Colombo effective dates. This is a date-range view of events.");
        StockReconciliationEndpoints.DescribeList<AdjustmentDto>(
            reports.MapGet("/discrepancies", DiscrepanciesAsync).WithName("ReportStockDiscrepancies")
            .RequirePermissions(PermissionKeys.ReportsRead, PermissionKeys.AdjustmentsRead, PermissionKeys.CountsRead)
            .WithDescription("Count-linked adjustment requests and decisions for Management and Factory Manager."), true);
        StockReconciliationEndpoints.DescribeList<StockCountDto>(
            reports.MapGet("/discrepancies/counts", CountsAsync).WithName("ReportStockCounts")
                .RequirePermissions(PermissionKeys.ReportsRead, PermissionKeys.CountsRead), false);
        reports.MapGet("/job-usage", JobUsageAsync).WithName("ReportJobUsage")
            .RequirePermissions(PermissionKeys.ReportsRead, PermissionKeys.JobsRead)
            .Produces<PageResponse<JobUsageDto>>().ProducesApiProblems(400, 401, 403)
            .WithDescription("Current approved job commitments and committed usage. Shortages are actionable only on active jobs. " +
                "Gross, returned and net quantities cover ordinary issues. Approved replacement and overrun issues and " +
                "their reusable returns are separate. Post-issue waste remains part of netIssued with no further stock movement.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                StockOpenApi.AddQuery(operation, "page", StockOpenApi.BoundedInteger(1, ListQuery.MaximumOffset + 1), "Page number.");
                StockOpenApi.AddQuery(operation, "pageSize", StockOpenApi.BoundedInteger(ListQuery.DefaultPageSize, ListQuery.MaximumPageSize), "Page size.");
                StockOpenApi.AddQuery(operation, "jobId", StockOpenApi.Uuid(), "Exact job.");
                StockOpenApi.AddQuery(operation, "materialId", StockOpenApi.Uuid(), "Exact material.");
                StockOpenApi.AddQuery(operation, "shortagesOnly", new() { Type = JsonSchemaType.Boolean }, "Only positive shortages on active jobs.");
                return Task.CompletedTask;
            });
        reports.MapGet("/returns-waste", ReturnsWasteAsync).WithName("ReportReturnsWaste")
            .RequirePermissions(PermissionKeys.ReportsRead, PermissionKeys.StockMovementsRead, PermissionKeys.JobsRead)
            .Produces<ReturnsWasteReport>().ProducesApiProblems(400, 401, 403)
            .WithDescription("Committed reusable returns, approved in-stock write-offs (in_stock_waste) and approved post-issue waste " +
                "filtered by inclusive Colombo effective dates. Returns and write-offs come from their physical movement; post-issue waste " +
                "comes from its disposition and has no stock movement. materialTotals cover every matching row in each material's " +
                "recorded base unit and never combine different units. This is a date-range view of events, not a historical balance.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                StockOpenApi.AddQuery(operation, "page", StockOpenApi.BoundedInteger(1, ListQuery.MaximumOffset + 1), "Positive page with an offset of at most 100,000.");
                StockOpenApi.AddQuery(operation, "pageSize", StockOpenApi.BoundedInteger(ListQuery.DefaultPageSize, ListQuery.MaximumPageSize), "Page size from 1 to 100.");
                StockOpenApi.AddQuery(operation, "sort", StockOpenApi.Choices(StockQueries.MovementSort), "Orders by effective date, then recorded timestamp and UUID.");
                StockOpenApi.AddQuery(operation, "direction", StockOpenApi.Choices("asc", "desc"), "Defaults to descending.");
                StockOpenApi.AddQuery(operation, "materialId", StockOpenApi.Uuid(), "Exact material, including archived materials.");
                StockOpenApi.AddQuery(operation, "type", StockOpenApi.Choices(ReturnsWasteKinds.All), "Only one returns or wastage kind.");
                StockOpenApi.AddQuery(operation, "from", StockOpenApi.Date(), "Inclusive lower Colombo effective-date bound.");
                StockOpenApi.AddQuery(operation, "to", StockOpenApi.Date(), "Inclusive upper Colombo effective-date bound.");
                return Task.CompletedTask;
            });
        api.MapGet("/dashboard", DashboardAsync).WithName("GetReportingDashboard").WithTags("Reporting")
            .RequirePermissions(PermissionKeys.ReportsRead, PermissionKeys.StockBalanceRead, PermissionKeys.MaterialsRead,
                PermissionKeys.StockMovementsRead, PermissionKeys.JobsRead)
            .Produces<ReportingDashboard>().ProducesApiProblems(400, 401, 403);
    }

    private static async Task<IResult> BalancesAsync(HttpContext http, StaffAuthorization auth,
        IStockReader reader, CancellationToken ct)
    {
        var decision = ReportingAccess.Check(auth.Actor);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (InventoryReadVisibility.StockBalances(auth.Actor) != InventoryReadScope.Standard)
            return ApiProblems.ForStatus(403);
        if (StockQueries.ReadBalances(http.Request.Query, out var list, out var query) is { } failure)
            return failure;
        var report = await reader.ReportBalancesAsync(query!, ct);
        return Results.Ok(new CurrentBalanceReport("current", report.AsOf.UtcDateTime,
            report.Page.Items.Select(ReportBalanceRow.From).ToArray(),
            list!.Page, list.PageSize, report.Page.TotalCount, report.UnitTotals.Select(ReportUnitTotal.From).ToArray()));
    }

    private static Task<IResult> MovementsAsync(HttpContext http, StaffAuthorization auth,
        IStockReader reader, CancellationToken ct)
    {
        var decision = ReportingAccess.Check(auth.Actor);
        return decision == AccessDecision.Allowed ? StockEndpoints.ListMovementsAsync(http, auth, reader, ct)
            : Task.FromResult(AuthorizationProblems.Denied(decision));
    }

    private static Task<IResult> DiscrepanciesAsync(HttpContext http, StaffAuthorization auth,
        IStockReconciliationStore store, CancellationToken ct)
    {
        var decision = ReportingAccess.Check(auth.Actor);
        return decision == AccessDecision.Allowed ? StockReconciliationEndpoints.ListAdjustmentsAsync(http, store, ct)
            : Task.FromResult(AuthorizationProblems.Denied(decision));
    }

    private static Task<IResult> CountsAsync(HttpContext http, StaffAuthorization auth,
        IStockReconciliationStore store, CancellationToken ct)
    {
        var decision = ReportingAccess.Check(auth.Actor);
        return decision == AccessDecision.Allowed ? StockReconciliationEndpoints.ListCountsAsync(http, store, ct)
            : Task.FromResult(AuthorizationProblems.Denied(decision));
    }

    private static async Task<IResult> JobUsageAsync(HttpContext http, StaffAuthorization auth,
        IJobUsageReportReader reader, CancellationToken ct)
    {
        var decision = ReportingAccess.Check(auth.Actor);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (ReadJobUsage(http.Request.Query, out var list, out var query) is { } failure) return failure;
        var page = await reader.ReadAsync(query!, ct);
        return Results.Ok(new PageResponse<JobUsageDto>(page.Items.Select(JobUsageDto.From).ToArray(),
            list!.Page, list.PageSize, page.TotalCount));
    }

    internal static IResult? ReadJobUsage(IQueryCollection parameters, out ListQuery? list, out JobUsageQuery? query)
    {
        query = null;
        if (!ListQuery.TryRead(parameters, NoSort, JobFilters, out list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (parameters.ContainsKey("search") || parameters.ContainsKey("direction"))
            return StockQueries.Invalid("query", "Use the supported job usage filters.");
        var filters = list!.Filters;
        Guid? Id(string name) => filters.TryGetValue(name, out var value) ? Guid.Parse(value) : null;
        query = new JobUsageQuery(list.Offset, list.PageSize, Id("jobId"), Id("materialId"),
            filters.GetValueOrDefault("shortagesOnly") == "true");
        return null;
    }

    private static async Task<IResult> ReturnsWasteAsync(HttpContext http, StaffAuthorization auth,
        IReturnsWasteReportReader reader, CancellationToken ct)
    {
        var decision = ReportingAccess.Check(auth.Actor);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (!InventoryReadVisibility.StockHistory(auth.Actor)) return ApiProblems.ForStatus(403);
        if (ReadReturnsWaste(http.Request.Query, out var list, out var query) is { } failure) return failure;
        var report = await reader.ReadAsync(query!, ct);
        return Results.Ok(new ReturnsWasteReport("range", query!.From, query.To,
            report.Items.Select(ReturnsWasteDto.From).ToArray(), list!.Page, list.PageSize, report.TotalCount,
            report.MaterialTotals.Select(ReturnsWasteTotalDto.From).ToArray()));
    }

    internal static IResult? ReadReturnsWaste(IQueryCollection source, out ListQuery? list, out ReturnsWasteQuery? query)
    {
        query = null;
        if (!ListQuery.TryRead(source, ReturnsWasteSorts, ReturnsWasteFilters, out list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (source.ContainsKey("search")) return StockQueries.Invalid("search", "The returns and wastage report has no text search.");
        var filters = list!.Filters;
        if (!BusinessDateRange.TryParse(filters.GetValueOrDefault("from"), filters.GetValueOrDefault("to"), out var dates))
            return StockQueries.Invalid("to", "Supply an effective date on or after from.");
        query = new ReturnsWasteQuery(list.Offset, list.PageSize, list.Direction == SortDirection.Descending || !source.ContainsKey("direction"),
            filters.TryGetValue("materialId", out var material) ? Guid.ParseExact(material, "D") : null,
            filters.GetValueOrDefault("type"), dates!.From, dates.To);
        return null;
    }

    private static async Task<IResult> DashboardAsync(HttpContext http, StaffAuthorization auth,
        IStockReader stock, IJobUsageReportReader jobs, CancellationToken ct)
    {
        var decision = ReportingAccess.Check(auth.Actor);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (http.Request.Query.Count != 0) return StockQueries.Invalid("query", "The dashboard does not accept filters.");
        const int previewSize = 10;
        var activeQuery = new StockBalanceQuery(0, previewSize, null, "code", false, null, true, null, null);
        var active = await stock.BalancesAsync(activeQuery with { Limit = 1 }, ct);
        var initialized = await stock.BalancesAsync(activeQuery with { Limit = 1, OpeningEstablished = true }, ct);
        var low = await stock.BalancesAsync(activeQuery with { LowStock = LowStockStatus.Low }, ct);
        var movements = await stock.MovementsAsync(new(0, previewSize, null, true, null, null, null, null, null),
            auth.HasPermission(PermissionKeys.SuppliersRead), jobScope: true, ct);
        var shortages = await jobs.ReadAsync(new(0, previewSize, null, null, true), ct);
        return Results.Ok(new ReportingDashboard("current", active.TotalCount, initialized.TotalCount, low.TotalCount,
            low.Items.Select(ReportBalanceRow.From).ToArray(), movements.Items.Select(StockMovementDto.From).ToArray(),
            shortages.Items.Select(JobUsageDto.From).ToArray(), shortages.TotalCount));
    }
}

internal sealed record ReportingDashboard(
    [property: JsonRequired] string Basis,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int ActiveCount,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int InitializedActiveCount,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int LowStockCount,
    [property: JsonRequired] IReadOnlyList<ReportBalanceRow> LowStock,
    [property: JsonRequired] IReadOnlyList<StockMovementDto> RecentMovements,
    [property: JsonRequired] IReadOnlyList<JobUsageDto> Shortages,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int ShortageCount);

internal sealed record JobUsageDto(
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] string JobStatus,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string MaterialCode,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string Unit,
    [property: JsonRequired] DecimalString? OriginalApproved,
    [property: JsonRequired] DecimalString? CurrentApproved,
    [property: JsonRequired] string GrossIssued,
    [property: JsonRequired] string ReusableReturned,
    [property: JsonRequired] DecimalString NetIssued,
    [property: JsonRequired] string ReplacementIssued,
    [property: JsonRequired] string ReplacementReturned,
    [property: JsonRequired] string OverrunIssued,
    [property: JsonRequired] string OverrunReturned,
    [property: JsonRequired] DecimalString PostIssueWaste,
    [property: JsonRequired] DecimalString Reserved,
    [property: JsonRequired] DecimalString Shortage)
{
    internal static JobUsageDto From(JobUsageRow row) =>
        new(row.JobId, row.JobStatus, row.MaterialId, row.MaterialCode, row.BaseUnitId, row.Unit,
            row.OriginalApproved is decimal original ? new(original) : null,
            row.CurrentApproved is decimal approved ? new(approved) : null,
            ReportUnitTotal.Format(row.GrossIssued), ReportUnitTotal.Format(row.ReusableReturned),
            new(row.NetIssued), ReportUnitTotal.Format(row.ReplacementIssued), ReportUnitTotal.Format(row.ReplacementReturned),
            ReportUnitTotal.Format(row.OverrunIssued), ReportUnitTotal.Format(row.OverrunReturned),
            new(row.PostIssueWaste), new(row.Reserved), new(row.Shortage));
}

internal sealed record ReturnsWasteReport(
    [property: JsonRequired] string Basis,
    [property: JsonRequired] DateOnly? From,
    [property: JsonRequired] DateOnly? To,
    [property: JsonRequired] IReadOnlyList<ReturnsWasteDto> Items,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Page,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int PageSize,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int TotalCount,
    [property: JsonRequired] IReadOnlyList<ReturnsWasteTotalDto> MaterialTotals);

internal sealed record ReturnsWasteDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string StockEffect,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] DateTime RecordedAt,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string MaterialCode,
    [property: JsonRequired] string MaterialName,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string Unit,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] Guid? JobId,
    [property: JsonRequired] string? JobReference,
    [property: JsonRequired] Guid? IssueMovementId,
    [property: JsonRequired] Guid? PostingId)
{
    internal static ReturnsWasteDto From(ReturnsWasteRow row) =>
        new(row.Id, row.Kind, row.Kind switch
            {
                ReturnsWasteKinds.ReusableReturn => "increase",
                ReturnsWasteKinds.InStockWaste => "decrease",
                _ => "none"
            }, row.EffectiveDate, row.RecordedAt.UtcDateTime, row.MaterialId, row.MaterialCode, row.MaterialName,
            row.BaseUnitId, row.Unit, new(row.Quantity), row.JobId, row.JobReference, row.IssueMovementId, row.PostingId);
}

internal sealed record ReturnsWasteTotalDto(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string MaterialCode,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string Unit,
    [property: JsonRequired] string ReusableReturned,
    [property: JsonRequired] string InStockWaste,
    [property: JsonRequired] string PostIssueWaste)
{
    internal static ReturnsWasteTotalDto From(ReturnsWasteMaterialTotal row) =>
        new(row.MaterialId, row.MaterialCode, row.BaseUnitId, row.Unit, ReportUnitTotal.Format(row.ReusableReturned),
            ReportUnitTotal.Format(row.InStockWaste), ReportUnitTotal.Format(row.PostIssueWaste));
}

internal sealed record CurrentBalanceReport(
    [property: JsonRequired] string Basis,
    [property: JsonRequired] DateTime AsOf,
    [property: JsonRequired] IReadOnlyList<ReportBalanceRow> Items,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Page,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int PageSize,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int TotalCount,
    [property: JsonRequired] IReadOnlyList<ReportUnitTotal> UnitTotals);

internal sealed record ReportBalanceRow(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string CategoryName,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] StockBalanceUnitDto Unit,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] bool OpeningEstablished,
    [property: JsonRequired] DecimalString? OnHand,
    [property: JsonRequired] DecimalString? Reserved,
    [property: JsonRequired] DecimalString? Available,
    [property: JsonRequired] DecimalString? LowStockThreshold,
    [property: JsonRequired] string LowStockStatus)
{
    internal static ReportBalanceRow From(StockBalanceView row)
    {
        var labels = row.Labels;
        var state = row.State;
        return new(labels.MaterialId, labels.Code, labels.Name, labels.CategoryName, labels.BaseUnitId,
            new(labels.UnitSymbol, labels.Precision), labels.Active, state.OpeningEstablished,
            state.OpeningEstablished ? new(state.OnHand) : null,
            state.OpeningEstablished ? new(state.Reserved) : null,
            state.OpeningEstablished ? new(state.Available) : null,
            labels.LowStockThreshold is decimal threshold ? new(threshold) : null,
            row.LowStockStatus.ToString().ToLowerInvariant());
    }
}

internal sealed record ReportUnitTotal(
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string Unit,
    [property: JsonRequired] string OnHand,
    [property: JsonRequired] string Reserved,
    [property: JsonRequired] string Available)
{
    internal static ReportUnitTotal From(StockUnitTotal row) =>
        new(row.BaseUnitId, row.Unit, Format(row.OnHand), Format(row.Reserved), Format(row.Available));

    internal static string Format(decimal quantity) => quantity.ToString("0.######", CultureInfo.InvariantCulture);
}
