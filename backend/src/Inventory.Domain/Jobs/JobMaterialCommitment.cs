namespace Inventory.Domain.Jobs;

public enum MaterialCoverage
{
    Covered,
    PartiallyCovered,
    Unallocated
}

public readonly record struct JobMaterialCommitment(decimal RequiredQuantity, decimal GrossIssued,
    decimal EffectiveNetIssued, decimal OutstandingReserved, decimal PostIssueWaste = 0m)
{
    public decimal ReusableReturned => GrossIssued - EffectiveNetIssued;
    public decimal NonWasteNetIssued => EffectiveNetIssued - PostIssueWaste;
    public decimal UnallocatedDemand => Reservation.UnallocatedDemand(RequiredQuantity, EffectiveNetIssued, OutstandingReserved);
    public decimal RemainingIssueDemand => Math.Max(0m, RequiredQuantity - EffectiveNetIssued);
    public MaterialCoverage Coverage => UnallocatedDemand == 0 ? MaterialCoverage.Covered
        : UnallocatedDemand == RequiredQuantity ? MaterialCoverage.Unallocated : MaterialCoverage.PartiallyCovered;

    public decimal CoverableShortage(decimal currentAvailable) => Math.Min(UnallocatedDemand, currentAvailable);

    public bool AllowsOrdinaryCompletion => EffectiveNetIssued == RequiredQuantity && OutstandingReserved == 0 && PostIssueWaste == 0;
    public bool AllowsOrdinaryCancellation => EffectiveNetIssued == 0 && PostIssueWaste == 0;
}
