using Inventory.Application.Authorization;
using Inventory.Application.Identity;
using Inventory.Application.Transactions;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Identity;

public sealed class StaffAccountCommands(InventoryDbContext db, UserManager<InventoryUser> users,
    IBusinessOperations operations, AccountSecurityChanges security, IStaffAccountReader reader)
{
    private const string Target = "staff_account";
    public static readonly BusinessAction Create = new("CreateStaffAccount", PermissionKeys.UsersCreate, Target,
        AdditionalPermissions: [PermissionKeys.UsersRead], StaffAccountSecurity: true);
    public static readonly BusinessAction Status = new("SetStaffAccountStatus", PermissionKeys.UsersStatusManage, Target,
        AdditionalPermissions: [PermissionKeys.UsersRead], StaffAccountSecurity: true);

    public static readonly BusinessAction DemoRoles = new("ApplyDemoStaffRoles", PermissionKeys.UsersRolesAssign, Target,
        AdditionalPermissions: [PermissionKeys.UsersRead], StaffAccountSecurity: true);

    internal static BusinessFailure UsernameTaken { get; } =
        new(409, "users.usernameTaken", "That username is already in use.", "username");

    public Task<BusinessResult<StaffAccountView>> CreateAsync(Guid key, string username, string displayName, string reason, CancellationToken ct) =>
        operations.ExecuteAsync<StaffAccountView>(new(key, Create.Name), new { username, displayName, reason }, async (_, token) =>
        {
            var normalized = users.NormalizeName(username);
            if (await db.Users.AnyAsync(user => user.NormalizedUserName == normalized, token))
                return BusinessResult<StaffAccountView>.Reject(UsernameTaken);
            var account = new InventoryUser
            {
                Id = Guid.NewGuid(), UserName = username, DisplayName = displayName, IsActive = false, MustChangePassword = true
            };
            var created = await users.CreateAsync(account);
            if (!created.Succeeded)
                return BusinessResult<StaffAccountView>.Reject(created.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.DuplicateUserName))
                    ? UsernameTaken : BusinessFailure.Invalid("username", "Identity rejected this username."));
            var row = await ReadResultAsync(account.Id, token);
            return BusinessResult<StaffAccountView>.Change(row,
                new(Target, row.Id, null, SecurityState(row), reason), $"/api/v1/users/{row.Id}");
        }, ct);

    public Task<BusinessResult<StaffAccountView>> SetStatusAsync(Guid key, Guid targetId, bool isActive, long expectedVersion, string reason, CancellationToken ct) =>
        operations.ExecuteAsync<StaffAccountView>(new(key, Status.Name, targetId),
            new { isActive, expectedVersion, reason }, async (transaction, token) =>
            {
                var (decision, stale, enrollmentPending, evidence) = await security.StageStatusAsync(transaction,
                    targetId, isActive, expectedVersion, reason, token);
                if (stale) return BusinessResult<StaffAccountView>.Reject(BusinessFailure.StaleVersion);
                if (enrollmentPending) return BusinessResult<StaffAccountView>.Reject(new(409, "users.enrollmentPending",
                    "This account needs approved credential enrollment before it can be activated."));
                if (decision != AccessDecision.Allowed) return BusinessResult<StaffAccountView>.Reject(Denied(decision));
                var row = await ReadResultAsync(targetId, token);
                return BusinessResult<StaffAccountView>.Change(row,
                    evidence ?? new(Target, row.Id, SecurityState(row), SecurityState(row), reason));
            }, ct);

    public Task<BusinessResult<StaffAccountView>> ApplyDemoRolesAsync(Guid targetId, string proof,
        DemoRoleApprovals approvals, CancellationToken ct)
    {
        var approved = approvals.ReadProof(targetId, proof);
        if (approved is null) return Task.FromResult(BusinessResult<StaffAccountView>.Reject(ApprovalRequired));
        return operations.ExecuteAsync<StaffAccountView>(new(approved.View.Reference, DemoRoles.Name, targetId),
            new { approved.View.Reference, approved.View.RoleCodes, approved.TargetVersion }, async (transaction, token) =>
            {
                if (!await approvals.CanExecuteAsync(transaction.Actor, approved, token))
                    return BusinessResult<StaffAccountView>.Reject(ApprovalRequired);
                var (decision, stale, evidence) = await security.StageDemoRolesAsync(transaction, approved, token);
                if (stale) return BusinessResult<StaffAccountView>.Reject(BusinessFailure.StaleVersion);
                if (decision != AccessDecision.Allowed) return BusinessResult<StaffAccountView>.Reject(Denied(decision));
                if (evidence is null) return BusinessResult<StaffAccountView>.Reject(ApprovalRequired);
                return BusinessResult<StaffAccountView>.Change(await ReadResultAsync(targetId, token), evidence);
            }, ct);
    }

    private static BusinessFailure ApprovalRequired { get; } =
        new(403, "users.roleApprovalRequired", "A current independent approval for this account is required.");

    private async Task<StaffAccountView> ReadResultAsync(Guid id, CancellationToken ct) =>
        await reader.ReadAsync(id, ct) ?? throw new InvalidOperationException("The staged account was unavailable.");

    private static object SecurityState(StaffAccountView row) => new { isActive = row.IsActive, roleCodes = row.RoleCodes };

    private static BusinessFailure Denied(AccessDecision decision) => decision switch
    {
        AccessDecision.SelfPrivilegeChange => PrivilegeDenied("You cannot deactivate your own account."),
        AccessDecision.LastAdministrator => PrivilegeDenied("At least one active administrator with a credential must remain."),
        AccessDecision.InvalidRoleSelection => PrivilegeDenied("Select only distinct, predefined roles."),
        _ => BusinessFailure.Denied(decision)
    };

    private static BusinessFailure PrivilegeDenied(string title) => new(403, "users.privilegeChangeDenied", title);
}
