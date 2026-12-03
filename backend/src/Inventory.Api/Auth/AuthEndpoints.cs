using System.Text.Json;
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

    internal static void MapStaffAuthentication(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/auth").WithTags("Staff authentication");
        group.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
                TypedResults.Ok(new CsrfResponse(antiforgery.GetAndStoreTokens(context).RequestToken!)))
            .AllowAnonymous().WithMetadata(new AllowInitialPasswordChange()).WithName("GetAuthCsrf");
        group.MapPost("/login", Login).AllowAnonymous().WithName("StaffLogin")
            .RequireRateLimiting(SignInLimits.IpPolicy).AddEndpointFilter(ValidateCsrf)
            .Accepts<LoginRequest>("application/json").Produces<SessionDto>()
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(403).ProducesProblem(429);
        group.MapGet("/me", CurrentAccount).RequireAuthorization()
            .WithMetadata(new AllowInitialPasswordChange()).WithName("GetStaffSession")
            .Produces<SessionDto>().ProducesProblem(401);
        group.MapPost("/logout", Logout).RequireAuthorization().AddEndpointFilter(ValidateCsrf)
            .WithMetadata(new AllowInitialPasswordChange()).WithName("StaffLogout")
            .Produces(204).ProducesProblem(400).ProducesProblem(401);
        group.MapPost("/change-password", ChangePassword).RequireAuthorization().AddEndpointFilter(ValidateCsrf)
            .WithMetadata(new AllowInitialPasswordChange()).WithName("ChangeStaffPassword")
            .Accepts<ChangePasswordRequest>("application/json").Produces<PasswordChangeResponse>()
            .ProducesProblem(400).ProducesProblem(401);
    }

    private static async Task<IResult> Login(HttpContext context, StaffAuthentication authentication,
        ILookupNormalizer normalizer, SignInLimits limits)
    {
        var request = await ReadCredentialsAsync<LoginRequest>(context);
        if (request is null || string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > 256
            || !ValidPasswordInput(request.Password))
        {
            return AuthProblems.InvalidRequest();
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
            return AuthProblems.InvalidCredentials();
        }

        RotateCsrf(context);
        await context.SignInAsync(AuthConfiguration.Scheme, StaffCookieEvents.TicketFor(result.SessionReference),
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = result.AbsoluteExpiresAt, AllowRefresh = false });
        return TypedResults.Ok(SessionDto.From(result.Account));
    }

    private static IResult CurrentAccount(HttpContext context) => context.Features.Get<StaffRequestSession>() is { } session
        ? TypedResults.Ok(SessionDto.From(session.Account))
        : AuthProblems.SessionRequired();

    private static async Task<IResult> Logout(HttpContext context, StaffAuthentication authentication)
    {
        if (context.Features.Get<StaffRequestSession>() is not { } session)
        {
            return AuthProblems.SessionRequired();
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
            return AuthProblems.SessionRequired();
        }

        var request = await ReadCredentialsAsync<ChangePasswordRequest>(context);
        if (request is null || !ValidPasswordInput(request.CurrentPassword) || !ValidPasswordInput(request.NewPassword))
        {
            return AuthProblems.InvalidRequest();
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
                return AuthProblems.SessionRequired();
            case StaffPasswordChangeResult.InvalidCredentials:
                return AuthProblems.InvalidCredentials();
            default:
                return AuthProblems.InvalidRequest();
        }
    }

    private static async ValueTask<object?> ValidateCsrf(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var token = http.Request.Headers[AuthConfiguration.CsrfHeader];
        if (token.Count != 1 || string.IsNullOrWhiteSpace(token[0]))
        {
            return AuthProblems.Create(400, "csrf.invalid", "The antiforgery token is missing or invalid.");
        }

        try
        {
            await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return AuthProblems.Create(400, "csrf.invalid", "The antiforgery token is missing or invalid.");
        }

        return await next(context);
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

internal sealed record LoginRequest(string? Username, string? Password);
internal sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
internal sealed record CsrfResponse(string RequestToken);
internal sealed record PasswordChangeResponse(bool RequiresSignIn);

internal sealed record SessionDto(Guid UserId, string Username, string DisplayName, string[] Roles,
    string[] Permissions, bool MustChangePassword)
{
    internal static SessionDto From(StaffSession account) =>
        new(account.UserId, account.Username, account.DisplayName, account.Roles, [], account.MustChangePassword);
}
