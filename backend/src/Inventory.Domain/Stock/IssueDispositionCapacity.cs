namespace Inventory.Domain.Stock;

public readonly record struct IssueDispositionCapacity(decimal IssuedQuantity, decimal ReturnedQuantity, decimal PostIssueWasteQuantity = 0m)
{
    public decimal RemainingQuantity => IssuedQuantity - ReturnedQuantity - PostIssueWasteQuantity;

    public bool CanDispose(decimal quantity) =>
        IssuedQuantity >= 0m && ReturnedQuantity >= 0m && PostIssueWasteQuantity >= 0m
        && quantity > 0m && quantity <= RemainingQuantity;

    public bool TryReturn(decimal quantity, out IssueDispositionCapacity after)
    {
        after = this;
        if (!CanDispose(quantity))
            return false;

        after = this with { ReturnedQuantity = ReturnedQuantity + quantity };
        return true;
    }
}
