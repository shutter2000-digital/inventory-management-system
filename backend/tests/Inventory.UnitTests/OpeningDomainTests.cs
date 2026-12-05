using Inventory.Domain.Opening;
using Inventory.Domain.Stock;
using Xunit;

namespace Inventory.UnitTests;

public sealed class OpeningDomainTests
{
    [Fact]
    public void OnlyThePreparerCanChangeADraftAndOnlyAnIndependentActorCanDecideIt()
    {
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var observation = new DateOnly(1969, 12, 31);
        var batch = new OpeningBatch(Guid.NewGuid(), observation, "Synthetic count", preparer, now);
        Assert.Throws<InvalidOperationException>(() => batch.Submit(approver, now));
        Assert.Throws<InvalidOperationException>(() => batch.Decide(approver, now, Guid.NewGuid(), "Checked", "Signed"));
        batch.ReplaceDraft(preparer, observation, "Revised synthetic count");
        batch.Submit(preparer, now.AddMinutes(1));
        Assert.Equal(OpeningStatus.Pending, batch.Status);
        Assert.Equal(preparer, batch.SubmittedBy);
        Assert.Throws<InvalidOperationException>(() => batch.ReplaceDraft(preparer, observation, "Later"));
        Assert.Throws<InvalidOperationException>(() => batch.Decide(preparer, now, Guid.NewGuid(), "Checked", "Signed"));

        var receipt = Guid.NewGuid();
        batch.Decide(approver, now.AddMinutes(2), receipt, "Checked", "Signed");
        Assert.Equal(OpeningStatus.Posted, batch.Status);
        Assert.Equal(preparer, batch.PreparedBy);
        Assert.Equal(approver, batch.DecidedBy);
        Assert.Equal(receipt, batch.DecisionOperationId);
        Assert.Equal("Signed", batch.SignOffReference);
        Assert.Equal(3, batch.Version);
        Assert.Throws<InvalidOperationException>(() => batch.Decide(approver, now, Guid.NewGuid(), "Rejected", null));
    }

    [Fact]
    public void ZeroOpeningMovesOnlyTheProjectionRevisionAndEnablesOrdinaryPlanning()
    {
        StockState before = default;
        Assert.Equal(StockFailure.PendingOpening, before.Plan([new(5m, 0m)], 0, out _));
        Assert.Equal(StockFailure.None, before.PlanOpening(0m, 0, out var opening));
        var initialized = opening!.After;
        Assert.Equal(new StockState(0, 0, 0, 1, true), initialized);
        Assert.Equal(StockFailure.OpeningAlreadyEstablished, initialized.PlanOpening(0m, 0, out _));
        Assert.Equal(StockFailure.None, initialized.Plan([new(5m, 0m)], 0, out var receipt));
        Assert.Equal(new StockState(5m, 0, 1, 2, true), receipt!.After);
    }

    [Fact]
    public void PositiveOpeningUsesExactScaleAndBothRevisions()
    {
        StockState before = default;
        Assert.Equal(StockFailure.InvalidQuantity, before.PlanOpening(-1m, 0, out _));
        Assert.Equal(StockFailure.InvalidPrecision, before.PlanOpening(0.001m, 2, out _));
        Assert.Equal(StockFailure.InvalidBalance, new StockState(0, 0, 0, 1, false).PlanOpening(1m, 0, out _));
        Assert.Equal(StockFailure.None, before.PlanOpening(10.125m, 3, out var opening));
        Assert.Equal(new StockState(10.125m, 0, 1, 1, true), opening!.After);
    }
}
