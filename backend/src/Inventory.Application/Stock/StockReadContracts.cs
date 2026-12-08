using Inventory.Application.Authorization;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public enum LowStockStatus
{
    Low,
    Normal,
    Unconfigured,
    Uninitialized
}

public sealed record StockBalanceLabels(Guid MaterialId, string Code, string Name, string CategoryName,
    string UnitSymbol, short Precision, bool Active, decimal? LowStockThreshold, Guid BaseUnitId = default);

public sealed record StockBalanceView(StockBalanceLabels Labels, StockState State, DateTimeOffset AsOf)
{
    public LowStockStatus LowStockStatus => !State.OpeningEstablished ? LowStockStatus.Uninitialized
        : Labels.LowStockThreshold is not decimal threshold ? LowStockStatus.Unconfigured
        : Labels.Active && State.Available <= threshold ? LowStockStatus.Low : LowStockStatus.Normal;
}

public sealed record StockBalanceQuery(int Offset, int Limit, string? Search, string? Sort, bool Descending,
    Guid? CategoryId, bool? Active, bool? OpeningEstablished, LowStockStatus? LowStock);

public sealed record StockPage<T>(IReadOnlyList<T> Items, int TotalCount);

public sealed record StockUnitTotal(Guid BaseUnitId, string Unit, decimal OnHand, decimal Reserved)
{
    public decimal Available => OnHand - Reserved;
}

public sealed record CurrentStockReport(StockPage<StockBalanceView> Page, IReadOnlyList<StockUnitTotal> UnitTotals,
    DateTimeOffset AsOf);

public sealed record StockMovementQuery(int Offset, int Limit, string? Search, bool Descending,
    Guid? MaterialId, Guid? SupplierId, string? Kind, DateOnly? From, DateOnly? To, Guid? JobId = null);

public sealed record StockActor(Guid Id, string DisplayName);
public sealed record StockHistorySource(Guid? SupplierId, string? Reference, string? Reason, Guid? OpeningBatchId,
    string? IssueReference = null);

public sealed record StockMovementConsumptionView(Guid EventId, Guid ReservationId, decimal Quantity, long PositionVersion);

public sealed record StockMovementView(Guid Id, Guid PostingId, int LineNo, Guid MaterialId, string MaterialCode,
    string MaterialName, Guid BaseUnitId, string Unit, string Kind, decimal QuantityDelta, long PhysicalVersion,
    DateOnly EffectiveDate, DateTimeOffset RecordedAt, StockActor Actor, StockHistorySource Source, Guid? OpeningLineId,
    Guid? JobId = null, Guid? RequirementId = null, string? JobCardReference = null, string? IssueSource = null,
    IReadOnlyList<StockMovementConsumptionView>? ConsumedReservations = null,
    Guid? OriginalIssueMovementId = null, Guid? DispositionId = null);

public sealed record StockPostingView(Guid Id, string Kind, DateOnly EffectiveDate, DateTimeOffset RecordedAt,
    StockActor Actor, StockHistorySource Source, IReadOnlyList<StockMovementView> Movements);

public interface IStockReader
{
    Task<IReadOnlyDictionary<Guid, short>> PrecisionsAsync(Guid[] materialIds, CancellationToken ct);
    Task<StockPage<StockBalanceView>> BalancesAsync(StockBalanceQuery query, CancellationToken ct);
    Task<CurrentStockReport> ReportBalancesAsync(StockBalanceQuery query, CancellationToken ct);
    Task<StockBalanceView?> BalanceAsync(Guid materialId, CancellationToken ct);
    Task<OperationalStockLookup?> LookupAsync(string codeKey, CancellationToken ct);
    Task<StockPage<StockMovementView>> MovementsAsync(StockMovementQuery query, bool supplierScope, bool jobScope, CancellationToken ct);
    Task<StockMovementView?> MovementAsync(Guid id, bool supplierScope, bool jobScope, CancellationToken ct);
    Task<StockPostingView?> PostingAsync(Guid id, bool supplierScope, bool jobScope, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, OriginalIssueView>> OriginalIssuesAsync(Guid[] ids, bool jobScope, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, IssueDispositionTotals>> DispositionTotalsAsync(Guid[] issueIds, CancellationToken ct);
    Task<IssueDispositionsView?> DispositionsAsync(Guid issueId, int offset, int limit, bool jobScope, CancellationToken ct);
}
