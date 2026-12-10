using Inventory.Application.Transactions;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed record StockReturnLineInput(Guid IssueMovementId, decimal Quantity, string Reason);
public sealed record StockReturnInput(DateOnly? EffectiveDate, IReadOnlyList<StockReturnLineInput> Lines);

public sealed record OriginalIssueView(Guid MovementId, Guid MaterialId, Guid BaseUnitId, string UnitSymbol,
    short QuantityPrecision, Guid? JobId, Guid? RequirementId, decimal IssuedQuantity, bool Ordinary = false);

public sealed record IssueDispositionTotals(decimal Returned = 0m, decimal Waste = 0m, int Events = 0)
{
    public IssueDispositionCapacity Against(OriginalIssueView issue) => new(issue.IssuedQuantity, Returned, Waste);
}

public sealed record IssueDispositionView(Guid Id, int EventNo, string Kind, decimal Quantity,
    Guid? ReturnMovementId, DateOnly EffectiveDate, DateTimeOffset RecordedAt, StockActor Actor, string? Reason);

public sealed record IssueDispositionsView(OriginalIssueView Issue, IssueDispositionCapacity Capacity,
    StockPage<IssueDispositionView> Dispositions);

public sealed record StockReturnLineDraft(OriginalIssueView Issue, decimal Quantity, string Reason);
public sealed record StagedReturnLine(Guid MovementId, Guid DispositionId, int LineNo, long PhysicalVersion, long PositionVersion);
public sealed record StagedReturn(Guid PostingId, DateOnly EffectiveDate, IReadOnlyList<StagedReturnLine> Lines,
    IReadOnlyList<PostedPosition> Positions);
public sealed record ReturnStageResult(StagedReturn? Return = null, BusinessFailure? Failure = null);

public sealed record CommittedReturnLineView(Guid IssueMovementId, Guid ReturnMovementId, Guid DispositionId,
    int LineNo, Guid MaterialId, Guid BaseUnitId, string UnitSymbol, short QuantityPrecision, decimal Quantity,
    string Reason, Guid? JobId, Guid? RequirementId, long PositionPhysicalVersion, long PositionVersion,
    decimal EffectiveReturnedQuantity, decimal RemainingDispositionCapacity);

public sealed record StockReturnResultView(Guid PostingId, DateOnly EffectiveDate, DateTimeOffset RecordedAt,
    IReadOnlyList<CommittedReturnLineView> Lines, IReadOnlyList<StockBalanceView> Balances,
    IReadOnlyList<Guid> AffectedJobs, IReadOnlyList<OperationReference> ResultReferences);
