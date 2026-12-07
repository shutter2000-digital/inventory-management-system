using Inventory.Application.Audit;
using Xunit;

namespace Inventory.UnitTests;

public sealed class AuditRedactionTests
{
    [Theory]
    [InlineData("password")]
    [InlineData("passwordHash")]
    [InlineData("new_password")]
    [InlineData("SecurityStamp")]
    [InlineData("concurrencyStamp")]
    [InlineData("recoveryCode")]
    [InlineData("accessToken")]
    [InlineData("ticketKeyHash")]
    [InlineData("sessionCookie")]
    [InlineData("clientSecret")]
    [InlineData("api-key")]
    [InlineData("authenticatorKey")]
    [InlineData("otp")]
    [InlineData("phone")]
    [InlineData("email")]
    [InlineData("contactName")]
    [InlineData("address")]
    public void TreatsCredentialAndContactKeysAsSensitive(string key) => Assert.True(AuditRedaction.IsSensitive(key));

    [Theory]
    [InlineData("reviewToken")]
    [InlineData("reviewedStateToken")]
    [InlineData("code")]
    [InlineData("quantity")]
    [InlineData("supplierId")]
    [InlineData("reason")]
    public void KeepsOrdinaryBusinessKeys(string key) => Assert.False(AuditRedaction.IsSensitive(key));

    [Fact]
    public void BusinessSnapshotsWithholdNestedSensitiveValuesAndReportEachPath()
    {
        var details = AuditRedaction.ForBusiness(
            """{"code":"SYN-1","phone":"000"}""",
            """{"code":"SYN-1","password":"synthetic","lines":[{"qty":"1","apiKey":"synthetic"}],"nested":{"token":"x"}}""",
            null);

        Assert.Equal("""{"code":"SYN-1"}""", details.Before!.ToJsonString());
        Assert.Equal("""{"code":"SYN-1","lines":[{"qty":"1"}],"nested":{}}""", details.After!.ToJsonString());
        Assert.Equal(
            [new("before.phone", AuditRedaction.Sensitive), new("after.password", AuditRedaction.Sensitive),
             new("after.lines[0].apiKey", AuditRedaction.Sensitive), new("after.nested.token", AuditRedaction.Sensitive)],
            details.Redactions);
        Assert.Empty(details.RelatedReferences);
    }

    [Fact]
    public void BusinessReferencesAreTypedAndMalformedEntriesAreReported()
    {
        var id = Guid.Parse("4b5a3a3e-1111-4c6e-9a51-6b9c2f9d0001");
        var details = AuditRedaction.ForBusiness(null, null,
            $$"""[{"type":"stock_posting","id":"{{id}}"},{"type":"x","id":"not-a-uuid"},"loose"]""");

        Assert.Equal([new AuditReference("stock_posting", id)], details.RelatedReferences);
        Assert.Equal([new("relatedReferences[1]", AuditRedaction.Unrecognized), new("relatedReferences[2]", AuditRedaction.Unrecognized)],
            details.Redactions);
        Assert.Null(details.Before);
        Assert.Null(details.After);
    }

    [Fact]
    public void BusinessArraySnapshotsAreKeptAndStripped()
    {
        var details = AuditRedaction.ForBusiness(
            """[{"materialId":"m1","state":{"onHand":"1"}},{"materialId":"m2","secretNote":"synthetic"}]""", null, null);

        Assert.Equal("""[{"materialId":"m1","state":{"onHand":"1"}},{"materialId":"m2"}]""", details.Before!.ToJsonString());
        Assert.Equal([new AuditRedactionNote("before[1].secretNote", AuditRedaction.Sensitive)], details.Redactions);
    }

    [Fact]
    public void BusinessScalarSnapshotsAndUnparseableJsonAreWithheld()
    {
        var details = AuditRedaction.ForBusiness("\"bare value\"", "{not json", """{"approvalReference":"x"}""");

        Assert.Null(details.Before);
        Assert.Null(details.After);
        Assert.Equal(
            [new("relatedReferences", AuditRedaction.Unrecognized), new("before", AuditRedaction.Unrecognized),
             new("after", AuditRedaction.Unreadable)],
            details.Redactions);
    }

    [Fact]
    public void SecurityDetailsExposeOnlyTheAllowlistedAuthorizationShape()
    {
        var details = AuditRedaction.ForSecurity(
            """{"isActive":true,"roleCodes":["STAFF_VIEWER","FACTORY_MANAGER"]}""",
            """{"isActive":false,"roleCodes":[],"passwordHash":"synthetic","note":"x"}""",
            """{"approvalReference":"SYN-APPROVAL-1","recoveryCode":"synthetic"}""");

        Assert.True(details.Before!.IsActive);
        Assert.Equal(["FACTORY_MANAGER", "STAFF_VIEWER"], details.Before.RoleCodes);
        Assert.False(details.After!.IsActive);
        Assert.Empty(details.After.RoleCodes);
        Assert.Equal("SYN-APPROVAL-1", details.ApprovalReference);
        Assert.Equal(
            [new("related.recoveryCode", AuditRedaction.Sensitive), new("after.passwordHash", AuditRedaction.Sensitive),
             new("after.note", AuditRedaction.Unrecognized)],
            details.Redactions);
    }

    [Fact]
    public void SecuritySnapshotsMissingRequiredFieldsOrWithInvalidValuesAreWithheld()
    {
        var details = AuditRedaction.ForSecurity(
            """{"isActive":true}""",
            """{"isActive":true,"roleCodes":["lowercase"]}""",
            """{"approvalReference":"line\nbreak"}""");

        Assert.Null(details.Before);
        Assert.Null(details.After);
        Assert.Null(details.ApprovalReference);
        Assert.Equal(
            [new("related.approvalReference", AuditRedaction.Unrecognized), new("before", AuditRedaction.Unrecognized),
             new("after.roleCodes", AuditRedaction.Unrecognized), new("after", AuditRedaction.Unrecognized)],
            details.Redactions);
    }

    [Fact]
    public void AbsentDetailsProduceNoNotes()
    {
        var business = AuditRedaction.ForBusiness(null, null, null);
        var security = AuditRedaction.ForSecurity(null, "  ", null);

        Assert.Empty(business.Redactions);
        Assert.Empty(business.RelatedReferences);
        Assert.Empty(security.Redactions);
        Assert.Null(security.After);
    }

    [Fact]
    public void ExcessivelyNestedJsonIsReportedUnreadable()
    {
        var deep = string.Concat(Enumerable.Repeat("""{"a":""", 40)) + "1" + new string('}', 40);
        var details = AuditRedaction.ForBusiness(null, deep, null);

        Assert.Null(details.After);
        Assert.Equal([new AuditRedactionNote("after", AuditRedaction.Unreadable)], details.Redactions);
    }
}
