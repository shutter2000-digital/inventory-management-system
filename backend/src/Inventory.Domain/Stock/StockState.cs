using Inventory.Domain.Catalogue;

namespace Inventory.Domain.Stock;

public readonly record struct StockEffect(decimal PhysicalDelta, decimal ReservationDelta);

public enum StockFailure
{
    None,
    PendingOpening,
    OpeningAlreadyEstablished,
    InvalidQuantity,
    InvalidPrecision,
    InvalidBalance,
    InsufficientStock,
    RevisionLimit
}

public readonly record struct StockState(decimal OnHand, decimal Reserved, long PhysicalVersion, long Version, bool OpeningEstablished)
{
    public decimal Available => OnHand - Reserved;
    public bool CanEstablishOpening => this == default;

    public StockFailure PlanOpening(decimal quantity, int precision, out StockTransition? transition)
    {
        transition = null;
        if (!CanEstablishOpening)
        {
            return OpeningEstablished ? StockFailure.OpeningAlreadyEstablished : StockFailure.InvalidBalance;
        }
        if (!QuantityLimits.ValidThreshold(quantity))
        {
            return StockFailure.InvalidQuantity;
        }
        if (!QuantityLimits.SupportsPrecision(precision) || !QuantityLimits.FitsPrecision(quantity, precision))
        {
            return StockFailure.InvalidPrecision;
        }

        transition = new StockTransition(this, new StockState(quantity, 0, quantity == 0 ? 0 : 1, 1, true));
        return StockFailure.None;
    }

    public StockFailure Plan(IReadOnlyList<StockEffect> effects, int precision, out StockTransition? transition)
    {
        transition = null;
        if (!OpeningEstablished)
        {
            return StockFailure.PendingOpening;
        }
        if (PhysicalVersion < 0 || Version < PhysicalVersion || OnHand < Reserved || !QuantityLimits.ValidThreshold(Reserved)
            || !QuantityLimits.ValidThreshold(OnHand))
        {
            return StockFailure.InvalidBalance;
        }
        if (!QuantityLimits.SupportsPrecision(precision) || !QuantityLimits.FitsPrecision(OnHand, precision)
            || !QuantityLimits.FitsPrecision(Reserved, precision))
        {
            return StockFailure.InvalidPrecision;
        }

        decimal physical = 0;
        decimal reserved = 0;
        var hasMovement = false;
        if (effects.Count == 0)
        {
            return StockFailure.InvalidQuantity;
        }

        foreach (var (physicalDelta, reservationDelta) in effects)
        {
            if (physicalDelta is < -QuantityLimits.Maximum or > QuantityLimits.Maximum
                || reservationDelta is < -QuantityLimits.Maximum or > QuantityLimits.Maximum
                || (physicalDelta == 0 && reservationDelta == 0))
            {
                return StockFailure.InvalidQuantity;
            }
            if (!QuantityLimits.FitsPrecision(physicalDelta, precision) || !QuantityLimits.FitsPrecision(reservationDelta, precision))
            {
                return StockFailure.InvalidPrecision;
            }

            physical += physicalDelta;
            reserved += reservationDelta;
            hasMovement |= physicalDelta != 0;
        }

        var nextOnHand = OnHand + physical;
        var nextReserved = Reserved + reserved;
        if (nextReserved < 0 || nextOnHand < nextReserved)
        {
            return StockFailure.InsufficientStock;
        }
        if (nextOnHand > QuantityLimits.Maximum || nextReserved > QuantityLimits.Maximum)
        {
            return StockFailure.InvalidQuantity;
        }
        if (Version == long.MaxValue)
        {
            return StockFailure.RevisionLimit;
        }

        var next = new StockState(nextOnHand, nextReserved, PhysicalVersion + (hasMovement ? 1 : 0), Version + 1, true);
        transition = new StockTransition(this, next);
        return StockFailure.None;
    }
}

public sealed class StockTransition
{
    internal StockTransition(StockState before, StockState after)
    {
        Before = before;
        After = after;
    }

    public StockState Before { get; }
    public StockState After { get; }
}
