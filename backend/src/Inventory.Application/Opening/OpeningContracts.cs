using Inventory.Application.Transactions;
using Inventory.Domain.Opening;
using Inventory.Domain.Stock;

namespace Inventory.Application.Opening;

public sealed record OpeningInput(DateOnly BaselineDate, string SourceReference, IReadOnlyList<OpeningLineInput> Lines);
public sealed record OpeningLineInput(Guid MaterialId, Guid BaseUnitId, decimal Quantity, string? SourceRowReference = null);
public sealed record OpeningDecision(long ExpectedVersion, string Reason, string? SignOffReference = null);

public sealed record OpeningBatchSummary(Guid Id, DateOnly BaselineDate, string SourceReference, string? SourceHash,
    OpeningStatus Status, Guid PreparedBy, DateTimeOffset PreparedAt, Guid? SubmittedBy, DateTimeOffset? SubmittedAt,
    Guid? DecidedBy, DateTimeOffset? DecidedAt, string? DecisionReason, string? SignOffReference, long Version)
{
    public static OpeningBatchSummary From(OpeningBatch batch) => new(batch.Id, batch.BaselineDate, batch.SourceReference,
        batch.SourceHash, batch.Status, batch.PreparedBy, batch.PreparedAt, batch.SubmittedBy, batch.SubmittedAt,
        batch.DecidedBy, batch.DecidedAt, batch.DecisionReason, batch.SignOffReference, batch.Version);
}

public sealed record OpeningLineView(Guid Id, int LineNumber, Guid MaterialId, Guid BaseUnitId, decimal Quantity,
    string? SourceRowReference, Guid? OpeningMovementId);

public sealed record OpeningBatchView(OpeningBatchSummary Summary, IReadOnlyList<OpeningLineView> Lines);
public sealed record OpeningBatchPage(IReadOnlyList<OpeningBatchSummary> Items, int TotalCount);
public sealed record OpeningLockSet(Guid MaterialId, Guid BaseUnitId);
public sealed record LockedOpeningBatch(OpeningBatch Batch, IReadOnlyList<OpeningLine> Lines);

public sealed record OpeningBalanceLabels(Guid MaterialId, string Code, string Name, string CategoryName,
    string UnitSymbol, short Precision, bool Active, decimal? LowStockThreshold);

public sealed record OpeningBalanceView(OpeningBalanceLabels Labels, StockState State, DateTimeOffset AsOf);
public sealed record OpeningPostingView(Guid? PostingId, DateOnly EffectiveDate, IReadOnlyList<Guid> MovementIds,
    IReadOnlyList<OpeningBalanceView> Balances, IReadOnlyList<OperationReference> ResultReferences);
public sealed record OpeningDecisionView(OpeningBatchView Batch, OpeningPostingView? Result);

public interface IOpeningStore
{
    Task<OpeningBatchPage> ListAsync(int offset, int size, OpeningStatus? status, bool descending, CancellationToken ct);
    Task<OpeningBatchView?> FindAsync(Guid id, CancellationToken ct);
    Task<OpeningLockSet[]?> DiscoverAsync(Guid id, CancellationToken ct);
    Task<IReadOnlySet<Guid>> LockActiveUnitsAsync(Guid[] unitIds, CancellationToken ct);
    Task<LockedOpeningBatch?> LockBatchAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<OpeningBalanceLabels>> BalanceLabelsAsync(Guid[] materialIds, CancellationToken ct);
    void Add(OpeningBatch batch);
    void AddLines(IReadOnlyList<OpeningLine> lines);
    Task RemoveDraftLinesAsync(Guid batchId, CancellationToken ct);
}
