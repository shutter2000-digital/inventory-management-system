using System.Net;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Identity;
using Inventory.Infrastructure.Persistence;
using Npgsql;

namespace Inventory.Api.Auth;

internal static class DemoCredentials
{
    private static readonly string[] IssuePermissions = [PermissionKeys.UsersRead, PermissionKeys.UsersPasswordReset];

    internal static void MapDemoIdentity(this RouteGroupBuilder api, WebApplication app)
    {
        if (!app.Environment.IsDevelopment() || !app.Configuration.GetValue<bool>("Identity:DemoCredentialHandoff")) return;
        var connection = new NpgsqlConnectionStringBuilder(DatabaseConnections.Runtime(app.Configuration));
        if (connection.Database != "ims_demo" || connection.Host is not ("127.0.0.1" or "localhost" or "::1")) return;

        var demo = api.MapGroup("/auth").ExcludeFromDescription()
            .AddEndpointFilter(async (invocation, next) =>
            {
                var http = invocation.HttpContext;
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                var address = http.Connection.RemoteIpAddress;
                return address is not null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
                    ? await next(invocation) : Results.NotFound();
            });
        demo.MapPost("/demo-credentials/{id:guid}/issue", Issue).RequirePermissions(IssuePermissions).RequireRateLimiting(SignInLimits.IpPolicy);
        demo.MapPost("/demo-credentials/complete", Complete).AllowPublicEndpoint().RequireRateLimiting(SignInLimits.IpPolicy);
        demo.MapDemoRoles();
    }

    private static async Task<IResult> Issue(Guid id, HttpContext http, StaffAuthorization authorization,
        StaffAuthentication authentication)
    {
        var request = await AuthEndpoints.ReadCredentialsAsync<DemoCredentialIssue>(http);
        if (request?.IdentityVerified != true) return ApiProblems.InvalidRequest();
        var (decision, token) = await authentication.IssueDemoCredentialAsync(id, authorization, http.RequestAborted);
        return decision == AccessDecision.Allowed && token is not null
            ? TypedResults.Ok(new DemoCredentialLink(id, token))
            : AuthorizationProblems.Denied(decision);
    }

    private static async Task<IResult> Complete(HttpContext http, StaffAuthentication authentication)
    {
        var request = await AuthEndpoints.ReadCredentialsAsync<DemoCredentialCompletion>(http);
        if (request is null || request.AccountId == Guid.Empty || request.Token is not { Length: > 0 and <= 2048 }
            || request.Password is not { Length: > 0 and <= 1024 })
            return ApiProblems.InvalidRequest();

        var result = await authentication.CompleteDemoCredentialAsync(request.AccountId, request.Token,
            request.Password, http.RequestAborted);
        if (result == StaffCredentialResult.RejectedPassword) return ApiProblems.InvalidRequest();
        if (result != StaffCredentialResult.Success)
            return ApiProblems.Create(400, "auth.invalidCredentialLink", "This credential link is invalid or expired.");

        await AuthEndpoints.ClearCookiesAsync(http);
        return TypedResults.NoContent();
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record DemoCredentialIssue([property: JsonRequired] bool IdentityVerified);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record DemoCredentialCompletion([property: JsonRequired] Guid AccountId,
        [property: JsonRequired] string Token, [property: JsonRequired] string Password);

    private sealed record DemoCredentialLink(Guid AccountId, string Token);
}
