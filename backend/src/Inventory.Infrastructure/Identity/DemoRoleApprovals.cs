using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Inventory.Application.Authorization;
using Inventory.Application.Identity;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Transactions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Identity;

public sealed record DemoRoleApprovalView(Guid Reference, Guid TargetId, string[] RoleCodes,
    string ApproverUsername, string Reason, DateTimeOffset ApprovedAt);

public sealed class DemoRoleApprovals(InventoryDbContext db, StaffAuthorization authorization,
    IStaffAccountReader reader, IDataProtectionProvider protection, TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly IDataProtector protector = protection.CreateProtector("IMS.DemoRoleApproval.v1");

    public static bool IsDemoRole(string? role) =>
        role is StaffRoles.FactoryManager or StaffRoles.StaffViewer or StaffRoles.OperationalViewer;

    internal static bool IsDemoAccount(string? username) =>
        username?.StartsWith("demo-", StringComparison.OrdinalIgnoreCase) == true;

    public async Task<StaffAccountView?> FindTargetAsync(Guid id, CancellationToken ct) =>
        authorization.Actor is { } actor && await ReadApproverAsync(actor, ct) is not null
            && await reader.ReadAsync(id, ct) is { } target && IsEditable(target) && target.Id != actor.UserId
            ? target : null;

    public async Task<(BusinessFailure? Failure, string? Proof)> ApproveAsync(Guid targetId, long version, string[] roles,
        string reason, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await SecurityCoordination.LockAsync(db, ct);
        var actor = await authorization.RevalidateForMutationAsync(ct);
        var approver = actor is null ? null : await ReadApproverAsync(actor, ct);
        if (approver is null) return (BusinessFailure.Denied(AccessDecision.Forbidden), null);
        if (approver.Id == targetId) return (BusinessFailure.Denied(AccessDecision.SelfApproval), null);
        var target = await reader.ReadAsync(targetId, ct);
        if (target is null || !IsEditable(target)) return (BusinessFailure.NotFound, null);
        if (target.Version != version) return (BusinessFailure.StaleVersion, null);

        var now = clock.GetUtcNow();
        var view = new DemoRoleApprovalView(Guid.NewGuid(), targetId, roles.Order(StringComparer.Ordinal).ToArray(),
            approver.Username!, reason, now);
        if (target.RoleCodes.SequenceEqual(view.RoleCodes, StringComparer.Ordinal))
            return (BusinessFailure.Invalid("roleCodes", "Select a different role set."), null);
        var proof = protector.Protect(JsonSerializer.Serialize(new DemoRoleApproval(view, approver.Id, approver.Version, version)));
        db.AuditEvents.Add(new AuditEvent
        {
            ActorId = approver.Id, Scope = "security", Action = "authorization.demoRoles.approved",
            TargetType = "staff_account", TargetId = targetId.ToString(), Reason = reason, RecordedAt = now,
            BeforeData = JsonSerializer.Serialize(new { isActive = target.IsActive, roleCodes = target.RoleCodes }),
            AfterData = JsonSerializer.Serialize(new { isActive = target.IsActive, roleCodes = view.RoleCodes }),
            RelatedRefs = JsonSerializer.Serialize(new { approvalReference = view.Reference.ToString() }),
            CorrelationId = AuthorizationDenialAudit.CurrentCorrelationId()
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (null, proof);
    }

    public async Task<DemoRoleApprovalView?> PreviewAsync(Guid targetId, string proof, CancellationToken ct)
    {
        var approval = ReadProof(targetId, proof);
        if (approval is null || authorization.Actor is not { } actor
            || !await CanExecuteAsync(actor, approval, ct) ||
            await reader.ReadAsync(targetId, ct) is not { } target || !IsEditable(target))
            return null;
        return target.Version == approval.TargetVersion ? approval.View : null;
    }

    internal DemoRoleApproval? ReadProof(Guid targetId, string proof)
    {
        if (proof.Length is 0 or > 4096) return null;
        try
        {
            var approval = JsonSerializer.Deserialize<DemoRoleApproval>(protector.Unprotect(proof));
            return approval?.View.TargetId == targetId ? approval : null;
        }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    internal async Task<bool> CanExecuteAsync(StaffActor actor, DemoRoleApproval approval, CancellationToken ct)
    {
        var currentTime = clock.GetUtcNow();
        if (actor.UserId == approval.ApproverId || actor.UserId == approval.View.TargetId
            || approval.View.ApprovedAt > currentTime || approval.View.ApprovedAt + Lifetime <= currentTime)
            return false;

        var executor = await db.Users.Where(user => user.Id == actor.UserId)
            .Select(user => user.UserName).SingleOrDefaultAsync(ct);
        var approver = await reader.ReadAsync(approval.ApproverId, ct);
        return IsDemoAccount(executor) && approver is { IsActive: true, MustChangePassword: false }
            && approver.Version == approval.ApproverVersion && approver.RoleCodes.Contains(StaffRoles.ManagementApprover)
            && IsDemoAccount(approver.Username);
    }

    internal static bool IsEditable(StaffAccountView target) =>
        IsDemoAccount(target.Username) && target.RoleCodes.All(IsDemoRole);

    private async Task<StaffAccountView?> ReadApproverAsync(StaffActor actor, CancellationToken ct) =>
        actor.Roles.Contains(StaffRoles.ManagementApprover) && !actor.MustChangePassword
            && await reader.ReadAsync(actor.UserId, ct) is { IsActive: true } row && IsDemoAccount(row.Username) ? row : null;

    internal sealed record DemoRoleApproval(DemoRoleApprovalView View, Guid ApproverId, long ApproverVersion, long TargetVersion);
}
