using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Identity;

namespace Inventory.Api.Users;

internal static class UserEndpoints
{
    private static readonly HashSet<string> Sorts = new(StringComparer.Ordinal) { "username", "displayName" };
    private static readonly Dictionary<string, Func<string, bool>> Filters = new(StringComparer.Ordinal)
    {
        ["active"] = static value => value is "true" or "false"
    };

    internal static void MapStaffAccountReads(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Staff administration");
        users.MapGet("", ListAsync).WithName("ListStaffAccounts").RequirePermissions(PermissionKeys.UsersRead)
            .Produces<PageResponse<UserDto>>().ProducesApiProblems(400, 401, 403).DescribeUserList();
        users.MapGet("/{id}", ReadAsync).WithName("GetStaffAccount").RequirePermissions(PermissionKeys.UsersRead)
            .Produces<UserDto>().ProducesApiProblems(400, 401, 403, 404).DescribeUserId();
        api.MapGet("/roles", RolesAsync).WithTags("Staff administration").WithName("ListStaffRoles")
            .RequireAnyPermission(PermissionKeys.UsersRead, PermissionKeys.UsersRolesAssign)
            .Produces<RoleDto[]>().ProducesApiProblems(400, 401, 403);
    }

    private static async Task<IResult> ListAsync(HttpContext http, StaffAuthorization auth, IStaffAccountReader reader, CancellationToken ct)
    {
        var decision = auth.RequireAll(PermissionKeys.UsersRead);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (!ListQuery.TryRead(http.Request.Query, Sorts, Filters, out var list, out var errors))
            return ApiProblems.InvalidRequest(errors.ToArray());
        if (list!.Search?.Any(char.IsControl) == true)
            return ApiProblems.InvalidRequest(new ApiFieldError("search", ApiErrorCodes.InvalidRequest, "Use search text without control characters."));
        var query = new StaffAccountQuery(list.Offset, list.PageSize, list.Search,
            list.Filters.TryGetValue("active", out var active) ? active == "true" : null,
            list.Sort == "displayName", list.Direction == SortDirection.Descending);
        var page = await reader.ListAsync(query, ct);
        return Results.Ok(new PageResponse<UserDto>(page.Items.Select(UserDto.From).ToArray(), list.Page, list.PageSize, page.TotalCount));
    }

    private static async Task<IResult> ReadAsync(string id, HttpContext http, StaffAuthorization auth,
        IStaffAccountReader reader, CancellationToken ct)
    {
        var decision = auth.RequireAll(PermissionKeys.UsersRead);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (http.Request.Query.Count != 0) return UnsupportedQuery();
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        return await reader.ReadAsync(key, ct) is { } row ? Results.Ok(UserDto.From(row)) : ApiProblems.ForStatus(404);
    }

    private static async Task<IResult> RolesAsync(HttpContext http, StaffAuthorization auth, IStaffAccountReader reader, CancellationToken ct)
    {
        var decision = auth.RequireAny(PermissionKeys.UsersRead, PermissionKeys.UsersRolesAssign);
        if (decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(decision);
        if (http.Request.Query.Count != 0) return UnsupportedQuery();
        return Results.Ok((await reader.RolesAsync(ct)).Select(RoleDto.From).ToArray());
    }

    private static IResult UnsupportedQuery() => ApiProblems.InvalidRequest(
        new ApiFieldError("query", ApiErrorCodes.InvalidRequest, "This endpoint does not accept query parameters."));
}
