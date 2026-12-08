using Inventory.Application.Authorization;
using Xunit;

namespace Inventory.UnitTests;

public sealed class ReportingAccessTests
{
    [Theory]
    [InlineData(StaffRoles.ManagementApprover, true, false, AccessDecision.Allowed)]
    [InlineData(StaffRoles.FactoryManager, true, false, AccessDecision.Allowed)]
    [InlineData(StaffRoles.StaffViewer, true, false, AccessDecision.Forbidden)]
    [InlineData(StaffRoles.OperationalViewer, true, false, AccessDecision.Forbidden)]
    [InlineData(StaffRoles.SystemAdmin, true, false, AccessDecision.Forbidden)]
    [InlineData(StaffRoles.FactoryManager, false, false, AccessDecision.Forbidden)]
    [InlineData(StaffRoles.FactoryManager, true, true, AccessDecision.PasswordChangeRequired)]
    public void RequiresCurrentGrantAndApprovedReportingRole(string role, bool granted, bool pending, AccessDecision expected)
    {
        var actor = new StaffActor(Guid.NewGuid(), pending, [role], granted ? [PermissionKeys.ReportsRead] : []);
        Assert.Equal(expected, ReportingAccess.Check(actor));
    }

    [Fact]
    public void RequiresAuthenticatedActor() => Assert.Equal(AccessDecision.Unauthenticated, ReportingAccess.Check(null));
}
