using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;
using Xunit;

namespace Inventory.UnitTests;

public sealed class StockReturnTests
{
    [Fact]
    public void AppliesCumulativeExactDispositionCapacityInOrder()
    {
        var capacity = new IssueDispositionCapacity(10.654321m, 0.654321m);
        Assert.Equal(0m, capacity.PostIssueWasteQuantity);
        Assert.Equal(10m, capacity.RemainingQuantity);
        Assert.True(capacity.TryReturn(3.000001m, out var afterFirst));
        Assert.Equal(6.999999m, afterFirst.RemainingQuantity);
        Assert.False(afterFirst.TryReturn(7m, out var rejected));
        Assert.Equal(afterFirst, rejected);
        Assert.True(afterFirst.TryReturn(6.999999m, out var exhausted));
        Assert.Equal(10.654321m, exhausted.ReturnedQuantity);
        Assert.Equal(0m, exhausted.RemainingQuantity);
        Assert.False(exhausted.TryReturn(0.000001m, out _));
        Assert.False(capacity.TryReturn(0m, out _));
        Assert.False(capacity.TryReturn(-1m, out _));
    }

    [Fact]
    public void ReturnStockPlanAggregatesPhysicalEffectsAndPreservesOutstandingReservations()
    {
        var stock = new StockState(8m, 1m, 4, 7, true);
        Assert.Equal(StockFailure.None, stock.Plan([new StockEffect(0.25m, 0m), new StockEffect(0.75m, 0m)], 2, out var transition));
        Assert.Equal(new StockState(9m, 1m, 5, 8, true), transition!.After);
        Assert.Equal(8m, transition.After.Available);
        Assert.Equal(StockFailure.InvalidPrecision, stock.Plan([new StockEffect(1.000m, 0m)], 2, out _));
        var full = new StockState(QuantityLimits.Maximum, 0m, 1, 1, true);
        Assert.Equal(StockFailure.InvalidQuantity, full.Plan([new StockEffect(0.000001m, 0m)], 6, out _));
    }

    [Fact]
    public void ReturnFingerprintPreservesSourceOrderDateAndReasonAndCanonicalizesValidatedDecimals()
    {
        var first = new StockReturnLineInput(Guid.NewGuid(), 1.00m, "Usable offcut");
        var second = new StockReturnLineInput(Guid.NewGuid(), 0.25m, "Verified surplus");
        var date = new DateOnly(2026, 12, 6);
        var input = new StockReturnInput(date, [first, second]);
        var fingerprint = OperationFingerprint.Compute(ReturnCommands.Post, null, input);
        Assert.Equal(fingerprint, OperationFingerprint.Compute(ReturnCommands.Post, null,
            input with { Lines = [first with { Quantity = 1.0m }, second] }));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(ReturnCommands.Post, null, input with { Lines = [second, first] }));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(ReturnCommands.Post, null, input with { EffectiveDate = null }));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(ReturnCommands.Post, null,
            input with { Lines = [first with { Reason = "Changed reason" }, second] }));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(ReturnCommands.Post, null,
            input with { Lines = [first with { IssueMovementId = second.IssueMovementId }, second] }));
    }
}
