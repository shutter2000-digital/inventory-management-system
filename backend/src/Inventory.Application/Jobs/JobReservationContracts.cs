using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed record ReserveJobStockLineInput(Guid RequirementId, Guid MaterialId, decimal Quantity, long? ExpectedStockVersion = null);
public sealed record ReserveJobStockInput(long ExpectedJobVersion, long ExpectedApprovedRevision,
    IReadOnlyList<ReserveJobStockLineInput> Lines, string? Reason = null);

public sealed record ReleaseJobReservationLineInput(Guid ReservationId, Guid RequirementId, Guid MaterialId,
    decimal Quantity, long ExpectedReservationVersion);
public sealed record ReleaseJobReservationInput(long ExpectedJobVersion, string Reason,
    IReadOnlyList<ReleaseJobReservationLineInput> Lines);

public sealed record ReallocateJobStockLineInput(Guid SourceReservationId, Guid SourceRequirementId,
    Guid DestinationRequirementId, Guid MaterialId, decimal Quantity, long ExpectedSourceReservationVersion);
public sealed record ReallocateJobStockInput(Guid SourceJobId, long ExpectedSourceJobVersion,
    Guid DestinationJobId, long ExpectedDestinationJobVersion, long ExpectedDestinationApprovedRevision,
    string Reason, IReadOnlyList<ReallocateJobStockLineInput> Lines);

public sealed record ActivationAllocationLineInput(Guid RequirementId, Guid MaterialId, decimal RequiredQuantity,
    decimal ProposedAllocation, long ExpectedStockVersion);
public sealed record ActivateJobInput(long ExpectedJobVersion, long ExpectedRequirementRevision,
    string Reason, IReadOnlyList<ActivationAllocationLineInput> Allocations, string? SignOffReference = null);

public sealed record AllocationPlanLineView(Guid RequirementId, long RequirementVersion, JobMaterialView Material,
    decimal RequiredQuantity, decimal? AvailableQuantity, decimal ProposedAllocation, decimal ProposedShortage,
    long StockVersion, long StockPhysicalVersion, bool Eligible, string? IneligibilityReason);

public sealed record AllocationPlanView(Guid JobId, string JobCardReference, JobStatus JobStatus, long JobVersion,
    long RequirementRevision, bool ActivationEnabled, bool ActorCanActivate, bool PlanEligible, bool CanActivate,
    bool EmptyBom, DateTimeOffset AsOf, IReadOnlyList<AllocationPlanLineView> Lines);

public sealed record AllocationPlanLookup(bool Found, bool IsDraft, AllocationPlanView? Plan);

public sealed record JobRequirementCommitmentView(Guid RequirementId, long RequirementVersion, JobMaterialView Material,
    decimal ApprovedQuantity, decimal EffectiveNetIssued, decimal AllocatedTotal, decimal ReleasedTotal,
    decimal ConsumedTotal, decimal OutstandingReserved, decimal UnallocatedDemand, decimal Shortage,
    decimal? CurrentAvailable, bool CurrentAvailableDisclosed);

public sealed record JobReservationView(Guid Id, Guid RequirementId, JobMaterialView Material,
    decimal AllocatedQuantity, decimal ReleasedQuantity, decimal ConsumedQuantity, decimal RemainingQuantity, long Version,
    Guid CreatedBy, DateTimeOffset CreatedAt, int EventCount);

public sealed record JobReservationsQuery(int Offset, int Limit, Guid? RequirementId, Guid? MaterialId,
    bool? OnlyOutstanding, bool Descending);

public sealed record JobReservationsPageView(Guid JobId, string JobCardReference, JobStatus Status, long Version,
    long CurrentRequirementRevision, long? OriginalApprovedRevision, long? CurrentApprovedRevision,
    bool HasApprovedRequirements, IReadOnlyList<JobRequirementCommitmentView> Requirements,
    IReadOnlyList<JobReservationView> Items, int TotalCount);

public sealed record ReservationEventView(Guid Id, Guid ReservationId, int EventNo, ReservationEventKind Kind,
    decimal Quantity, long PositionVersion, Guid ActorId, string ActorDisplayName,
    DateTimeOffset RecordedAt, DateOnly EffectiveDate, string? Reason, Guid? IssueMovementId);

public sealed record ReservationEventPageView(IReadOnlyList<ReservationEventView> Items, int TotalCount);

public sealed record CommittedReservationLineView(Guid ReservationId, Guid RequirementId, Guid MaterialId,
    Guid BaseUnitId, string UnitSymbol, short QuantityPrecision, decimal AllocatedQuantity,
    decimal PreviousRemainingQuantity, decimal RemainingQuantity, decimal DeltaQuantity,
    long ReservationVersion, Guid EventId, int EventNo, ReservationEventKind EventKind,
    long PositionVersion, long PositionPhysicalVersion, decimal RequirementRemainingUnallocated);

