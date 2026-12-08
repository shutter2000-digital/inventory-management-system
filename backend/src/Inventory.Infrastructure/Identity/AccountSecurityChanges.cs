using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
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
    public async Task<AccessDecision> ApplyAsync(AccountSecurityChange change, CancellationToken cancellationToken)
    {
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
                if (target is not null && currentActor!.UserId == actor.UserId)
                {
                    var now = clock.GetUtcNow();
                    var (outcome, evidence) = await CheckAndApplyAsync(currentActor.UserId, target, change, proposedRoles, now, cancellationToken);
                    decision = outcome;
                    if (evidence is not null)
                    {
                        context.AuditEvents.Add(new AuditEvent
                        {
                            ActorId = actor.UserId, Action = "authorization.account.changed",
                            TargetType = evidence.TargetType, TargetId = evidence.TargetId.ToString(), RecordedAt = now,
                            CorrelationId = AuthorizationDenialAudit.CurrentCorrelationId(),
                            BeforeData = JsonSerializer.Serialize(evidence.Before), AfterData = JsonSerializer.Serialize(evidence.After),
                            RelatedRefs = evidence.ApprovalReference is { } reference
                                ? JsonSerializer.Serialize(new { approvalReference = reference }) : null
                        });
                        await context.SaveChangesAsync(cancellationToken);
                    }
                }
                else decision = AccessDecision.ResourceHidden;
            }

            if (decision == AccessDecision.Allowed)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }

        if (decision != AccessDecision.Allowed && actor is not null)
        {
            await audit.RecordAsync(actor.UserId, decision, permission, cancellationToken);
        }

        return decision;
    }

    internal async Task<(AccessDecision Decision, bool Stale, bool EnrollmentPending, BusinessAudit? Evidence)> StageStatusAsync(
        BusinessTransaction transaction, Guid targetId, bool isActive, long expectedVersion, string reason, CancellationToken ct)
    {
        var target = await context.Users.FromSqlInterpolated($"""
            SELECT * FROM identity.users WHERE id = {targetId} FOR NO KEY UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(ct);
        if (target is null) return (AccessDecision.ResourceHidden, false, false, null);
        if (expectedVersion != target.AuthorizationVersion) return (AccessDecision.Allowed, true, false, null);
        if (isActive && !target.IsActive && target.PasswordHash is null)
            return (AccessDecision.Allowed, false, true, null);
        var (decision, evidence) = await CheckAndApplyAsync(transaction.Actor.UserId, target,
            new(targetId, IsActive: isActive), null, transaction.RecordedAt, ct);
        if (evidence is not null) await context.SaveChangesAsync(ct);
        return (decision, false, false, evidence is null ? null : evidence with { Reason = reason });
    }

    internal async Task<(AccessDecision Decision, bool Stale, BusinessAudit? Evidence)> StageDemoRolesAsync(
        BusinessTransaction transaction, DemoRoleApprovals.DemoRoleApproval approval, CancellationToken ct)
    {
        var view = approval.View;
        var target = await context.Users.FromSqlInterpolated($"""
            SELECT * FROM identity.users WHERE id = {view.TargetId} FOR NO KEY UPDATE
            """).AsNoTracking().SingleOrDefaultAsync(ct);
        if (target is null || !DemoRoleApprovals.IsDemoAccount(target.UserName))
            return (AccessDecision.ResourceHidden, false, null);
        if (target.AuthorizationVersion != approval.TargetVersion) return (AccessDecision.Allowed, true, null);
        var (decision, evidence) = await CheckAndApplyAsync(transaction.Actor.UserId, target,
            new(target.Id, RoleCodes: view.RoleCodes), [.. view.RoleCodes], transaction.RecordedAt, ct, view);
        if (evidence is not null) await context.SaveChangesAsync(ct);
        return (decision, false, evidence);
    }

    private async Task<(AccessDecision Decision, BusinessAudit? Evidence)> CheckAndApplyAsync(Guid actorId, InventoryUser target,
        AccountSecurityChange change, ImmutableArray<string>? requestedRoles, DateTimeOffset now, CancellationToken ct,
        DemoRoleApprovalView? demoApproval = null)
    {
        var assignments = await (from link in context.UserRoles
                                 join role in context.Roles on link.RoleId equals role.Id
                                 where link.UserId == target.Id
                                 select new { role.Id, role.Name }).ToListAsync(ct);
        if (assignments.Any(role => role.Name is null || !InventoryRoleCodes.PredefinedIds.TryGetValue(role.Name, out var id)
            || role.Id != id))
        {
            return (AccessDecision.InvalidRoleSelection, null);
        }

        var current = new AccountSecurityState(target.IsActive, [.. assignments.Select(role => role.Name!).Order(StringComparer.Ordinal)]);
        if (demoApproval is not null && (!current.RoleCodes.All(DemoRoleApprovals.IsDemoRole)
            || !demoApproval.RoleCodes.All(DemoRoleApprovals.IsDemoRole)))
        {
            return (AccessDecision.InvalidRoleSelection, null);
        }

        var proposed = new AccountSecurityState(change.IsActive ?? current.IsActive,
            requestedRoles is { } roles ? [.. roles.Order(StringComparer.Ordinal)] : current.RoleCodes);
        var anotherAdmin = AccountPrivilegeGuard.RemovesActiveAdministrator(current, proposed)
            && await context.Users.AnyAsync(user => user.Id != target.Id && user.IsActive && user.PasswordHash != null
                && context.UserRoles.Any(link => link.UserId == user.Id && link.RoleId == InventoryRoleCodes.SystemAdminId), ct);
        var decision = AccountPrivilegeGuard.Check(actorId, target.Id, current, proposed, anotherAdmin);
        if (decision != AccessDecision.Allowed)
        {
            return (decision, null);
        }

        var added = proposed.RoleCodes.Except(current.RoleCodes, StringComparer.Ordinal).ToArray();
        var removed = current.RoleCodes.Except(proposed.RoleCodes, StringComparer.Ordinal).ToArray();
        var addedBusinessRoles = added.Where(role => role != StaffRoles.SystemAdmin).ToArray();
        var approvedReference = demoApproval?.Reference.ToString();
        if (demoApproval is null && addedBusinessRoles.Length != 0)
        {
            approvedReference = await VerifyApprovalAsync(change.ApprovalReference, target.Id, addedBusinessRoles, ct);
            if (approvedReference is null)
            {
                return (AccessDecision.RoleGrantNotApproved, null);
            }
        }

        if (added.Length == 0 && removed.Length == 0 && current.IsActive == proposed.IsActive)
        {
            return (AccessDecision.Allowed, null);
        }

        await ApplyChangeAsync(target, proposed, added, removed, now, ct);
        return (AccessDecision.Allowed, new BusinessAudit("staff_account", target.Id,
            new { isActive = current.IsActive, roleCodes = current.RoleCodes },
            new { isActive = proposed.IsActive, roleCodes = proposed.RoleCodes }, demoApproval?.Reason,
            ApprovalReference: approvedReference, ApproverUsername: demoApproval?.ApproverUsername));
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

    private async Task ApplyChangeAsync(InventoryUser target,
        AccountSecurityState proposed, string[] added, string[] removed, DateTimeOffset now, CancellationToken ct)
    {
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
    }
}
