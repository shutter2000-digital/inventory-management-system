using System.Collections.Immutable;
using Inventory.Application.Transactions;
using Inventory.Domain.Jobs;
using Inventory.Domain.Opening;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed class StockLockPlan(IEnumerable<Guid> materialIds, IEnumerable<Guid>? jobIds = null)
{
    public ImmutableArray<Guid> MaterialIds { get; } = OrderedIds(materialIds);
    public ImmutableArray<Guid> JobIds { get; } = OrderedIds(jobIds ?? []);

    public bool Matches(StockLockPlan latest) =>
        JobIds.SequenceEqual(latest.JobIds) && MaterialIds.SequenceEqual(latest.MaterialIds);

    private static ImmutableArray<Guid> OrderedIds(IEnumerable<Guid> ids) => [.. ids.Distinct().Order()];
}

public sealed record LockedStockPosition(Guid MaterialId, Guid BaseUnitId, short Precision, bool Active, StockState State);
public sealed record StockLockResult(IReadOnlyList<LockedStockPosition> Positions, BusinessFailure? Failure = null)
{
    public IReadOnlyList<Job> Jobs { get; init; } = [];
}
public sealed record LockedReceiptPosition(LockedStockPosition Position, StockBalanceLabels Labels, bool HasOpeningEvidence);
public sealed record ReceiptStockLockResult(IReadOnlyList<LockedReceiptPosition> Positions, BusinessFailure? Failure = null);

public enum PhysicalPostingKind
{
    Receipt,
    Issue,
    InStockWaste,
    Adjustment,
    ReceiptCorrection
}

public sealed record PhysicalLine(Guid MaterialId, Guid BaseUnitId, decimal QuantityDelta, string? NonJobPurpose = null);

public sealed record PhysicalPostingDraft(PhysicalPostingKind Kind, IReadOnlyList<PhysicalLine> Lines, DateOnly? EffectiveDate = null,
    string? DeliveryReference = null, string? Reason = null, Guid? SupplierId = null, Guid? AdjustmentRequestId = null,
    Guid? WriteOffRequestId = null);

public sealed record PostedPosition(Guid MaterialId, StockState Before, StockState After);

public sealed record StagedPosting(Guid PostingId, DateOnly EffectiveDate, IReadOnlyList<Guid> MovementIds,
    IReadOnlyList<PostedPosition> Positions);

public sealed record StockStageResult(StagedPosting? Posting = null, BusinessFailure? Failure = null, bool RecomputeResources = false);

public sealed record OpeningMovement(Guid LineId, Guid MovementId);

public sealed record StagedOpening(Guid? PostingId, DateOnly EffectiveDate, IReadOnlyList<OpeningMovement> Movements,
    IReadOnlyList<PostedPosition> Positions);

public sealed record OpeningStageResult(StagedOpening? Opening = null, BusinessFailure? Failure = null);

public sealed record ReservationStockEffect(Guid MaterialId, decimal ReservationDelta);

public sealed record StagedReservationPositions(DateOnly EffectiveDate, IReadOnlyList<PostedPosition> Positions);

public sealed record ReservationStageResult(StagedReservationPositions? Staged = null, BusinessFailure? Failure = null,
    bool RecomputeResources = false);

public enum IssueSourceMode
{
    Reserved,
    UnreservedJob,
    UnreservedNonJob
}

public static class IssueSourceModes
{
    public static string ToDatabaseValue(IssueSourceMode mode) => mode switch
    {
        IssueSourceMode.Reserved => "reserved",
        IssueSourceMode.UnreservedJob => "unreserved_job",
        IssueSourceMode.UnreservedNonJob => "non_job",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown issue source mode.")
    };

    public static string ToApiValue(IssueSourceMode mode) => mode switch
    {
        IssueSourceMode.Reserved => "reserved",
        IssueSourceMode.UnreservedJob => "unreservedJob",
        IssueSourceMode.UnreservedNonJob => "unreservedNonJob",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown issue source mode.")
    };

    public static bool TryParseApiValue(string? value, out IssueSourceMode mode)
    {
        switch (value)
        {
            case "reserved": mode = IssueSourceMode.Reserved; return true;
            case "unreservedJob": mode = IssueSourceMode.UnreservedJob; return true;
            case "unreservedNonJob": mode = IssueSourceMode.UnreservedNonJob; return true;
            default: mode = default; return false;
        }
    }
}

public sealed record StockIssueAllocationDraft(Guid ReservationId, decimal Quantity);

public sealed record StockIssueLineDraft(IssueSourceMode Mode, Guid MaterialId, Guid BaseUnitId, decimal Quantity,
    Guid? JobId = null, Guid? RequirementId = null, string? NonJobPurpose = null,
    IReadOnlyList<StockIssueAllocationDraft>? Allocations = null);

public sealed record StockIssueDraft(IReadOnlyList<StockIssueLineDraft> Lines, DateOnly? EffectiveDate = null,
    string? Reference = null, string? Notes = null, Guid? WasteReplacementRequestId = null);

public sealed record StagedIssueMovement(Guid MovementId, int LineNo, Guid MaterialId, long PhysicalVersion, long PositionVersion);

public sealed record StagedIssue(Guid PostingId, DateOnly EffectiveDate, IReadOnlyList<StagedIssueMovement> Movements,
    IReadOnlyList<PostedPosition> Positions);

public sealed record IssueStageResult(StagedIssue? Issue = null, BusinessFailure? Failure = null, bool RecomputeResources = false);

public interface IStockWriter
{
    Task<StockLockResult> LockAsync(StockLockPlan plan, CancellationToken ct);
    Task<ReceiptStockLockResult> LockReceiptAsync(StockLockPlan plan, CancellationToken ct);
    StockStageResult StagePhysical(BusinessTransaction transaction, PhysicalPostingDraft draft);
    OpeningStageResult StageOpening(BusinessTransaction transaction, OpeningBatch approved, IReadOnlyList<OpeningLine> lines);
    ReservationStageResult StageReservations(BusinessTransaction transaction, IReadOnlyList<ReservationStockEffect> effects);
    IssueStageResult StageIssue(BusinessTransaction transaction, StockIssueDraft draft);
    ReturnStageResult StageReturn(BusinessTransaction transaction, DateOnly effectiveDate, IReadOnlyList<StockReturnLineDraft> lines);
    Guid StagePostIssueWaste(BusinessTransaction transaction, PostIssueWasteRequest request);
}

public static class StockBusinessDate
{
    private static readonly TimeZoneInfo Colombo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");

    public static DateOnly At(DateTimeOffset utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, Colombo).Date);
}
