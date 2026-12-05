using System.Globalization;
using System.Text.Json.Serialization;

namespace Inventory.Api.Contracts;

public sealed record PageResponse<T>(
    [property: JsonRequired] IReadOnlyList<T> Items,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int Page,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int PageSize,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int TotalCount);

public sealed record ListQuery(int Page, int PageSize, int Offset, string? Search, string? Sort,
    SortDirection Direction, IReadOnlyDictionary<string, string> Filters)
{
    public const int DefaultPageSize = 25;
    public const int MaximumPageSize = 100;
    public const int MaximumOffset = 100_000;
    public const int MaximumSearchLength = 128;

    public static bool TryRead(IQueryCollection query, IReadOnlySet<string> allowedSorts,
        IReadOnlyDictionary<string, Func<string, bool>> allowedFilters,
        out ListQuery? result, out IReadOnlyList<ApiFieldError> errors)
    {
        var issues = new List<ApiFieldError>();
        var page = ReadPositiveInt(query, "page", 1, int.MaxValue, issues);
        var size = ReadPositiveInt(query, "pageSize", DefaultPageSize, MaximumPageSize, issues);
        var offset = ((long)page - 1) * size;
        if (offset > MaximumOffset)
        {
            Invalid(issues, "page", "The requested offset exceeds 100,000 items.");
        }

        var search = ReadOne(query, "search", issues);
        if (search is { Length: > MaximumSearchLength })
        {
            Invalid(issues, "search", "Search may contain at most 128 characters.");
        }

        var sort = ReadOne(query, "sort", issues);
        if (sort is not null && !allowedSorts.Contains(sort))
        {
            Invalid(issues, "sort", "Use a supported sort key.");
        }

        var direction = ReadOne(query, "direction", issues);
        if (direction is not null and not "asc" and not "desc")
        {
            Invalid(issues, "direction", "Use asc or desc.");
        }

        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in query.Keys.Where(key => key is not ("page" or "pageSize" or "search" or "sort" or "direction")))
        {
            var value = ReadOne(query, key, issues);
            if (!allowedFilters.TryGetValue(key, out var validate))
            {
                Invalid(issues, "query", "Use supported query parameters.");
            }
            else if (value is not null && validate(value))
            {
                filters.Add(key, value);
            }
            else
            {
                Invalid(issues, key, "Use a supported filter value.");
            }
        }

        errors = issues;
        result = issues.Count == 0
            ? new ListQuery(page, size, (int)offset, search, sort,
                direction == "desc" ? SortDirection.Descending : SortDirection.Ascending, filters)
            : null;
        return result is not null;
    }

    private static int ReadPositiveInt(IQueryCollection query, string name, int fallback, int maximum, List<ApiFieldError> issues)
    {
        var text = ReadOne(query, name, issues);
        if (text is null)
        {
            return fallback;
        }

        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 && value <= maximum)
        {
            return value;
        }

        Invalid(issues, name, $"Use a positive integer no greater than {maximum}.");
        return fallback;
    }

    private static string? ReadOne(IQueryCollection query, string key, List<ApiFieldError> issues)
    {
        if (!query.TryGetValue(key, out var values))
        {
            return null;
        }

        if (values.Count == 1)
        {
            return values[0];
        }

        Invalid(issues, "query", "Supply each query parameter once.");
        return null;
    }

    private static void Invalid(List<ApiFieldError> errors, string path, string message) =>
        errors.Add(new ApiFieldError(path, ApiErrorCodes.InvalidRequest, message));
}

public enum SortDirection
{
    Ascending,
    Descending
}
