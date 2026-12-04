using Inventory.Api.Contracts;
using Inventory.Application.Catalogue;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Catalogue;

internal enum CatalogueListScope
{
    Materials,
    Options,
    Lookup,
    UnitLookup
}

internal static class CatalogueQueries
{
    private static readonly HashSet<string> SortKeys = new(StringComparer.Ordinal) { "code", "name" };
    private static readonly HashSet<string> NameSort = new(StringComparer.Ordinal) { "name" };
    private static readonly Dictionary<string, Func<string, bool>> NoFilters = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Func<string, bool>> ActiveFilters = new(StringComparer.Ordinal)
    {
        ["active"] = static value => value is "true" or "false"
    };
    private static readonly Dictionary<string, Func<string, bool>> MaterialFilters = new(ActiveFilters, StringComparer.Ordinal)
    {
        ["categoryId"] = static value => CatalogueEndpoints.TryUuid(value, out _),
        ["openingStatus"] = static value => value is "pending" or "established"
    };

    internal static bool TryRead(IQueryCollection source, CatalogueListScope scope,
        out ListQuery? list, out CatalogueQuery? query, out IResult? failure)
    {
        query = null;
        failure = null;
        var filters = scope switch
        {
            CatalogueListScope.Materials => MaterialFilters,
            CatalogueListScope.Options => ActiveFilters,
            _ => NoFilters
        };
        if (!ListQuery.TryRead(source, scope == CatalogueListScope.UnitLookup ? NameSort : SortKeys,
            filters, out list, out var errors))
        {
            failure = ApiProblems.InvalidRequest(errors.ToArray());
            return false;
        }

        string? search = null;
        if (!string.IsNullOrWhiteSpace(list!.Search))
        {
            if (!CatalogueText.TryCreate(list.Search, ListQuery.MaximumSearchLength, out var normalized))
            {
                failure = ApiProblems.InvalidRequest(new ApiFieldError("search", ApiErrorCodes.InvalidRequest, "Use supported search text."));
                return false;
            }
            search = normalized.Display;
        }

        query = new CatalogueQuery(list.Offset, list.PageSize, search, list.Sort, list.Direction == SortDirection.Descending,
            list.Filters.TryGetValue("active", out var active) ? active == "true" : null,
            list.Filters.TryGetValue("categoryId", out var category) ? Guid.ParseExact(category, "D") : null,
            list.Filters.TryGetValue("openingStatus", out var opening) ? opening == "established" : null);
        return true;
    }
}
