using System.Text.Json;
using System.Text.RegularExpressions;
using Inventory.Api.Auth;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Identity;
using Inventory.Infrastructure.Identity;
using Microsoft.AspNetCore.Http.Features;

namespace Inventory.Api.Users;

internal static partial class UserEndpoints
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

    internal static void MapStaffAccountWrites(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Staff administration");
        users.MapPost("", CreateAsync).WithName("CreateStaffAccount").RequirePermissions(PermissionKeys.UsersCreate)
            .Accepts<UserCreateRequest>("application/json").Produces<UserDto>(201)
            .ProducesApiProblems(400, 401, 403, 409, 413, 415).DescribeUserCreate();
        users.MapPost("/{id}/set-status", SetStatusAsync).WithName("SetStaffAccountStatus")
            .RequirePermissions(PermissionKeys.UsersStatusManage)
            .Accepts<UserStatusRequest>("application/json").Produces<UserDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415).DescribeUserId().DescribeUserStatus();
        users.MapPut("/{id}/roles", SetRolesAsync).WithName("SetStaffAccountRoles")
            .RequirePermissions(PermissionKeys.UsersRolesAssign)
            .Accepts<UserRolesRequest>("application/json").Produces<UserDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415).DescribeUserId().DescribeUserRoles();
        users.MapPut("/{id}/email", SetEmailAsync).WithName("SetStaffAccountEmail")
            .RequirePermissions(PermissionKeys.UsersPasswordReset)
            .Accepts<UserEmailRequest>("application/json").Produces<UserDto>()
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415).DescribeUserId().DescribeUserEmail();
        users.MapPost("/{id}/password-reset", SendRecoveryAsync).WithName("SendStaffPasswordLink")
            .RequirePermissions(PermissionKeys.UsersPasswordReset)
            .Accepts<PasswordResetRequest>("application/json").Produces<PasswordResetResponse>(202)
            .ProducesApiProblems(400, 401, 403, 404, 409, 413, 415, 502, 503).DescribeUserId().DescribePasswordLink();
    }

    private static async Task<IResult> CreateAsync(HttpContext http, StaffAccountCreation creation,
        IStaffAccountReader reader, CancellationToken ct)
    {
        var (request, failure) = await ReadBodyAsync<UserCreateRequest>(http, ct);
        if (failure is not null) return failure;
        var errors = new List<ApiFieldError>();
        if (!UsernamePattern().IsMatch(request!.Username))
            errors.Add(new("username", ApiErrorCodes.InvalidRequest,
                "Use 3–64 letters, digits, dots, hyphens or underscores, starting with a letter or digit."));
        var displayName = Text(request.DisplayName, 200, "displayName", errors);
        var reason = Text(request.Reason, 500, "reason", errors);
        var email = request.Email is null ? null : Email(request.Email, errors);
        if (errors.Count != 0) return ApiProblems.InvalidRequest(errors.ToArray());

        var result = await creation.CreateAsync(new StaffAccountCreate(request.Username, displayName!, reason!, email), ct);
        return result.Status switch
        {
            StaffAccountCreateStatus.Created when await reader.ReadAsync(result.AccountId!.Value, ct) is { } row =>
                Results.Created($"/api/v1/users/{row.Id}", UserDto.From(row)),
            StaffAccountCreateStatus.Denied => AuthorizationProblems.Denied(result.Decision),
            StaffAccountCreateStatus.UsernameTaken => ApiProblems.Create(409, UsernameTaken, "The username is already in use.",
                errors: [new ApiFieldError("username", UsernameTaken, "Choose a different username.")]),
            StaffAccountCreateStatus.Rejected => ApiProblems.InvalidRequest(
                new ApiFieldError("username", ApiErrorCodes.InvalidRequest, "The username was rejected.")),
            _ => ApiProblems.ForStatus(500)
        };
    }

    private static async Task<IResult> SetStatusAsync(string id, HttpContext http, AccountSecurityChanges changes,
        IStaffAccountReader reader, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var (request, failure) = await ReadBodyAsync<UserStatusRequest>(http, ct);
        if (failure is not null) return failure;
        var errors = new List<ApiFieldError>();
        var reason = Text(request!.Reason, 500, "reason", errors);
        if (errors.Count != 0) return ApiProblems.InvalidRequest(errors.ToArray());
        return await ChangeAsync(new AccountSecurityChange(key, IsActive: request.IsActive,
            ExpectedVersion: request.ExpectedVersion.Value, Reason: reason), changes, reader, ct);
    }

    private static async Task<IResult> SetRolesAsync(string id, HttpContext http, AccountSecurityChanges changes,
        IStaffAccountReader reader, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var (request, failure) = await ReadBodyAsync<UserRolesRequest>(http, ct);
        if (failure is not null) return failure;
        var errors = new List<ApiFieldError>();
        if (request!.RoleCodes.Count > 5 || request.RoleCodes.Any(role => string.IsNullOrEmpty(role) || role.Length > 64))
            errors.Add(new("roleCodes", ApiErrorCodes.InvalidRequest, "Supply at most five role codes."));
        if (request.AuthorizationReference is { } reference && !ReferencePattern().IsMatch(reference))
            errors.Add(new("authorizationReference", ApiErrorCodes.InvalidRequest,
                "Use up to 128 letters, digits, dots, hyphens or underscores."));
        var reason = Text(request.Reason, 500, "reason", errors);
        if (errors.Count != 0) return ApiProblems.InvalidRequest(errors.ToArray());
        return await ChangeAsync(new AccountSecurityChange(key, RoleCodes: request.RoleCodes,
            ApprovalReference: request.AuthorizationReference, ExpectedVersion: request.ExpectedVersion.Value, Reason: reason),
            changes, reader, ct);
    }

    private static async Task<IResult> SetEmailAsync(string id, HttpContext http, StaffAccountRecovery recovery,
        IStaffAccountReader reader, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var (request, failure) = await ReadBodyAsync<UserEmailRequest>(http, ct);
        if (failure is not null) return failure;
        var errors = new List<ApiFieldError>();
        var email = request!.Email is null ? null : Email(request.Email, errors);
        var reason = Text(request.Reason, 500, "reason", errors);
        if (errors.Count != 0) return ApiProblems.InvalidRequest(errors.ToArray());
        var (status, decision) = await recovery.SetEmailAsync(key, email, request.ExpectedVersion.Value, reason!, ct);
        return status switch
        {
            RecoveryEmailStatus.Changed when await reader.ReadAsync(key, ct) is { } row => Results.Ok(UserDto.From(row)),
            RecoveryEmailStatus.Denied or RecoveryEmailStatus.Hidden => AuthorizationProblems.Denied(decision),
            RecoveryEmailStatus.Stale => ApiProblems.Create(409, StaleVersion, "The account changed. Refresh it before changing it again."),
            RecoveryEmailStatus.Rejected => ApiProblems.InvalidRequest(new ApiFieldError("email", ApiErrorCodes.InvalidRequest, EmailMessage)),
            _ => ApiProblems.ForStatus(404)
        };
    }

    private static async Task<IResult> SendRecoveryAsync(string id, HttpContext http, StaffAccountRecovery recovery, CancellationToken ct)
    {
        if (!BusinessMutationTransport.TryUuid(id, out var key)) return BusinessMutationTransport.InvalidId();
        var (request, failure) = await ReadBodyAsync<PasswordResetRequest>(http, ct);
        if (failure is not null) return failure;
        var errors = new List<ApiFieldError>();
        var reason = Text(request!.Reason, 500, "reason", errors);
        if (errors.Count != 0) return ApiProblems.InvalidRequest(errors.ToArray());
        var result = await recovery.IssueAsync(key, reason!, ct);
        return result.Status switch
        {
            RecoveryIssueStatus.Sent => Results.Json(new PasswordResetResponse(result.Enrollment ? "enrollment" : "reset", result.ExpiresAt!.Value),
                statusCode: 202),
            RecoveryIssueStatus.Denied or RecoveryIssueStatus.Hidden => AuthorizationProblems.Denied(result.Decision),
            RecoveryIssueStatus.Inactive => ApiProblems.Create(409, "recovery.accountInactive",
                "The account is inactive.", "Activate the account before sending a password link."),
            RecoveryIssueStatus.EmailMissing => ApiProblems.Create(409, "recovery.emailMissing",
                "The account has no recovery email.", "Add a recovery email before sending a password link."),
            RecoveryIssueStatus.Unavailable => ApiProblems.Create(503, "recovery.unavailable",
                "Email password links are not configured.", "Ask the system operator to configure email recovery."),
            RecoveryIssueStatus.DeliveryFailed => ApiProblems.Create(502, "recovery.deliveryFailed",
                "The email could not be sent.", "No link was left open. Try again later."),
            _ => ApiProblems.ForStatus(500)
        };
    }

    private static string? Email(string value, List<ApiFieldError> errors)
    {
        var email = StaffAccountRecovery.NormalizeEmail(value);
        if (email is null) errors.Add(new("email", ApiErrorCodes.InvalidRequest, EmailMessage));
        return email;
    }

    private const string EmailMessage = "Enter one email address, such as name@example.com.";

    private static async Task<IResult> ChangeAsync(AccountSecurityChange change, AccountSecurityChanges changes,
        IStaffAccountReader reader, CancellationToken ct)
    {
        var outcome = await changes.ChangeAsync(change, ct);
        if (outcome.Decision != AccessDecision.Allowed) return AuthorizationProblems.Denied(outcome.Decision);
        if (outcome.StaleVersion)
            return ApiProblems.Create(409, StaleVersion, "The account changed. Refresh it before changing it again.");
        return await reader.ReadAsync(change.TargetUserId, ct) is { } row ? Results.Ok(UserDto.From(row)) : ApiProblems.ForStatus(404);
    }

    // Account writes rely on expectedVersion, not stored replay (ADR 027), so they read a bounded body without a key.
    private static async Task<(T? Request, IResult? Failure)> ReadBodyAsync<T>(HttpContext http, CancellationToken ct) where T : class
    {
        if (!http.Request.HasJsonContentType())
            return (null, ApiProblems.Create(415, "request.unsupportedMediaType", "Send a JSON request body."));
        if (http.Request.ContentLength > MaximumBodyBytes)
            return (null, ApiProblems.Create(413, "request.tooLarge", "The account request is too large."));
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaximumBodyBytes;
        try
        {
            if (await http.Request.ReadFromJsonAsync<T>(ct) is { } body) return (body, null);
        }
        catch (JsonException)
        {
            // Every rejected body uses the same sanitized shape.
        }
        catch (BadHttpRequestException error) when (error.StatusCode == 413)
        {
            return (null, ApiProblems.Create(413, "request.tooLarge", "The account request is too large."));
        }
        return (null, ApiProblems.InvalidRequest(new ApiFieldError("body", ApiErrorCodes.InvalidRequest,
            "Supply the documented account fields.")));
    }

    private static string? Text(string value, int maximum, string field, List<ApiFieldError> errors)
    {
        var trimmed = value.Trim();
        if (trimmed.Length is 0 || trimmed.Length > maximum || trimmed.Any(char.IsControl))
        {
            errors.Add(new(field, ApiErrorCodes.InvalidRequest, $"Enter 1–{maximum} characters without control characters."));
            return null;
        }
        return trimmed;
    }

    private const int MaximumBodyBytes = 4096;
    internal const string StaleVersion = "resource.staleVersion";
    internal const string UsernameTaken = "users.usernameTaken";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{2,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex UsernamePattern();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();

    private static IResult UnsupportedQuery() => ApiProblems.InvalidRequest(
        new ApiFieldError("query", ApiErrorCodes.InvalidRequest, "This endpoint does not accept query parameters."));
}
