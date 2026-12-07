using System.Collections.Immutable;

namespace Inventory.Application.Authorization;

public sealed record AccountSecurityChange(
    Guid TargetUserId, bool? IsActive = null, IReadOnlyList<string>? RoleCodes = null, string? ApprovalReference = null,
    long? ExpectedVersion = null, string? Reason = null);

/// <summary>An account change result. A stale expected version is a refresh signal, not an authorization denial.</summary>
public sealed record AccountChangeOutcome(AccessDecision Decision, bool StaleVersion = false);

public sealed record AccountSecurityState(bool IsActive, ImmutableArray<string> RoleCodes);

public sealed record BusinessRoleGrantApproval(string Reference, Guid TargetUserId, ImmutableArray<string> RoleCodes);

// A future approved source must retrieve the reviewed evidence under the current security transaction.
public interface IBusinessRoleGrantApprovalSource
{
    Task<BusinessRoleGrantApproval?> FindApprovedAsync(string reference, CancellationToken cancellationToken);
}

public static class AccountPrivilegeGuard
{
    public static bool RemovesActiveAdministrator(AccountSecurityState current, AccountSecurityState proposed) =>
        current.IsActive && current.RoleCodes.Contains(StaffRoles.SystemAdmin)
        && (!proposed.IsActive || !proposed.RoleCodes.Contains(StaffRoles.SystemAdmin));

    public static AccessDecision Check(Guid actorId, Guid targetId, AccountSecurityState current,
        AccountSecurityState proposed, bool anotherActiveAdministrator)
    {
        if (!KnownUniqueRoles(current.RoleCodes) || !KnownUniqueRoles(proposed.RoleCodes))
        {
            return AccessDecision.InvalidRoleSelection;
        }

        if (!anotherActiveAdministrator && RemovesActiveAdministrator(current, proposed))
        {
            return AccessDecision.LastAdministrator;
        }

        if (actorId == targetId && ((current.IsActive && !proposed.IsActive)
            || !current.RoleCodes.ToHashSet(StringComparer.Ordinal).SetEquals(proposed.RoleCodes)))
        {
            return AccessDecision.SelfPrivilegeChange;
        }

        return AccessDecision.Allowed;
    }

    private static bool KnownUniqueRoles(ImmutableArray<string> roles) =>
        roles.All(StaffRoles.IsPredefined) && roles.Distinct(StringComparer.Ordinal).Count() == roles.Length;
}
