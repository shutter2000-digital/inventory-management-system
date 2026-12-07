using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Identity;

public sealed class AccountSecurityChanges(
    InventoryDbContext context,
    StaffAuthorization authorization,
    StaffAuthentication authentication,
    IAuthorizationDenialAudit audit,
    TimeProvider clock,
    IBusinessRoleGrantApprovalSource? approvalSource = null)
{
    public async Task<AccessDecision> ApplyAsync(AccountSecurityChange change, CancellationToken cancellationToken) =>
        (await ChangeAsync(change, cancellationToken)).Decision;

    public async Task<AccountChangeOutcome> ChangeAsync(AccountSecurityChange change, CancellationToken cancellationToken)
    {
        var stale = false;
        var required = new List<string>();
        if (change.RoleCodes is not null)
        {
            required.Add(PermissionKeys.UsersRolesAssign);
        }
        if (change.IsActive is not null)
        {
            required.Add(PermissionKeys.UsersStatusManage);
        }

        var actor = authorization.Actor;
        var permission = required.FirstOrDefault();
        var decision = StaffAuthorization.Check(actor, required);
        if (decision == AccessDecision.Allowed)
        {
            var proposedRoles = change.RoleCodes?.ToImmutableArray();
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await SecurityCoordination.LockAsync(context, cancellationToken);

            var accounts = await context.Users.FromSqlInterpolated($"""
                SELECT * FROM identity.users
                WHERE id = {actor!.UserId} OR id = {change.TargetUserId}
                ORDER BY id FOR NO KEY UPDATE
                """).AsNoTracking().ToListAsync(cancellationToken);
            var currentActor = await authorization.RevalidateForMutationAsync(cancellationToken);
            decision = StaffAuthorization.Check(currentActor, required);
            if (decision == AccessDecision.Allowed)
            {
                var target = accounts.SingleOrDefault(account => account.Id == change.TargetUserId);
                if (target is null || currentActor!.UserId != actor.UserId)
                {
                    decision = AccessDecision.ResourceHidden;
                }
                else if (change.ExpectedVersion is { } expected && expected != target.AuthorizationVersion)
                {
                    // Checked under the account lock, so a retried or concurrent change cannot apply twice.
                    stale = true;
                }
                else
                {
                    decision = await CheckAndApplyAsync(currentActor.UserId, target, change, proposedRoles, cancellationToken);
                }
            }

            if (decision == AccessDecision.Allowed && !stale)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }

        if (decision != AccessDecision.Allowed && actor is not null)
        {
            await audit.RecordAsync(actor.UserId, decision, permission, cancellationToken);
        }

        return new AccountChangeOutcome(decision, stale);
    }

    private async Task<AccessDecision> CheckAndApplyAsync(Guid actorId, InventoryUser target,
        AccountSecurityChange change, ImmutableArray<string>? requestedRoles, CancellationToken ct)
    {
        var assignments = await (from link in context.UserRoles
                                 join role in context.Roles on link.RoleId equals role.Id
                                 where link.UserId == target.Id
                                 select new { role.Id, role.Name }).ToListAsync(ct);
        if (assignments.Any(role => role.Name is null || !InventoryRoleCodes.PredefinedIds.TryGetValue(role.Name, out var id)
            || role.Id != id))
        {
            return AccessDecision.InvalidRoleSelection;
        }

        var current = new AccountSecurityState(target.IsActive, [.. assignments.Select(role => role.Name!).Order(StringComparer.Ordinal)]);
        var proposed = new AccountSecurityState(change.IsActive ?? current.IsActive,
            requestedRoles is { } roles ? [.. roles.Order(StringComparer.Ordinal)] : current.RoleCodes);
        var anotherAdmin = AccountPrivilegeGuard.RemovesActiveAdministrator(current, proposed)
            && await context.Users.AnyAsync(user => user.Id != target.Id && user.IsActive
                && context.UserRoles.Any(link => link.UserId == user.Id && link.RoleId == InventoryRoleCodes.SystemAdminId), ct);
        var decision = AccountPrivilegeGuard.Check(actorId, target.Id, current, proposed, anotherAdmin);
        if (decision != AccessDecision.Allowed)
        {
            return decision;
        }

        var added = proposed.RoleCodes.Except(current.RoleCodes, StringComparer.Ordinal).ToArray();
        var removed = current.RoleCodes.Except(proposed.RoleCodes, StringComparer.Ordinal).ToArray();
        var addedBusinessRoles = added.Where(role => role != StaffRoles.SystemAdmin).ToArray();
        string? approvedReference = null;
        if (addedBusinessRoles.Length != 0)
        {
            approvedReference = await VerifyApprovalAsync(change.ApprovalReference, target.Id, addedBusinessRoles, ct);
            if (approvedReference is null)
            {
                return AccessDecision.RoleGrantNotApproved;
            }
        }

        if (added.Length == 0 && removed.Length == 0 && current.IsActive == proposed.IsActive)
        {
            return AccessDecision.Allowed;
        }

        await ApplyChangeAsync(actorId, target, current, proposed, added, removed, approvedReference, change.Reason, ct);
        return AccessDecision.Allowed;
    }

    private async Task<string?> VerifyApprovalAsync(string? reference, Guid targetId, string[] newRoles, CancellationToken ct)
    {
        if (approvalSource is null || reference is not { Length: > 0 and <= 128 }
            || reference.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_' and not '.'))
        {
            return null;
        }

        var approval = await approvalSource.FindApprovedAsync(reference, ct);
        return approval is not null && approval.Reference == reference && approval.TargetUserId == targetId
            && newRoles.SequenceEqual(approval.RoleCodes.Order(StringComparer.Ordinal), StringComparer.Ordinal)
            ? approval.Reference
            : null;
    }

    private async Task ApplyChangeAsync(Guid actorId, InventoryUser target, AccountSecurityState current,
        AccountSecurityState proposed, string[] added, string[] removed, string? approvedReference, string? reason,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var version = checked(target.AuthorizationVersion + 1);
        var stamp = Guid.NewGuid().ToString("N");
        await context.Users.Where(user => user.Id == target.Id).ExecuteUpdateAsync(update => update
            .SetProperty(user => user.IsActive, proposed.IsActive)
            .SetProperty(user => user.AuthorizationVersion, version)
            .SetProperty(user => user.ConcurrencyStamp, stamp)
            .SetProperty(user => user.UpdatedAt, now), ct);

        if (removed.Length != 0)
        {
            var removedIds = removed.Select(role => InventoryRoleCodes.PredefinedIds[role]).ToArray();
            await context.UserRoles.Where(link => link.UserId == target.Id && removedIds.Contains(link.RoleId)).ExecuteDeleteAsync(ct);
        }
        context.UserRoles.AddRange(added.Select(role => new IdentityUserRole<Guid>
        {
            UserId = target.Id,
            RoleId = InventoryRoleCodes.PredefinedIds[role]
        }));

        await authentication.RevokeAccountSessionsAsync(target.Id,
            proposed.IsActive ? StaffSessionRevocationReason.AuthorizationChanged : StaffSessionRevocationReason.AccountInactive, ct);
        context.AuditEvents.Add(new AuditEvent
        {
            ActorId = actorId,
            Action = "authorization.account.changed",
            TargetType = "staff_account",
            TargetId = target.Id.ToString(),
            RecordedAt = now,
            Reason = reason,
            CorrelationId = AuthorizationDenialAudit.CurrentCorrelationId(),
            BeforeData = JsonSerializer.Serialize(new { isActive = current.IsActive, roleCodes = current.RoleCodes }),
            AfterData = JsonSerializer.Serialize(new { isActive = proposed.IsActive, roleCodes = proposed.RoleCodes }),
            RelatedRefs = approvedReference is null ? null : JsonSerializer.Serialize(new { approvalReference = approvedReference })
        });
        await context.SaveChangesAsync(ct);
    }
}
