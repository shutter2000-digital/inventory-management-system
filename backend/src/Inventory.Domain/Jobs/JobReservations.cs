using Inventory.Domain.Catalogue;

namespace Inventory.Domain.Jobs;

public enum ReservationEventKind
{
    Allocated,
    Released,
    Consumed,
    CompensatingRestore,
    CompensatingRelease
}

public static class ReservationEventKinds
{
    public static bool IsSupported(ReservationEventKind kind) =>
        kind is ReservationEventKind.Allocated or ReservationEventKind.Released or ReservationEventKind.Consumed;

    public static string ToDatabaseValue(ReservationEventKind kind) => kind switch
    {
        ReservationEventKind.Allocated => "allocated",
        ReservationEventKind.Released => "released",
        ReservationEventKind.Consumed => "consumed",
        ReservationEventKind.CompensatingRestore => "compensating_restore",
        ReservationEventKind.CompensatingRelease => "compensating_release",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown reservation event kind.")
    };

    public static ReservationEventKind ParseDatabaseValue(string value) => value switch
    {
        "allocated" => ReservationEventKind.Allocated,
        "released" => ReservationEventKind.Released,
        "consumed" => ReservationEventKind.Consumed,
        "compensating_restore" => ReservationEventKind.CompensatingRestore,
        "compensating_release" => ReservationEventKind.CompensatingRelease,
        _ => throw new InvalidOperationException($"Unsupported reservation event kind '{value}'.")
    };
}

public sealed class Reservation
{
    public const int MaximumLines = 100;
    public const int SignOffReferenceLength = 128;

    private Reservation() { }

    public Reservation(Guid id, Guid requirementId, Guid jobId, Guid materialId, decimal allocatedQuantity,
        short quantityPrecision, Guid actorId, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty || requirementId == Guid.Empty || jobId == Guid.Empty || materialId == Guid.Empty || actorId == Guid.Empty)
            throw new ArgumentException("Reservation identities and actor must be nonempty UUIDs.");
        if (!QuantityLimits.SupportsPrecision(quantityPrecision))
            throw new ArgumentOutOfRangeException(nameof(quantityPrecision), "Use a precision from zero to six.");
        if (!JobRequirement.IsPositiveQuantity(allocatedQuantity))
            throw new ArgumentOutOfRangeException(nameof(allocatedQuantity), "Allocated quantity must be positive and within range.");
        if (!QuantityLimits.FitsPrecision(allocatedQuantity, quantityPrecision))
            throw new ArgumentOutOfRangeException(nameof(allocatedQuantity), "Allocated quantity exceeds the requirement precision.");

