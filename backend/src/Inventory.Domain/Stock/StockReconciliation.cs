using Inventory.Domain.Catalogue;

namespace Inventory.Domain.Stock;

public sealed class StockCount
{
    private StockCount() { }

    public StockCount(Guid id, Guid materialId, Guid baseUnitId, short precision, decimal observed, StockState state,
        Guid actorId, Guid receiptId, DateTimeOffset recordedAt, string? notes)
    {
        if (!state.OpeningEstablished || !QuantityLimits.ValidThreshold(observed) ||
            !QuantityLimits.FitsPrecision(observed, precision))
            throw new ArgumentException("A count requires opening evidence and a nonnegative exact observation.", nameof(observed));

        Id = id;
        MaterialId = materialId;
        BaseUnitId = baseUnitId;
        QuantityPrecision = precision;
        ObservedQuantity = observed;
        ExpectedOnHand = state.OnHand;
        PhysicalVersionAtCount = state.PhysicalVersion;
        CountedBy = actorId;
        OperationReceiptId = receiptId;
        CountedAt = RecordedAt = recordedAt;
        Notes = notes;
    }

    public Guid Id { get; private set; }
    public Guid MaterialId { get; private set; }
    public Guid BaseUnitId { get; private set; }
    public short QuantityPrecision { get; private set; }
    public decimal ObservedQuantity { get; private set; }
    public decimal ExpectedOnHand { get; private set; }
    public long PhysicalVersionAtCount { get; private set; }
    public Guid CountedBy { get; private set; }
    public Guid OperationReceiptId { get; private set; }
    public DateTimeOffset CountedAt { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }
    public string? Notes { get; private set; }
    public decimal Difference => ObservedQuantity - ExpectedOnHand;
}

public sealed class AdjustmentRequest
{
    public const string Pending = "pending";
    public const string Posted = "posted";
    public const string Rejected = "rejected";

    private AdjustmentRequest() { }

    public AdjustmentRequest(Guid id, StockCount count, string reason, Guid actorId, Guid receiptId, DateTimeOffset recordedAt)
    {
        if (count.Difference == 0)
            throw new ArgumentException("A count with no discrepancy cannot create an adjustment.", nameof(count));
        Id = id;
        CountId = count.Id;
        QuantityDelta = count.Difference;
        Reason = reason;
        RequestedBy = actorId;
        RequestOperationId = receiptId;
        RequestedAt = recordedAt;
    }

    public Guid Id { get; private set; }
    public Guid CountId { get; private set; }
    public decimal QuantityDelta { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public string Status { get; private set; } = Pending;
    public Guid RequestedBy { get; private set; }
    public Guid RequestOperationId { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public Guid? DecisionOperationId { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? DecisionReason { get; private set; }
    public long Version { get; private set; }

    public void Decide(bool approve, string reason, Guid actorId, Guid receiptId, DateTimeOffset recordedAt)
    {
        if (Status != Pending || RequestedBy == actorId)
            throw new InvalidOperationException("A different actor must decide a pending adjustment.");
        Status = approve ? Posted : Rejected;
        DecidedBy = actorId;
        DecisionOperationId = receiptId;
        DecidedAt = recordedAt;
        DecisionReason = reason;
        Version = checked(Version + 1);
    }
}
