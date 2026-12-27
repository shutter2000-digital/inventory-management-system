using System.Globalization;
using System.Text;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Infrastructure.Stock;

namespace Inventory.Api.Stock;

/// <summary>
/// Proposed first output increment under Q-09c (ADR 032): Excel-compatible CSV of an authorized report with the same
/// filters and checks as its JSON view. Every export is audited before any data is returned.
/// </summary>
internal static class ReportExportEndpoints
{
    /// <summary>Exports larger than this are refused so a file is never silently incomplete.</summary>
    internal const int MaximumRows = 10_000;
    private static readonly string[] PagingKeys = ["page", "pageSize"];
    private static readonly TimeZoneInfo Colombo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");

    internal static void MapReportExports(this RouteGroupBuilder api)
    {
        var reports = api.MapGroup("/reports").WithTags("Reporting");
        Describe(reports.MapGet("/stock-balances/export", BalancesAsync).WithName("ExportStockBalances")
            .RequirePermissions(PermissionKeys.ReportsExport, PermissionKeys.ReportsRead, PermissionKeys.StockBalanceRead,
                PermissionKeys.MaterialsRead), "current stock balances", "the stock balance report");
        Describe(reports.MapGet("/movements/export", MovementsAsync).WithName("ExportStockMovements")
            .RequirePermissions(PermissionKeys.ReportsExport, PermissionKeys.ReportsRead, PermissionKeys.StockMovementsRead),
            "stock movements", "the movement report");
        Describe(reports.MapGet("/job-usage/export", JobUsageAsync).WithName("ExportJobUsage")
            .RequirePermissions(PermissionKeys.ReportsExport, PermissionKeys.ReportsRead, PermissionKeys.JobsRead),
            "job material usage", "the job usage report");
        Describe(reports.MapGet("/returns-waste/export", ReturnsWasteAsync).WithName("ExportReturnsWaste")
            .RequirePermissions(PermissionKeys.ReportsExport, PermissionKeys.ReportsRead, PermissionKeys.StockMovementsRead,
                PermissionKeys.JobsRead), "returns and wastage", "the returns and wastage report");
    }

    private static void Describe(RouteHandlerBuilder endpoint, string subject, string source) =>
        endpoint.Produces<string>(200, "text/csv").ProducesApiProblems(400, 401, 403, 422)
            .WithDescription($"Excel-compatible UTF-8 CSV of {subject}. Accepts the filters and sorting of {source}; page and " +
                $"pageSize are ignored and every matching row is exported. More than {MaximumRows:N0} rows returns 422 " +
                "report.exportTooLarge; narrow the filters. Text cells that a spreadsheet could run as a formula are prefixed " +
                "with an apostrophe. Each export records a report.exported security audit event with the filters and row count " +
                "before the file is returned. Proposed under Q-09c.");

    private static async Task<IResult> BalancesAsync(HttpContext http, StaffAuthorization auth, IStockReader reader,
        ReportExportAudit audit, CancellationToken ct)
    {
        if (Denied(auth) is { } denied) return denied;
        if (InventoryReadVisibility.StockBalances(auth.Actor) != InventoryReadScope.Standard) return ApiProblems.ForStatus(403);
        var parameters = WithoutPaging(http.Request.Query);
        if (StockQueries.ReadBalances(parameters, out _, out var query) is { } failure) return failure;
        var report = await reader.ReportBalancesAsync(query! with { Offset = 0, Limit = MaximumRows }, ct);
        if (report.Page.TotalCount > MaximumRows) return TooLarge(report.Page.TotalCount);
        var csv = new CsvBuilder("Code", "Material", "Category", "Unit", "Material status", "Opening", "On hand", "Reserved",
            "Available", "Low-stock threshold", "Stock level", "Read at (UTC)");
        foreach (var row in report.Page.Items.Select(ReportBalanceRow.From))
            csv.Row(row.Code, row.Name, row.CategoryName, row.Unit.Symbol, row.Active ? "Active" : "Archived",
                row.OpeningEstablished ? "Established" : "Pending", Number(row.OnHand), Number(row.Reserved), Number(row.Available),
                Number(row.LowStockThreshold), row.LowStockStatus, Timestamp(report.AsOf));
        return await FileAsync(http, auth, audit, "stock-balances", parameters, report.Page.Items.Count, csv, ct);
    }

