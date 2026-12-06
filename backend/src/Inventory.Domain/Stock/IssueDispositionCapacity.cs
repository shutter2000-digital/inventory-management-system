namespace Inventory.Domain.Stock;

public readonly record struct IssueDispositionCapacity(decimal IssuedQuantity, decimal ReturnedQuantity)
{
    public decimal PostIssueWasteQuantity => 0m;
    public decimal RemainingQuantity => IssuedQuantity - ReturnedQuantity - PostIssueWasteQuantity;

    public bool TryReturn(decimal quantity, out IssueDispositionCapacity after)
    {
        after = this;
        if (quantity <= 0 || quantity > RemainingQuantity)
            return false;

        after = this with { ReturnedQuantity = ReturnedQuantity + quantity };
        return true;
    }
}
