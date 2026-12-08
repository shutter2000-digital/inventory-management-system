namespace Inventory.Application.Authorization;

public static class ReportingAccess
{
    public static AccessDecision Check(StaffActor? actor)
    {
        var decision = StaffAuthorization.Check(actor, [PermissionKeys.ReportsRead]);
        if (decision != AccessDecision.Allowed) return decision;
        return actor!.Roles.Any(role => role is StaffRoles.ManagementApprover or StaffRoles.FactoryManager)
            ? AccessDecision.Allowed : AccessDecision.Forbidden;
    }
}
