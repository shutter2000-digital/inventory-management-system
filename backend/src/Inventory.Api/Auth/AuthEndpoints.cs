using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Infrastructure.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Inventory.Api.Auth;

internal static class AuthEndpoints
{
    private const int CredentialRequestLimit = 16 * 1024;

    internal static void MapStaffAuthentication(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/auth").WithTags("Staff authentication");
        group.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
                TypedResults.Ok(new CsrfResponse(antiforgery.GetAndStoreTokens(context).RequestToken!)))
            .AllowPublicEndpoint().WithMetadata(new AllowInitialPasswordChange()).WithName("GetAuthCsrf")
            .ProducesApiProblems(400);
        group.MapPost("/login", Login).AllowPublicEndpoint().WithName("StaffLogin")
            .RequireRateLimiting(SignInLimits.IpPolicy)
            .Accepts<LoginRequest>("application/json").Produces<SessionDto>()
            .ProducesApiProblems(400, 401, 403, 429);
        group.MapGet("/me", CurrentAccount).RequireAuthorization(PermissionPolicies.SelfService)
            .WithMetadata(new AllowInitialPasswordChange()).WithName("GetStaffSession")
            .Produces<SessionDto>().ProducesApiProblems(400, 401);
        group.MapPost("/logout", Logout).RequireAuthorization(PermissionPolicies.SelfService)
            .WithMetadata(new AllowInitialPasswordChange()).WithName("StaffLogout")
            .Produces(204).ProducesApiProblems(400, 401);
        group.MapPost("/change-password", ChangePassword).RequireAuthorization(PermissionPolicies.SelfService)
            .WithMetadata(new AllowInitialPasswordChange()).WithName("ChangeStaffPassword")
            .Accepts<ChangePasswordRequest>("application/json").Produces<PasswordChangeResponse>()
            .ProducesApiProblems(400, 401);
        group.MapPost("/complete-recovery", CompleteRecovery).AllowPublicEndpoint().WithName("CompleteStaffRecovery")
            .RequireRateLimiting(SignInLimits.IpPolicy)
            .Accepts<CompleteRecoveryRequest>("application/json").Produces<PasswordChangeResponse>()
            .ProducesApiProblems(400, 404, 429)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Description = "Sets a password with the one-time secret from an emailed setup or reset link. " +
                    "Invalid, used, withdrawn or expired links, and inactive accounts, return 400 recovery.invalidToken. " +
                    "A password the policy rejects returns 400 request.invalid on newPassword and leaves the link usable. " +
                    "Success signs the account out everywhere; the person then signs in. Returns 404 when email recovery is " +
                    "not configured.";
                return Task.CompletedTask;
            });
    }

    private static async Task<IResult> CompleteRecovery(HttpContext context, StaffAccountRecovery recovery)
    {
        // Disabled deployments keep the route indistinguishable from an absent one.
        if (!recovery.IsConfigured) return ApiProblems.ForStatus(404);
        var request = await ReadCredentialsAsync<CompleteRecoveryRequest>(context);
        if (request is null || request.Token is not { Length: > 0 and <= 128 } || !ValidPasswordInput(request.NewPassword))
        {
            return ApiProblems.InvalidRequest(
                new ApiFieldError("body", ApiErrorCodes.InvalidRequest, "Supply the link token and a new password."));
        }

        var result = await recovery.CompleteAsync(request.Token, request.NewPassword!, context.RequestAborted);
        switch (result.Status)
        {
            case RecoveryCompletionStatus.Completed:
                await ClearCookiesAsync(context);
                return TypedResults.Ok(new PasswordChangeResponse(true));
            case RecoveryCompletionStatus.RejectedPassword:
                return ApiProblems.InvalidRequest(new ApiFieldError("newPassword", ApiErrorCodes.InvalidRequest,
                    "Choose a longer or less common password."));
            case RecoveryCompletionStatus.Unavailable:
                return ApiProblems.ForStatus(404);
            default:
                return ApiProblems.Create(400, "recovery.invalidToken", "This link is invalid or has expired.",
                    "Ask an administrator to send a new link.");
        }
    }

    private static async Task<IResult> Login(HttpContext context, StaffAuthentication authentication,
        ILookupNormalizer normalizer, SignInLimits limits)
    {
        var request = await ReadCredentialsAsync<LoginRequest>(context);
        if (request is null || string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > 256
            || !ValidPasswordInput(request.Password))
        {
            return InvalidCredentialBody();
        }

        var username = request.Username.Trim();
        using var lease = limits.AcquireForAccount(normalizer.NormalizeName(username)!);
        if (!lease.IsAcquired)
        {
            return SignInLimits.Rejected(context, lease);
        }

        var priorSession = context.Features.Get<StaffRequestSession>();
        var result = await authentication.StartSessionAsync(username, request.Password!, priorSession?.Reference, context.RequestAborted);
        if (result is null)
        {
            return ApiProblems.InvalidCredentials();
        }

        RotateCsrf(context);
        await context.SignInAsync(AuthConfiguration.Scheme, StaffCookieEvents.TicketFor(result.SessionReference),
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = result.AbsoluteExpiresAt, AllowRefresh = false });
        return TypedResults.Ok(SessionDto.From(result.Account));
    }

    private static IResult CurrentAccount(HttpContext context) => context.Features.Get<StaffRequestSession>() is { } session
        ? TypedResults.Ok(SessionDto.From(session.Account))
        : ApiProblems.SessionRequired();

    private static async Task<IResult> Logout(HttpContext context, StaffAuthentication authentication)
    {
        if (context.Features.Get<StaffRequestSession>() is not { } session)
        {
            return ApiProblems.SessionRequired();
        }

        // The active cookie may have been concurrently revoked after authentication.
        await authentication.LogoutAsync(session.Reference, context.RequestAborted);
        await ClearCookiesAsync(context);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ChangePassword(HttpContext context, StaffAuthentication authentication)
    {
        if (context.Features.Get<StaffRequestSession>() is not { } session)
        {
            return ApiProblems.SessionRequired();
        }

        var request = await ReadCredentialsAsync<ChangePasswordRequest>(context);
        if (request is null || !ValidPasswordInput(request.CurrentPassword) || !ValidPasswordInput(request.NewPassword))
        {
            return InvalidCredentialBody();
        }

        var result = await authentication.ChangePasswordAsync(session.Reference, request.CurrentPassword!,
            request.NewPassword!, context.RequestAborted);
        switch (result)
        {
            case StaffPasswordChangeResult.Success:
                await ClearCookiesAsync(context);
                return TypedResults.Ok(new PasswordChangeResponse(true));
            case StaffPasswordChangeResult.InvalidSession:
                await ClearCookiesAsync(context);
                return ApiProblems.SessionRequired();
            case StaffPasswordChangeResult.InvalidCredentials:
                return ApiProblems.InvalidCredentials();
            default:
                return ApiProblems.InvalidRequest();
        }
    }

    private static async Task<T?> ReadCredentialsAsync<T>(HttpContext context) where T : class
    {
        if (!context.Request.HasJsonContentType() || context.Request.ContentLength > CredentialRequestLimit)
        {
            return null;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit
            && (limit.MaxRequestBodySize is null || limit.MaxRequestBodySize > CredentialRequestLimit))
        {
            limit.MaxRequestBodySize = CredentialRequestLimit;
        }

        try
        {
            return await context.Request.ReadFromJsonAsync<T>(context.RequestAborted);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return null;
        }
    }

    private static bool ValidPasswordInput(string? value) => value is { Length: > 0 and <= 1024 };

    private static IResult InvalidCredentialBody() => ApiProblems.InvalidRequest(
        new ApiFieldError("body", ApiErrorCodes.InvalidRequest, "Supply the documented credential fields."));

    private static void RotateCsrf(HttpContext context)
    {
        var cookie = context.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie;
        context.Response.Cookies.Delete(cookie.Name!, cookie.Build(context));
    }

    private static async Task ClearCookiesAsync(HttpContext context)
    {
        await context.SignOutAsync(AuthConfiguration.Scheme);
        RotateCsrf(context);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record LoginRequest(
    [property: JsonRequired, StringLength(256, MinimumLength = 1)] string Username,
    [property: JsonRequired, StringLength(1024, MinimumLength = 1)] string Password);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ChangePasswordRequest(
    [property: JsonRequired, StringLength(1024, MinimumLength = 1)] string CurrentPassword,
    [property: JsonRequired, StringLength(1024, MinimumLength = 1)] string NewPassword);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CompleteRecoveryRequest(
    [property: JsonRequired, StringLength(128, MinimumLength = 1)] string Token,
    [property: JsonRequired, StringLength(1024, MinimumLength = 1)] string NewPassword);
internal sealed record CsrfResponse([property: JsonRequired, MinLength(1)] string RequestToken);
internal sealed record PasswordChangeResponse(bool RequiresSignIn);

internal sealed record SessionDto(Guid UserId, string Username, string DisplayName, ImmutableArray<string> Roles,
    ImmutableArray<string> Permissions, bool MustChangePassword)
{
    internal static SessionDto From(StaffSession account) =>
        new(account.UserId, account.Username, account.DisplayName, account.Roles, account.Permissions, account.MustChangePassword);
}
