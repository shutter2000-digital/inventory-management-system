using Inventory.Api.Contracts;
using Inventory.Application.Stock;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Stock;

internal static class StockQueries
{
    internal static readonly string[] BalanceSorts = ["name", "code", "available"];
    internal static readonly string[] OpeningStatuses = ["pending", "established"];
    internal static readonly string[] LowStockStatuses = Enum.GetNames<LowStockStatus>()
        .Select(status => status.ToLowerInvariant()).ToArray();
    internal static readonly string[] MovementKinds = ["opening", "receipt", "issue", "in_stock_waste", "reusable_return", "adjustment", "receipt_correction"];
    internal static readonly string[] IssueLineKinds = ["reserved", "unreservedJob", "unreservedNonJob"];
    internal static readonly string[] IssueSources = ["reserved", "unreserved_job", "non_job"];
    internal const string MovementSort = "effectiveDate";

    private static readonly HashSet<string> AllowedBalanceSorts = new(BalanceSorts, StringComparer.Ordinal);
    private static readonly HashSet<string> AllowedMovementSorts = new(StringComparer.Ordinal) { MovementSort };
    private static readonly Dictionary<string, Func<string, bool>> BalanceFilters = new(StringComparer.Ordinal)
    {
        ["categoryId"] = IsUuid,
        ["active"] = static value => value is "true" or "false",
        ["openingStatus"] = static value => OpeningStatuses.Contains(value, StringComparer.Ordinal),
        ["lowStock"] = static value => LowStockStatuses.Contains(value, StringComparer.Ordinal)
    };
    private static readonly Dictionary<string, Func<string, bool>> MovementFilters = new(StringComparer.Ordinal)
    {
        ["materialId"] = IsUuid,
        ["supplierId"] = IsUuid,
        ["jobId"] = IsUuid,
        ["type"] = static value => MovementKinds.Contains(value, StringComparer.Ordinal),
        ["from"] = IsDate,
        ["to"] = IsDate
    };

    internal static IResult? ReadBalances(IQueryCollection source, out ListQuery? list, out StockBalanceQuery? query)
    {
        query = null;
        if (!ListQuery.TryRead(source, AllowedBalanceSorts, BalanceFilters, out list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (!TrySearch(list!.Search, out var search))
            return Invalid("search", "Use supported search text.");

        var filters = list.Filters;
        query = new StockBalanceQuery(list.Offset, list.PageSize, search, list.Sort,
            list.Direction == SortDirection.Descending, Id(filters, "categoryId"),
            filters.GetValueOrDefault("active") is { } active ? active == "true" : null,
            filters.GetValueOrDefault("openingStatus") is { } opening ? opening == "established" : null,
            filters.GetValueOrDefault("lowStock") is { } status ? Enum.Parse<LowStockStatus>(status, ignoreCase: true) : null);
        return null;
    }

    internal static IResult? ReadMovements(IQueryCollection source, out ListQuery? list, out StockMovementQuery? query)
    {
        query = null;
        if (!ListQuery.TryRead(source, AllowedMovementSorts, MovementFilters, out list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (!TrySearch(list!.Search, out var search))
            return Invalid("search", "Use supported delivery reference text.");
        var filters = list.Filters;
        if (!BusinessDateRange.TryParse(filters.GetValueOrDefault("from"), filters.GetValueOrDefault("to"), out var dates))
            return Invalid("to", "Supply an effective date on or after from.");

        query = new StockMovementQuery(list.Offset, list.PageSize, search,
            !source.ContainsKey("direction") || list.Direction == SortDirection.Descending,
            Id(filters, "materialId"), Id(filters, "supplierId"), filters.GetValueOrDefault("type"), dates!.From, dates.To,
            Id(filters, "jobId"));
        return null;
    }

    internal static IResult Invalid(string field, string message) =>
        ApiProblems.InvalidRequest(new ApiFieldError(field, ApiErrorCodes.InvalidRequest, message));

    private static bool TrySearch(string? input, out string? search)
    {
        search = null;
        if (string.IsNullOrWhiteSpace(input)) return true;
        if (!CatalogueText.TryCreate(input, ListQuery.MaximumSearchLength, out var text)) return false;
        search = text.Display;
        return true;
    }

    private static bool IsUuid(string value) => BusinessMutationTransport.TryUuid(value, out _);
    private static bool IsDate(string value) => TransportDates.TryParseBusinessDate(value, out _);
    private static Guid? Id(IReadOnlyDictionary<string, string> filters, string key) =>
        filters.TryGetValue(key, out var value) ? Guid.ParseExact(value, "D") : null;
}