        Id = id;
        RequirementId = requirementId;
        JobId = jobId;
        MaterialId = materialId;
        AllocatedQuantity = allocatedQuantity;
        RemainingQuantity = allocatedQuantity;
        CreatedBy = actorId;
        CreatedAt = createdAt;
        Version = 0;
    }

    public Guid Id { get; private set; }
    public Guid RequirementId { get; private set; }
    public Guid JobId { get; private set; }
    public Guid MaterialId { get; private set; }
    public decimal AllocatedQuantity { get; private set; }
    public decimal RemainingQuantity { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public long Version { get; private set; }

    public bool IsOutstanding => RemainingQuantity > 0;
    public decimal SettledQuantity => AllocatedQuantity - RemainingQuantity;

    public bool CanRelease(decimal quantity, short quantityPrecision) =>
        QuantityLimits.SupportsPrecision(quantityPrecision)
        && JobRequirement.IsPositiveQuantity(quantity)
        && QuantityLimits.FitsPrecision(quantity, quantityPrecision)
        && quantity <= RemainingQuantity
        && Version < long.MaxValue;

    public void Release(decimal quantity, short quantityPrecision)
    {
        if (!CanRelease(quantity, quantityPrecision))
            throw new InvalidOperationException("Release quantity must be exact, positive and at most the remaining reservation.");

        RemainingQuantity -= quantity;
        Version = checked(Version + 1);
    }

    public bool CanConsume(decimal quantity, short quantityPrecision) =>
        QuantityLimits.SupportsPrecision(quantityPrecision)
        && JobRequirement.IsPositiveQuantity(quantity)
        && QuantityLimits.FitsPrecision(quantity, quantityPrecision)
        && quantity <= RemainingQuantity
        && Version < long.MaxValue;

    public void Consume(decimal quantity, short quantityPrecision)
    {
        if (!CanConsume(quantity, quantityPrecision))
            throw new InvalidOperationException("Consumed quantity must be exact, positive and at most the remaining reservation.");

        RemainingQuantity -= quantity;
        Version = checked(Version + 1);
    }

    public static decimal UnallocatedDemand(decimal requiredQuantity, decimal effectiveNetIssued, decimal outstandingReservation)
    {
        if (requiredQuantity < 0 || effectiveNetIssued < 0 || outstandingReservation < 0)
            throw new ArgumentOutOfRangeException(nameof(requiredQuantity), "Demand calculation inputs must be nonnegative.");

        var remaining = requiredQuantity - effectiveNetIssued - outstandingReservation;
        return remaining > 0 ? remaining : 0m;
    }

    public static decimal ProposedInitialAllocation(decimal requiredQuantity, decimal availableStock)
    {
        if (requiredQuantity < 0)
            throw new ArgumentOutOfRangeException(nameof(requiredQuantity), "Required quantity must be nonnegative.");

        return availableStock <= 0 || requiredQuantity == 0 ? 0m : Math.Min(requiredQuantity, availableStock);
    }

    public static bool CanAllocate(decimal requested, decimal unallocatedDemand, decimal availableStock, short quantityPrecision) =>
        QuantityLimits.SupportsPrecision(quantityPrecision)
        && JobRequirement.IsPositiveQuantity(requested)
        && QuantityLimits.FitsPrecision(requested, quantityPrecision)
        && unallocatedDemand >= 0
        && availableStock >= 0
        && requested <= unallocatedDemand
        && requested <= availableStock;

    public static bool Reconciles(decimal allocatedQuantity, decimal remainingQuantity,
        IEnumerable<(ReservationEventKind Kind, decimal Quantity)> events)
    {
        if (!JobRequirement.IsPositiveQuantity(allocatedQuantity) || remainingQuantity < 0 || remainingQuantity > allocatedQuantity)
            return false;

        var allocatedEvents = 0;
        decimal allocated = 0m;
        decimal released = 0m;
        decimal consumed = 0m;
        foreach (var (kind, quantity) in events)
        {
            if (!ReservationEventKinds.IsSupported(kind))
                throw new NotSupportedException($"Reservation event kind '{kind}' is not enabled in IMS-021.");
            if (!JobRequirement.IsPositiveQuantity(quantity))
                return false;
            if (kind == ReservationEventKind.Allocated)
            {
                allocatedEvents++;
                allocated += quantity;
            }
            else if (kind == ReservationEventKind.Released)
            {
                released += quantity;
            }
            else
            {
                consumed += quantity;
            }
        }

        return allocatedEvents == 1 && allocated == allocatedQuantity && allocated - released - consumed == remainingQuantity;
    }
}

public sealed class ReservationEvent
{
    private ReservationEvent() { }

    private ReservationEvent(Guid id, Guid reservationId, Guid operationReceiptId, int eventNo, ReservationEventKind kind,
        decimal quantity, long positionVersion, Guid actorId, DateTimeOffset recordedAt, DateOnly effectiveDate,
        string? reason, Guid? issueMovementId)
    {
        Id = id;
        ReservationId = reservationId;
        OperationReceiptId = operationReceiptId;
        EventNo = eventNo;
        Kind = kind;
        Quantity = quantity;
        PositionVersion = positionVersion;
        ActorId = actorId;
        RecordedAt = recordedAt;
        EffectiveDate = effectiveDate;
        Reason = reason;
        IssueMovementId = issueMovementId;
    }

    public Guid Id { get; private set; }
    public Guid ReservationId { get; private set; }
    public Guid OperationReceiptId { get; private set; }
    public int EventNo { get; private set; }
    public ReservationEventKind Kind { get; private set; }
    public decimal Quantity { get; private set; }
    public long PositionVersion { get; private set; }
    public Guid ActorId { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }
    public DateOnly EffectiveDate { get; private set; }
    public string? Reason { get; private set; }
    public Guid? IssueMovementId { get; private set; }

