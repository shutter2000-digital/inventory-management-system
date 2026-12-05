using Inventory.Application.Stock;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;
using Xunit;

namespace Inventory.UnitTests;

public sealed class StockKernelTests
{
    [Fact]
    public void UsesDistinctProjectionAndPhysicalRevisionsForCombinedEffects()
    {
        var initial = new StockState(10m, 0m, 0, 0, true);
        Assert.Equal(StockFailure.None, initial.Plan([new(0, 6m)], 0, out var reservation));
        Assert.Equal(new StockState(10m, 6m, 0, 1, true), reservation!.After);
        Assert.Equal(4m, reservation.After.Available);

        Assert.Equal(StockFailure.None, reservation.After.Plan([new(-4m, -4m)], 0, out var issue));
        Assert.Equal(new StockState(6m, 2m, 1, 2, true), issue!.After);
        Assert.Equal(4m, issue.After.Available);

        Assert.Equal(StockFailure.None, issue.After.Plan([new(1m, 0), new(-1m, 0)], 0, out var offset));
        Assert.Equal(new StockState(6m, 2m, 2, 3, true), offset!.After);
        Assert.Equal(4m, offset.After.Available);
    }

    [Fact]
    public void RejectsCombinedInsufficiencyAndInvalidOpeningWithoutChangingState()
    {
        var opening = new StockState(0m, 0m, 0, 0, false);
        Assert.Equal(StockFailure.PendingOpening, opening.Plan([new(1m, 0)], 0, out var uninitialized));
        Assert.Null(uninitialized);

        var initial = new StockState(10m, 0m, 0, 0, true);
        foreach (StockEffect[] effects in new StockEffect[][]
        {
            [new(-6m, 0), new(-6m, 0)],
            [new(0, 6m), new(0, 6m)],
            [new(0, -1m)]
        })
        {
            Assert.Equal(StockFailure.InsufficientStock, initial.Plan(effects, 0, out var rejected));
            Assert.Null(rejected);
        }
        Assert.Equal(new StockState(10m, 0m, 0, 0, true), initial);
        Assert.Equal(StockFailure.InvalidBalance, (initial with { OnHand = -1m }).Plan([new(1m, 0)], 0, out _));
        Assert.Equal(StockFailure.InvalidBalance, (initial with { Reserved = -1m }).Plan([new(1m, 0)], 0, out _));
        Assert.Equal(StockFailure.InvalidBalance, (initial with { Reserved = 11m }).Plan([new(1m, 0)], 0, out _));
    }

    [Fact]
    public void EnforcesExactPrecisionRangeAndRevisionBoundaries()
    {
        var empty = new StockState(0m, 0m, 0, 0, true);
        Assert.Equal(StockFailure.InvalidPrecision, empty.Plan([new(1.25m, 0)], 1, out _));
        Assert.Equal(StockFailure.InvalidPrecision, empty.Plan([new(0.0000001m, 0)], 6, out _));
        Assert.Equal(StockFailure.InvalidQuantity, empty.Plan([new(0m, 0m)], 0, out _));
        Assert.Equal(StockFailure.InvalidQuantity, empty.Plan([new(decimal.MaxValue, 0m)], 6, out _));
        Assert.Equal(StockFailure.None, empty.Plan([new(QuantityLimits.Maximum, 0m)], 6, out var full));
        Assert.Equal(QuantityLimits.Maximum, full!.After.Available);
        Assert.Equal(StockFailure.InvalidQuantity, full.After.Plan([new(0.000001m, 0m)], 6, out _));
        Assert.Equal(StockFailure.RevisionLimit, (empty with { Version = long.MaxValue }).Plan([new(1m, 0m)], 0, out _));
    }

    [Fact]
    public void OrdersCompleteLockPlanAndChangesColomboDateAtLocalMidnight()
    {
        var lower = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var higher = Guid.Parse("f0000000-0000-0000-0000-000000000001");
        var plan = new StockLockPlan([higher, lower, lower]);
        Assert.Equal(new[] { lower, higher }, plan.MaterialIds);
        Assert.True(plan.Matches(new StockLockPlan([lower, higher])));
        Assert.False(plan.Matches(new StockLockPlan([lower])));
        Assert.False(plan.Matches(new StockLockPlan([lower, higher], [lower])));
        var midnight = new DateTimeOffset(2026, 12, 4, 18, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 4), StockBusinessDate.At(midnight.AddTicks(-1)));
        Assert.Equal(new DateOnly(2026, 12, 5), StockBusinessDate.At(midnight));
    }
}
