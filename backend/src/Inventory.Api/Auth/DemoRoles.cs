using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Api.Users;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Identity;

namespace Inventory.Api.Auth;

internal static class DemoRoles
{
    internal static void MapDemoRoles(this RouteGroupBuilder demo)
    {
        var roles = demo.MapGroup("/demo-roles");
        roles.MapGet("/{id:guid}", ReadTarget).RequirePermissions(PermissionKeys.AuditBusinessRead);
        roles.MapPost("/{id:guid}/approve", Approve).RequirePermissions(PermissionKeys.AuditBusinessRead);
        roles.MapPost("/{id:guid}/preview", Preview).RequirePermissions(PermissionKeys.UsersRead, PermissionKeys.UsersRolesAssign);
        roles.MapPost("/{id:guid}/apply", Apply).RequirePermissions(PermissionKeys.UsersRead, PermissionKeys.UsersRolesAssign);
    }

    private static async Task<IResult> ReadTarget(Guid id, DemoRoleApprovals approvals, CancellationToken ct) =>
        await approvals.FindTargetAsync(id, ct) is { } target ? TypedResults.Ok(UserDto.From(target)) : Results.NotFound();

    private static async Task<IResult> Approve(Guid id, HttpContext http, DemoRoleApprovals approvals)
    {
        var request = await AuthEndpoints.ReadCredentialsAsync<RoleApprovalRequest>(http);
        if (request?.RoleCodes is not { Length: <= 3 } roles || !roles.All(DemoRoleApprovals.IsDemoRole)
            || roles.Distinct(StringComparer.Ordinal).Count() != roles.Length
            || request.Reason is not { Length: > 0 and <= 500 } reason || string.IsNullOrWhiteSpace(reason)
            || reason.Any(char.IsControl))
            return ApiProblems.InvalidRequest();

        var (failure, proof) = await approvals.ApproveAsync(id, request.ExpectedVersion.Value, roles,
            reason.Trim(), http.RequestAborted);
        return failure is null ? TypedResults.Ok(new RoleApprovalProof(proof!))
            : ApiProblems.Create(failure.Status, failure.Code, failure.Title);
    }

    private static async Task<IResult> Preview(Guid id, HttpContext http, DemoRoleApprovals approvals)
    {
        var request = await AuthEndpoints.ReadCredentialsAsync<RoleApprovalProof>(http);
        if (request?.Proof is not { Length: > 0 and <= 4096 } proof) return ApiProblems.InvalidRequest();
        return await approvals.PreviewAsync(id, proof, http.RequestAborted) is { } approved
            ? TypedResults.Ok(approved)
            : ApiProblems.Create(403, "users.roleApprovalRequired", "A current independent approval for this account is required.");
    }

    private static async Task<IResult> Apply(Guid id, HttpContext http, DemoRoleApprovals approvals, StaffAccountCommands commands)
    {
        var request = await AuthEndpoints.ReadCredentialsAsync<RoleApprovalProof>(http);
        if (request?.Proof is not { Length: > 0 and <= 4096 } proof) return ApiProblems.InvalidRequest();
        var outcome = await commands.ApplyDemoRolesAsync(id, proof, approvals, http.RequestAborted);
        return BusinessMutationTransport.Write(http, outcome, UserDto.From);
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record RoleApprovalRequest([property: JsonRequired] RevisionString ExpectedVersion,
        [property: JsonRequired] string[] RoleCodes, [property: JsonRequired] string Reason);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record RoleApprovalProof([property: JsonRequired] string Proof);
}
