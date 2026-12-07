namespace Inventory.Domain.Stock;

public abstract class StockControlRequest
{
    public const string Pending = "pending";
    public const string Posted = "posted";
    public const string Rejected = "rejected";

    public Guid Id { get; init; }
    public Guid MaterialId { get; init; }
    public Guid BaseUnitId { get; init; }
    public short QuantityPrecision { get; init; }
    public decimal Quantity { get; init; }
    public Guid RequestedBy { get; init; }
    public DateTimeOffset RequestedAt { get; init; }
    public Guid RequestOperationId { get; init; }
    public Guid? SupersedesRequestId { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string EvidenceKind { get; init; } = string.Empty;
    public string EvidenceReference { get; init; } = string.Empty;
    public string Status { get; private set; } = Pending;
    public long Version { get; private set; }

    public void Decide(bool approve)
    {
        if (Status != Pending)
            throw new InvalidOperationException("Only a pending stock control request can be decided.");

        Status = approve ? Posted : Rejected;
        Version++;
    }
}

public sealed class StockWriteOffRequest : StockControlRequest
{
    public decimal ReviewedOnHand { get; init; }
    public decimal ReviewedReserved { get; init; }
    public long StockVersion { get; init; }
    public long PhysicalVersion { get; init; }
    public string InspectionNote { get; init; } = string.Empty;
}

public sealed class PostIssueWasteRequest : StockControlRequest
{
    public Guid IssueMovementId { get; init; }
    public Guid JobId { get; init; }
    public Guid RequirementId { get; init; }
    public long JobVersion { get; init; }
    public string SourceToken { get; init; } = string.Empty;
    public decimal IssuedQuantity { get; init; }
    public decimal ReturnedQuantity { get; init; }
    public decimal WasteQuantity { get; init; }
    public string VerificationNote { get; init; } = string.Empty;
}

public abstract class StockControlDecision
{
    public Guid RequestId { get; init; }
    public string Outcome { get; init; } = string.Empty;
    public Guid DecidedBy { get; init; }
    public DateTimeOffset DecidedAt { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string? ReviewTokenDigest { get; init; }
    public Guid OperationReceiptId { get; init; }
    public long ResultingVersion { get; init; }
}

public sealed class StockWriteOffDecision : StockControlDecision;
public sealed class PostIssueWasteDecision : StockControlDecision;
