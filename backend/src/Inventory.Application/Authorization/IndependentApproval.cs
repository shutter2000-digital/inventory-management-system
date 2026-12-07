namespace Inventory.Application.Authorization;

public enum ApprovalKind
{
    Adjustment,
    Correction,
    Opening,
    JobException,
    StockControl
}

public static class IndependentApproval
{
    public static AccessDecision Check(StaffActor? actor, ApprovalKind kind, Guid persistedRequesterId)
    {
        var permission = kind switch
        {
            ApprovalKind.Adjustment => PermissionKeys.AdjustmentsApprove,
            ApprovalKind.Correction => PermissionKeys.StockCorrectionApprove,
            ApprovalKind.Opening => PermissionKeys.OpeningApprove,
            ApprovalKind.JobException => PermissionKeys.JobsExceptionApprove,
            ApprovalKind.StockControl => PermissionKeys.DirectorDecide,
            _ => string.Empty
        };
        var decision = StaffAuthorization.Check(actor, [permission]);
        if (decision != AccessDecision.Allowed)
        {
            return decision;
        }

        if (persistedRequesterId == Guid.Empty)
        {
            return AccessDecision.Forbidden;
        }

        return actor!.UserId == persistedRequesterId ? AccessDecision.SelfApproval : AccessDecision.Allowed;
    }
}
