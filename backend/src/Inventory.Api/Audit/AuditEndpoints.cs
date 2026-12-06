using System.Text.RegularExpressions;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Audit;
using Inventory.Application.Authorization;

namespace Inventory.Api.Audit;

/// <summary>
/// Read-only audit history. Business and security records are separate resources with separate permissions;
/// holding one permission never grants the other. No route changes recorded history.
/// </summary>
internal static partial class AuditEndpoints
{
    internal const int MaximumTargetIdLength = 128;

    private static readonly HashSet<string> Sorts = new(StringComparer.Ordinal) { "recordedAt" };
    private static readonly Dictionary<string, Func<string, bool>> Filters = new(StringComparer.Ordinal)
    {
        ["actorId"] = static value => Guid.TryParseExact(value, "D", out _),
        ["action"] = static value => value.Length <= 128 && ActionPattern().IsMatch(value),
        ["targetType"] = static value => TargetTypePattern().IsMatch(value),
        ["targetId"] = static value => value.Length is > 0 and <= MaximumTargetIdLength && !value.Any(char.IsControl),
        ["from"] = static value => TransportDates.TryParseUtcTimestamp(value, out _),
        ["to"] = static value => TransportDates.TryParseUtcTimestamp(value, out _)
    };

    internal static void MapAuditReads(this RouteGroupBuilder api)
    {
        var audit = api.MapGroup("/audit").WithTags("Audit");
        audit.MapGet("/business", BusinessAsync).WithName("ListBusinessAuditEvents")
            .RequirePermissions(PermissionKeys.AuditBusinessRead)
            .Produces<PageResponse<BusinessAuditEventDto>>().ProducesApiProblems(400, 401, 403).DescribeAuditList("business");
        audit.MapGet("/security", SecurityAsync).WithName("ListSecurityAuditEvents")
            .RequirePermissions(PermissionKeys.AuditSecurityRead)
            .Produces<PageResponse<SecurityAuditEventDto>>().ProducesApiProblems(400, 401, 403).DescribeAuditList("security");
    }

    private static async Task<IResult> BusinessAsync(HttpContext http, StaffAuthorization auth, IAuditReader reader, CancellationToken ct)
    {
        var decision = auth.RequireAll(PermissionKeys.AuditBusinessRead);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (!TryRead(http.Request.Query, out var list, out var query, out var problem)) return problem!;
        var page = await reader.ListBusinessAsync(query!, ct);
        return Results.Ok(new PageResponse<BusinessAuditEventDto>(
            page.Items.Select(BusinessAuditEventDto.From).ToArray(), list!.Page, list.PageSize, page.TotalCount));
    }

    private static async Task<IResult> SecurityAsync(HttpContext http, StaffAuthorization auth, IAuditReader reader, CancellationToken ct)
    {
        var decision = auth.RequireAll(PermissionKeys.AuditSecurityRead);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (!TryRead(http.Request.Query, out var list, out var query, out var problem)) return problem!;
        var page = await reader.ListSecurityAsync(query!, ct);
        return Results.Ok(new PageResponse<SecurityAuditEventDto>(
            page.Items.Select(SecurityAuditEventDto.From).ToArray(), list!.Page, list.PageSize, page.TotalCount));
    }

    private static bool TryRead(IQueryCollection input, out ListQuery? list, out AuditQuery? query, out IResult? problem)
    {
        query = null;
        problem = null;
        if (!ListQuery.TryRead(input, Sorts, Filters, out list, out var errors))
        {
            problem = ApiProblems.InvalidRequest(errors.ToArray());
            return false;
        }

        // Audit payloads are not text-searchable: filters are exact so unauthorized content cannot be probed.
        if (list!.Search is not null)
        {
            problem = ApiProblems.InvalidRequest(
                new ApiFieldError("search", ApiErrorCodes.InvalidRequest, "Audit history supports exact filters, not search."));
            return false;
        }

        DateTimeOffset? from = list.Filters.TryGetValue("from", out var start) && TransportDates.TryParseUtcTimestamp(start, out var a) ? a : null;
        DateTimeOffset? to = list.Filters.TryGetValue("to", out var end) && TransportDates.TryParseUtcTimestamp(end, out var b) ? b : null;
        if (from is not null && to is not null && from >= to)
        {
            problem = ApiProblems.InvalidRequest(new ApiFieldError("to", ApiErrorCodes.InvalidRequest, "Use a to instant later than from."));
            return false;
        }

        query = new AuditQuery(list.Offset, list.PageSize,
            list.Filters.TryGetValue("actorId", out var actor) ? Guid.ParseExact(actor, "D") : null,
            list.Filters.GetValueOrDefault("action"), list.Filters.GetValueOrDefault("targetType"),
            list.Filters.GetValueOrDefault("targetId"), from, to,
            // Newest first unless the caller explicitly asks for ascending order.
            Ascending: input.ContainsKey("direction") && list.Direction == SortDirection.Ascending);
        return true;
    }

    // Business actions are operation names (PostStockReceipt); security actions are dotted (auth.signIn.succeeded).
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*(\\.[A-Za-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ActionPattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex TargetTypePattern();
}
