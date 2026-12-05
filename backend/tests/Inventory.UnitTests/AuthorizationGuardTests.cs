using Inventory.Application.Authorization;
using Xunit;

namespace Inventory.UnitTests;

public sealed class AuthorizationGuardTests
{
    [Theory]
    [InlineData(ApprovalKind.Adjustment, PermissionKeys.AdjustmentsApprove)]
    [InlineData(ApprovalKind.Correction, PermissionKeys.StockCorrectionApprove)]
    [InlineData(ApprovalKind.Opening, PermissionKeys.OpeningApprove)]
    [InlineData(ApprovalKind.JobException, PermissionKeys.JobsExceptionApprove)]
    public void RbacT05T06T18_ApprovalRequiresItsPermissionAndDifferentPersistedActor(ApprovalKind kind, string permission)
    {
        var approver = new StaffActor(Guid.NewGuid(), false, [StaffRoles.ManagementApprover, StaffRoles.FactoryManager], [permission]);
        var other = Guid.NewGuid();
        Assert.Equal(AccessDecision.SelfApproval, IndependentApproval.Check(approver, kind, approver.UserId));
        Assert.Equal(AccessDecision.Allowed, IndependentApproval.Check(approver, kind, other));
        Assert.Equal(AccessDecision.Forbidden, IndependentApproval.Check(approver with { Permissions = [PermissionKeys.MaterialsRead] }, kind, other));
        Assert.Equal(AccessDecision.Forbidden, IndependentApproval.Check(approver, kind, Guid.Empty));
        Assert.Equal(AccessDecision.Unauthenticated, IndependentApproval.Check(null, kind, other));
        Assert.Equal(AccessDecision.PasswordChangeRequired, IndependentApproval.Check(approver with { MustChangePassword = true }, kind, other));
    }

    [Fact]
    public void RbacT11_AccountGuardRejectsUnknownAndDuplicateRolesAndLastAdminLoss()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var admin = new AccountSecurityState(true, [StaffRoles.SystemAdmin]);
        Assert.Equal(AccessDecision.InvalidRoleSelection, AccountPrivilegeGuard.Check(actorId, targetId, admin,
            admin with { RoleCodes = ["UNREVIEWED"] }, anotherActiveAdministrator: true));
        Assert.Equal(AccessDecision.InvalidRoleSelection, AccountPrivilegeGuard.Check(actorId, targetId, admin,
            admin with { RoleCodes = [StaffRoles.SystemAdmin, StaffRoles.SystemAdmin] }, anotherActiveAdministrator: true));
        Assert.Equal(AccessDecision.LastAdministrator, AccountPrivilegeGuard.Check(actorId, targetId, admin,
            admin with { IsActive = false }, anotherActiveAdministrator: false));
        Assert.Equal(AccessDecision.LastAdministrator, AccountPrivilegeGuard.Check(actorId, targetId, admin,
            admin with { RoleCodes = [] }, anotherActiveAdministrator: false));
        Assert.Equal(AccessDecision.SelfPrivilegeChange, AccountPrivilegeGuard.Check(actorId, actorId, admin,
            admin with { RoleCodes = [StaffRoles.SystemAdmin, StaffRoles.ManagementApprover] }, anotherActiveAdministrator: true));
        Assert.Equal(AccessDecision.SelfPrivilegeChange, AccountPrivilegeGuard.Check(actorId, actorId, admin,
            admin with { RoleCodes = [] }, anotherActiveAdministrator: true));
        Assert.Equal(AccessDecision.SelfPrivilegeChange, AccountPrivilegeGuard.Check(actorId, actorId, admin,
            admin with { IsActive = false }, anotherActiveAdministrator: true));
    }
}