    private static async Task<IResult> MovementsAsync(HttpContext http, StaffAuthorization auth, IStockReader reader,
        ReportExportAudit audit, CancellationToken ct)
    {
        if (Denied(auth) is { } denied) return denied;
        if (!InventoryReadVisibility.StockHistory(auth.Actor)) return ApiProblems.ForStatus(403);
        var supplierScope = auth.HasPermission(PermissionKeys.SuppliersRead);
        var jobScope = auth.HasPermission(PermissionKeys.JobsRead);
        var parameters = WithoutPaging(http.Request.Query);
        if (!supplierScope && (parameters.ContainsKey("supplierId") || parameters.ContainsKey("search"))) return ApiProblems.ForStatus(403);
        if (!jobScope && parameters.ContainsKey("jobId")) return ApiProblems.ForStatus(403);
        if (StockQueries.ReadMovements(parameters, out _, out var query) is { } failure) return failure;
        var page = await reader.MovementsAsync(query! with { Offset = 0, Limit = MaximumRows }, supplierScope, jobScope, ct);
        if (page.TotalCount > MaximumRows) return TooLarge(page.TotalCount);
        var csv = new CsvBuilder("Effective date", "Recorded (UTC)", "Material code", "Material", "Movement", "Quantity change",
            "Unit", "Job ID", "Job card reference", "Supplier reference");
        foreach (var row in page.Items.Select(StockMovementDto.From))
            csv.Row(Date(row.EffectiveDate), Timestamp(row.RecordedAt), row.MaterialCode, row.MaterialName, row.Kind,
                row.QuantityDelta.ToString(), row.Unit, row.JobId?.ToString(), row.JobCardReference,
                row.Reference);
        return await FileAsync(http, auth, audit, "movements", parameters, page.Items.Count, csv, ct);
    }

    private static async Task<IResult> JobUsageAsync(HttpContext http, StaffAuthorization auth, IJobUsageReportReader reader,
        ReportExportAudit audit, CancellationToken ct)
    {
        if (Denied(auth) is { } denied) return denied;
        var parameters = WithoutPaging(http.Request.Query);
        if (ReportingEndpoints.ReadJobUsage(parameters, out _, out var query) is { } failure) return failure;
        var page = await reader.ReadAsync(query! with { Offset = 0, Limit = MaximumRows }, ct);
        if (page.TotalCount > MaximumRows) return TooLarge(page.TotalCount);
        var csv = new CsvBuilder("Job ID", "Job status", "Material code", "Unit", "Original approved", "Current approved",
            "Gross issued", "Reusable returns", "Net issued", "Post-issue waste", "Reserved", "Active shortage",
            "Replacement issued", "Replacement returned", "Overrun issued", "Overrun returned");
        foreach (var row in page.Items.Select(JobUsageDto.From))
            csv.Row(row.JobId.ToString(), row.JobStatus, row.MaterialCode, row.Unit, Number(row.OriginalApproved),
                Number(row.CurrentApproved), row.GrossIssued, row.ReusableReturned, row.NetIssued.ToString(),
                row.PostIssueWaste.ToString(), row.Reserved.ToString(), row.JobStatus == "active" ? row.Shortage.ToString() : null,
                row.ReplacementIssued, row.ReplacementReturned, row.OverrunIssued, row.OverrunReturned);
        return await FileAsync(http, auth, audit, "job-usage", parameters, page.Items.Count, csv, ct);
    }