    public static ReservationEvent Create(Guid id, Reservation reservation, Guid operationReceiptId, int eventNo,
        ReservationEventKind kind, decimal quantity, short quantityPrecision, long positionVersion, Guid actorId,
        DateTimeOffset recordedAt, DateOnly effectiveDate, string? reason, Guid? issueMovementId = null)
    {
        if (!ReservationEventKinds.IsSupported(kind))
            throw new NotSupportedException($"Reservation event kind '{kind}' is not enabled in IMS-021.");
        if (id == Guid.Empty || operationReceiptId == Guid.Empty || actorId == Guid.Empty)
            throw new ArgumentException("Reservation event identities must be nonempty UUIDs.");
        if (eventNo <= 0)
            throw new ArgumentOutOfRangeException(nameof(eventNo), "Event sequence number must be positive.");
        if (positionVersion <= 0)
            throw new ArgumentOutOfRangeException(nameof(positionVersion), "Stock position projection version must be positive.");
        if (!QuantityLimits.SupportsPrecision(quantityPrecision) || !JobRequirement.IsPositiveQuantity(quantity)
            || !QuantityLimits.FitsPrecision(quantity, quantityPrecision))
            throw new ArgumentOutOfRangeException(nameof(quantity), "Event quantity must be exact, positive and within range.");

        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (normalizedReason is not null && !CatalogueText.ValidText(normalizedReason, CatalogueText.NotesLength))
            throw new ArgumentException("Reason exceeds the maximum length.", nameof(reason));
        if (kind == ReservationEventKind.Released && normalizedReason is null)
            throw new ArgumentException("A release event requires a nonblank reason.", nameof(reason));
        if (kind == ReservationEventKind.Consumed)
        {
            if (issueMovementId is not Guid movementId || movementId == Guid.Empty)
                throw new ArgumentException("A consumed reservation event requires a nonempty issue movement UUID.", nameof(issueMovementId));
        }
        else if (issueMovementId is not null)
        {
            throw new ArgumentException("Only consumed reservation events may reference an issue movement.", nameof(issueMovementId));
        }
        if (kind == ReservationEventKind.Allocated && (quantity != reservation.AllocatedQuantity
            || actorId != reservation.CreatedBy || recordedAt != reservation.CreatedAt))
            throw new InvalidOperationException("An allocation event must match its reservation's original quantity and attribution.");

        return new ReservationEvent(id, reservation.Id, operationReceiptId, eventNo, kind, quantity, positionVersion,
            actorId, recordedAt, effectiveDate, normalizedReason, issueMovementId);
    }

    public static ReservationEvent Allocated(Guid id, Reservation reservation, Guid operationReceiptId, int eventNo,
        short quantityPrecision, long positionVersion, DateOnly effectiveDate, string? reason = null) =>
        Create(id, reservation, operationReceiptId, eventNo, ReservationEventKind.Allocated, reservation.AllocatedQuantity,
            quantityPrecision, positionVersion, reservation.CreatedBy, reservation.CreatedAt, effectiveDate, reason);

    public static ReservationEvent Released(Guid id, Reservation reservation, Guid operationReceiptId, int eventNo,
        decimal quantity, short quantityPrecision, long positionVersion, Guid actorId, DateTimeOffset recordedAt,
        DateOnly effectiveDate, string reason) =>
        Create(id, reservation, operationReceiptId, eventNo, ReservationEventKind.Released, quantity,
            quantityPrecision, positionVersion, actorId, recordedAt, effectiveDate, reason);

    public static ReservationEvent Consumed(Guid id, Reservation reservation, Guid operationReceiptId, int eventNo,
        Guid issueMovementId, decimal quantity, short quantityPrecision, long positionVersion, Guid actorId,
        DateTimeOffset recordedAt, DateOnly effectiveDate, string? reason = null) =>
        Create(id, reservation, operationReceiptId, eventNo, ReservationEventKind.Consumed, quantity,
            quantityPrecision, positionVersion, actorId, recordedAt, effectiveDate, reason, issueMovementId);
}
