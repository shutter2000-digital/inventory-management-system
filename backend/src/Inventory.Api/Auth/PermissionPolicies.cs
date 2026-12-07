using System.Collections.Immutable;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;

namespace Inventory.Api.Auth;

public static class PermissionPolicies
{
    internal const string SelfService = "staff.self-service";
    internal const string OperationRecovery = "staff.operation-recovery";
    internal const string Prefix = "permission:";

    public static string For(string permission) => Prefix + permission;

    public static TBuilder RequirePermissions<TBuilder>(this TBuilder endpoint, params string[] permissions)
        where TBuilder : IEndpointConventionBuilder => endpoint.RequireAuthorization(Create([.. permissions], any: false));

    public static TBuilder RequireAnyPermission<TBuilder>(this TBuilder endpoint, params string[] alternatives)
        where TBuilder : IEndpointConventionBuilder => endpoint.RequireAuthorization(Create([.. alternatives], any: true));

    internal static AuthorizationPolicy Create(ImmutableArray<string> permissions, bool any) =>
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
            .AddRequirements(new PermissionRequirement(permissions, any)).Build();

    internal static TBuilder AllowPublicEndpoint<TBuilder>(this TBuilder endpoint)
        where TBuilder : IEndpointConventionBuilder => endpoint.WithMetadata(new PublicImsEndpoint());

    internal static void AddStaffAuthorization(this IServiceCollection services)
    {
        var unspecified = new AuthorizationPolicyBuilder().AddRequirements(new ExplicitPolicyRequired()).Build();
        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(unspecified)
            .SetFallbackPolicy(unspecified)
            .AddPolicy(SelfService, policy => policy.RequireAuthenticatedUser().AddRequirements(new StaffSelfService()))
            .AddPolicy(OperationRecovery, policy => policy.RequireAuthenticatedUser().AddRequirements(new StaffOperationRecovery()));
        services.AddSingleton<IAuthorizationPolicyProvider, StaffPermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, StaffPolicyHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, StaffAuthorizationResultHandler>();
        services.AddHttpContextAccessor();
        services.AddScoped<IStaffActorContext, HttpStaffActorContext>();
        services.AddScoped<StaffAuthorization>();
        services.AddSingleton<IAuthorizationDenialAudit, AuthorizationDenialAudit>();
    }

    internal static void UseStaffAuthorization(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var metadata = context.GetEndpoint()?.Metadata;
            if (metadata?.GetMetadata<IAllowAnonymous>() is not null
                && metadata.GetMetadata<PublicImsEndpoint>() is null)
            {
                await StaffAuthorizationResultHandler.DenyAsync(context);
                return;
            }

            await next(context);
        });
        app.UseAuthorization();
        app.Use(CsrfValidation.ProtectUnsafeEndpointAsync);
    }

    private sealed class PublicImsEndpoint : IAllowAnonymous;
}

public sealed record ResourceVisibility(bool IsVisible);

internal sealed record PermissionRequirement(ImmutableArray<string> Permissions, bool Any) : IAuthorizationRequirement;
internal sealed class ExplicitPolicyRequired : IAuthorizationRequirement;
internal sealed class StaffSelfService : IAuthorizationRequirement;
internal sealed class StaffOperationRecovery : IAuthorizationRequirement;

internal sealed class StaffPermissionPolicyProvider(IOptions<AuthorizationOptions> options)
    : DefaultAuthorizationPolicyProvider(options)
{
    public override Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) =>
        policyName.StartsWith(PermissionPolicies.Prefix, StringComparison.Ordinal)
            ? Task.FromResult<AuthorizationPolicy?>(PermissionPolicies.Create(
                [policyName[PermissionPolicies.Prefix.Length..]], any: false))
            : base.GetPolicyAsync(policyName);
}

