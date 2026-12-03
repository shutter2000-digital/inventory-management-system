using System.Collections.Immutable;

namespace Inventory.Application.Authorization;

public sealed record StaffActor(
    Guid UserId, bool MustChangePassword, ImmutableArray<string> Roles, ImmutableArray<string> Permissions);

public interface IStaffActorContext
{
    StaffActor? Current { get; }

    // The caller has started the mutation transaction and has not locked business records.
    // The provider locks the actor account and rechecks the current session and grants.
    Task<StaffActor?> RevalidateForMutationAsync(CancellationToken cancellationToken);
}

public enum AccessDecision
{
    Allowed,
    Unauthenticated,
    PasswordChangeRequired,
    Forbidden,
    ResourceHidden,
    SelfApproval,
    SelfPrivilegeChange,
    LastAdministrator,
    InvalidRoleSelection,
    RoleGrantNotApproved
}

public sealed class StaffAuthorization(IStaffActorContext actorContext)
{
    public StaffActor? Actor => actorContext.Current;

    public bool HasPermission(string permission) => RequireAll(permission) == AccessDecision.Allowed;

    public AccessDecision RequireAll(params string[] permissions) => Check(Actor, permissions);

    public AccessDecision RequireAny(params string[] alternatives) => Check(Actor, alternatives, any: true);

    public AccessDecision RequireVisible(bool visible, params string[] permissions)
    {
        var decision = RequireAll(permissions);
        return decision == AccessDecision.Allowed && !visible ? AccessDecision.ResourceHidden : decision;
    }

    public Task<StaffActor?> RevalidateForMutationAsync(CancellationToken cancellationToken) =>
        actorContext.RevalidateForMutationAsync(cancellationToken);

    public static AccessDecision Check(StaffActor? actor, IReadOnlyList<string> permissions, bool any = false)
    {
        if (actor is null || actor.UserId == Guid.Empty)
        {
            return AccessDecision.Unauthenticated;
        }

        if (actor.MustChangePassword)
        {
            return AccessDecision.PasswordChangeRequired;
        }

        if (permissions.Count == 0 || permissions.Any(permission => !PermissionCatalogue.IsKnown(permission)))
        {
            return AccessDecision.Forbidden;
        }

        bool HasGrant(string permission) => actor.Permissions.Contains(permission, StringComparer.Ordinal);
        var permitted = any ? permissions.Any(HasGrant) : permissions.All(HasGrant);
        return permitted ? AccessDecision.Allowed : AccessDecision.Forbidden;
    }
}

public interface IAuthorizationDenialAudit
{
    Task RecordAsync(Guid actorId, AccessDecision decision, string? permission, CancellationToken cancellationToken);
}
