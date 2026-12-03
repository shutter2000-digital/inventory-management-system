using System.Security.Claims;
using Inventory.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Npgsql;

namespace Inventory.Api.Auth;

internal sealed class StaffRequestSession(StaffSession account, string reference)
{
    internal StaffSession Account { get; } = account;
    internal string Reference { get; } = reference;
}

internal sealed class AllowInitialPasswordChange;

internal sealed class StaffCookieEvents(StaffAuthentication authentication, AuthCookieProfile profile) : CookieAuthenticationEvents
{
    private const string ReferenceClaim = "ims.sessionReference";

    internal static ClaimsPrincipal TicketFor(string reference) => new(
        new ClaimsIdentity([new Claim(ReferenceClaim, reference)], AuthConfiguration.Scheme));

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var reference = context.Principal?.FindFirstValue(ReferenceClaim);
        if (reference is null || !profile.Allows(context.Request))
        {
            context.RejectPrincipal();
            return;
        }

        StaffSession? account;
        try
        {
            account = await authentication.ValidateSessionAsync(reference, context.HttpContext.RequestAborted);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException)
        {
            // A database outage cannot authenticate a previously issued reference.
            context.RejectPrincipal();
            return;
        }

        if (account is null)
        {
            context.RejectPrincipal();
            return;
        }

        var identity = new ClaimsIdentity(AuthConfiguration.Scheme);
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, account.UserId.ToString()));
        identity.AddClaim(new Claim(ClaimTypes.Name, account.Username));
        identity.AddClaims(account.Roles.Select(role => new Claim(ClaimTypes.Role, role)));
        context.ReplacePrincipal(new ClaimsPrincipal(identity));
        context.HttpContext.Features.Set(new StaffRequestSession(account, reference));
    }

    public override Task RedirectToLogin(Microsoft.AspNetCore.Authentication.RedirectContext<CookieAuthenticationOptions> context)
    {
        context.Response.Headers.CacheControl = "no-store";
        return AuthProblems.SessionRequired().ExecuteAsync(context.HttpContext);
    }

    public override Task RedirectToAccessDenied(Microsoft.AspNetCore.Authentication.RedirectContext<CookieAuthenticationOptions> context) =>
        AuthProblems.Create(403, "auth.forbidden", "Access denied.").ExecuteAsync(context.HttpContext);
}

internal static class AuthProblems
{
    internal static IResult Create(int status, string code, string title) =>
        Results.Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });

    internal static IResult InvalidCredentials() => Create(401, "auth.invalidCredentials", "The credentials could not be verified.");
    internal static IResult InvalidRequest() => Create(400, "request.invalid", "Check the submitted request.");
    internal static IResult SessionRequired() => Create(401, "auth.required", "Sign in to continue.");
}