    private static async Task<IResult> ReturnsWasteAsync(HttpContext http, StaffAuthorization auth,
        IReturnsWasteReportReader reader, ReportExportAudit audit, CancellationToken ct)
    {
        if (Denied(auth) is { } denied) return denied;
        if (!InventoryReadVisibility.StockHistory(auth.Actor)) return ApiProblems.ForStatus(403);
        var parameters = WithoutPaging(http.Request.Query);
        if (ReportingEndpoints.ReadReturnsWaste(parameters, out _, out var query) is { } failure) return failure;
        var report = await reader.ReadAsync(query! with { Offset = 0, Limit = MaximumRows }, ct);
        if (report.TotalCount > MaximumRows) return TooLarge(report.TotalCount);
        var csv = new CsvBuilder("Effective date", "Recorded (UTC)", "Type", "Stock effect", "Material code", "Material",
            "Quantity", "Unit", "Job ID", "Job reference", "Source issue movement ID");
        foreach (var row in report.Items.Select(ReturnsWasteDto.From))
            csv.Row(Date(row.EffectiveDate), Timestamp(row.RecordedAt), row.Kind, row.StockEffect, row.MaterialCode,
                row.MaterialName, row.Quantity.ToString(), row.Unit, row.JobId?.ToString(), row.JobReference,
                row.IssueMovementId?.ToString());
        return await FileAsync(http, auth, audit, "returns-waste", parameters, report.Items.Count, csv, ct);
    }

    private static IResult? Denied(StaffAuthorization auth) =>
        ReportingAccess.Check(auth.Actor) is var decision && decision != AccessDecision.Allowed
            ? AuthorizationProblems.Denied(decision) : null;

    private static IQueryCollection WithoutPaging(IQueryCollection source) => new QueryCollection(source
        .Where(pair => !PagingKeys.Contains(pair.Key, StringComparer.Ordinal))
        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static IResult TooLarge(int rows) => ApiProblems.Create(422, "report.exportTooLarge",
        "The export is too large.", $"{rows:N0} rows match; at most {MaximumRows:N0} can be exported. Narrow the filters.");

    private static async Task<IResult> FileAsync(HttpContext http, StaffAuthorization auth, ReportExportAudit audit,
        string reportKey, IQueryCollection parameters, int rows, CsvBuilder csv, CancellationToken ct)
    {
        // Search text is user input; the audit notes only that it was applied.
        var filters = parameters.ToDictionary(pair => pair.Key,
            pair => pair.Key == "search" ? "[provided]" : pair.Value.ToString(), StringComparer.Ordinal);
        await audit.RecordAsync(auth.Actor!.UserId, reportKey, filters, rows, ct);
        http.Response.Headers.CacheControl = "no-store";
        var day = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Colombo).ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        return TypedResults.File(csv.ToBytes(), "text/csv; charset=utf-8", $"ims-{reportKey}-{day}.csv");
    }

    private static string? Number(DecimalString? value) => value?.ToString();
    private static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Timestamp(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    private static string Timestamp(DateTimeOffset value) => Timestamp(value.UtcDateTime);
}

/// <summary>RFC 4180 CSV with formula neutralization for spreadsheet use.</summary>
internal sealed class CsvBuilder
{
    private readonly StringBuilder text = new();
    private readonly int columns;

    internal CsvBuilder(params string[] header)
    {
        columns = header.Length;
        Row(header);
    }

    internal void Row(params string?[] cells)
    {
        if (cells.Length != columns) throw new InvalidOperationException("A CSV row must match its header.");
        text.AppendJoin(',', cells.Select(Cell)).Append("\r\n");
    }

    /// <summary>
    /// A cell starting with =, +, -, @, tab or carriage return can run as a formula, so it gets a leading apostrophe.
    /// Exact quantities are written by the server and are numbers, so a negative quantity is checked and kept numeric.
    /// </summary>
    internal static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var safe = value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)
            ? "'" + value : value;
        return safe.IndexOfAny([',', '"', '\r', '\n']) >= 0 || safe[0] == ' ' || safe[^1] == ' '
            ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }

    // The byte-order mark lets spreadsheet programs detect UTF-8.
    internal byte[] ToBytes() => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
}