internal sealed class StaffPolicyHandler(StaffAuthorization authorization) : IAuthorizationHandler
{
    public Task HandleAsync(AuthorizationHandlerContext context)
    {
        var http = context.Resource as HttpContext;
        foreach (var requirement in context.PendingRequirements.ToArray())
        {
            switch (requirement)
            {
                case PermissionRequirement permissions
                    when context.User.Identity?.IsAuthenticated == true
                        && context.Resource is not ResourceVisibility { IsVisible: false }
                        && StaffAuthorization.Check(authorization.Actor, permissions.Permissions, permissions.Any) == AccessDecision.Allowed:
                case StaffSelfService when authorization.Actor is not null
                    && http?.GetEndpoint()?.Metadata.GetMetadata<AllowInitialPasswordChange>() is not null:
                case StaffOperationRecovery when authorization.Actor is { MustChangePassword: false }:
                case ExplicitPolicyRequired when http is not null && http.GetEndpoint() is null:
                    // Unmatched routes can still return a conventional 404.
                    context.Succeed(requirement);
                    break;
            }
        }

        return Task.CompletedTask;
    }
}

internal sealed class StaffAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler defaultHandler = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy,
        PolicyAuthorizationResult result)
    {
        var permissions = policy.Requirements.OfType<PermissionRequirement>();
        if (result.Succeeded && context.GetEndpoint() is not null
            && !policy.Requirements.Any(requirement => requirement is PermissionRequirement or StaffSelfService or StaffOperationRecovery))
        {
            // An authenticated-only or role-based policy is insufficient for business endpoints.
            await DenyAsync(context);
            return;
        }

        if (result.Forbidden)
        {
            var permission = permissions.SelectMany(requirement => requirement.Permissions)
                .FirstOrDefault(PermissionCatalogue.IsKnown);
            await AuditDenialAsync(context, permission);
        }

        await defaultHandler.HandleAsync(next, context, policy, result);
    }

    internal static async Task DenyAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            await AuditDenialAsync(context, permission: null);
            await context.ForbidAsync();
            return;
        }

        await context.ChallengeAsync();
    }

    private static Task AuditDenialAsync(HttpContext context, string? permission) =>
        context.Features.Get<StaffRequestSession>()?.Account.Actor is { } actor
            ? context.RequestServices.GetRequiredService<IAuthorizationDenialAudit>()
                .RecordAsync(actor.UserId, AccessDecision.Forbidden, permission, context.RequestAborted)
            : Task.CompletedTask;
}

internal sealed class HttpStaffActorContext(IHttpContextAccessor accessor, StaffAuthentication authentication) : IStaffActorContext
{
    private StaffRequestSession? Session => accessor.HttpContext?.Features.Get<StaffRequestSession>();

    public StaffActor? Current => Session?.Account.Actor;

    public Task<StaffActor?> RevalidateForMutationAsync(CancellationToken cancellationToken) =>
        Session is { } session
            ? authentication.RevalidateForMutationAsync(session.Reference, cancellationToken)
            : Task.FromResult<StaffActor?>(null);
}

public static class AuthorizationProblems
{
    public static IResult Denied(AccessDecision decision) => decision switch
    {
        AccessDecision.Unauthenticated => ApiProblems.SessionRequired(),
        AccessDecision.PasswordChangeRequired => ApiProblems.Create(403, ApiErrorCodes.PasswordChangeRequired, "Change your password to continue."),
        AccessDecision.ResourceHidden => ApiProblems.ForStatus(404),
        AccessDecision.SelfApproval => ApiProblems.Create(403, ApiErrorCodes.SelfApproval, "An independent approver is required."),
        // The detail lets an account administrator correct the request; it reveals nothing beyond their own grant.
        AccessDecision.SelfPrivilegeChange => PrivilegeDenied("You cannot change your own roles or deactivate your own account."),
        AccessDecision.LastAdministrator => PrivilegeDenied("Another active System Administrator must remain."),
        AccessDecision.InvalidRoleSelection => PrivilegeDenied("Select predefined roles, each once."),
        AccessDecision.RoleGrantNotApproved => PrivilegeDenied(
            "Granting a business role needs verified approval evidence, which is not configured."),
        AccessDecision.Forbidden => ApiProblems.Create(403, ApiErrorCodes.Forbidden, "Access denied."),
        _ => throw new ArgumentOutOfRangeException(nameof(decision))
    };

    private static IResult PrivilegeDenied(string detail) =>
        ApiProblems.Create(403, ApiErrorCodes.PrivilegeChangeDenied, "The account change is forbidden.", detail);
}