public sealed record JobReservationOperationView(string Operation, DateOnly EffectiveDate, Guid JobId,
    long JobVersion, long ApprovedRevision, string? Reason,
    IReadOnlyList<CommittedReservationLineView> Reservations, IReadOnlyList<OperationReference> ResultReferences);

public sealed record JobReallocationOperationView(string Operation, DateOnly EffectiveDate,
    Guid SourceJobId, long SourceJobVersion, Guid DestinationJobId, long DestinationJobVersion,
    long DestinationApprovedRevision, string Reason,
    IReadOnlyList<CommittedReservationLineView> Released, IReadOnlyList<CommittedReservationLineView> Allocated,
    IReadOnlyList<OperationReference> ResultReferences);

public sealed record ActivationLineResultView(Guid RequirementId, Guid MaterialId, Guid BaseUnitId, string UnitSymbol,
    short QuantityPrecision, decimal RequiredQuantity, decimal AllocatedQuantity, decimal Shortage,
    Guid? ReservationId, Guid? EventId, long PositionVersion, long PositionPhysicalVersion);

public sealed record ActivateJobResultView(JobView Job, long ReviewedDraftRevision, DateOnly EffectiveDate,
    string Reason, string? SignOffReference, Guid ApprovedBy, DateTimeOffset ApprovedAt,
    IReadOnlyList<ActivationLineResultView> Allocations, IReadOnlyList<OperationReference> ResultReferences);

public sealed record LockedMaterialEligibility(Guid MaterialId, string Code, string Name, string CategoryName,
    Guid BaseUnitId, string UnitSymbol, short QuantityPrecision, decimal? LowStockThreshold, bool Active,
    bool CategoryActive, bool UnitActive, short UnitMaxPrecision, bool OpeningEstablished, bool HasOpeningEvidence)
{
    public bool IsCatalogueActive => Active && CategoryActive && UnitActive && QuantityPrecision <= UnitMaxPrecision;
    public bool HasVerifiedOpening => OpeningEstablished && HasOpeningEvidence;
    public bool MatchesRequirement(JobRequirement requirement) =>
        BaseUnitId == requirement.BaseUnitId && QuantityPrecision == requirement.QuantityPrecision;
    public JobMaterialView ToMaterialView(JobRequirement requirement) =>
        new(MaterialId, Code, Name, requirement.BaseUnitId, UnitSymbol, requirement.QuantityPrecision, Active, HasVerifiedOpening);
    public StockBalanceLabels ToBalanceLabels() =>
        new(MaterialId, Code, Name, CategoryName, UnitSymbol, QuantityPrecision, Active, LowStockThreshold);
}

public interface IJobReservationStore
{
    Task<AllocationPlanLookup> ReadAllocationPlanAsync(Guid jobId, bool actorCanActivate, CancellationToken ct);
    Task<JobReservationsPageView?> ReadJobReservationsAsync(Guid jobId, JobReservationsQuery query,
        bool discloseAvailability, CancellationToken ct);
    Task<ReservationEventPageView?> ReadReservationEventsAsync(Guid jobId, Guid reservationId,
        int offset, int limit, bool descending, CancellationToken ct);
    Task<Guid[]> DiscoverJobMaterialsAsync(Guid[] jobIds, CancellationToken ct);
    Task<HashSet<Guid>> FindForeignReservationIdsAsync(Guid[] reservationIds, Guid expectedJobId, CancellationToken ct);
    Task<HashSet<Guid>> FindForeignRequirementIdsAsync(Guid[] requirementIds, Guid expectedJobId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, LockedMaterialEligibility>> LockMaterialContextAsync(
        IReadOnlyList<LockedStockPosition> positions, CancellationToken ct);
    Task<IReadOnlyList<JobRequirement>> LockRequirementsAsync(Guid[] jobIds, CancellationToken ct);
    Task<IReadOnlyList<Reservation>> LockReservationsAsync(Guid[] jobIds, CancellationToken ct);
    Task<IReadOnlyList<JobRequirementRevisionLine>> ReadRevisionLinesAsync(Guid jobId, long revision, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, decimal>> ReadEffectiveNetIssuedByRequirementAsync(Guid[] jobIds, CancellationToken ct);
    void StageReservations(IEnumerable<Reservation> newReservations, IEnumerable<ReservationEvent> events);
    Task StageApprovedRevisionAsync(JobRequirementRevision revision, IEnumerable<JobRequirementRevisionLine> lines,
        CancellationToken ct);
}
