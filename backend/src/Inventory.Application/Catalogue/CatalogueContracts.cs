using Inventory.Application.Authorization;
using Inventory.Domain.Catalogue;

namespace Inventory.Application.Catalogue;

public sealed record MaterialInput(string Code, string Name, Guid CategoryId, Guid BaseUnitId,
    int QuantityPrecision, decimal? LowStockThreshold, string? Notes);
public sealed record CategoryInput(string Code, string Name);
public sealed record UnitInput(string Code, string Name, string Symbol, int Precision);
public sealed record ArchiveInput(long ExpectedVersion, string Reason);

public sealed record UnitSummary(Guid Id, string Symbol, string Name, short Precision);

public sealed record MaterialView(Guid Id, string Code, string Name, Guid CategoryId, Guid BaseUnitId, UnitSummary Unit,
    short QuantityPrecision, decimal? LowStockThreshold, string? Notes, bool Active, long Version,
    bool OpeningEstablished, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record CategoryView(Guid Id, string Code, string Name, bool Active, long Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record UnitView(Guid Id, string Code, string Name, string Symbol, short Precision, bool Active, long Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record CategoryOption(string Code, string Name);
public sealed record UnitOption(string Symbol, string Name);

public sealed record CataloguePage<T>(IReadOnlyList<T> Items, int TotalCount);

public sealed record CatalogueQuery(int Offset, int Limit, string? Search, string? Sort, bool Descending, bool? Active,
    Guid? CategoryId = null, bool? OpeningEstablished = null);

public interface ICatalogueReader
{
    Task<CataloguePage<MaterialView>> MaterialsAsync(CatalogueQuery query, CancellationToken ct);
    Task<MaterialView?> MaterialAsync(Guid id, CancellationToken ct);
    Task<CataloguePage<OperationalMaterialLookup>> LookupMaterialsAsync(CatalogueQuery query, CancellationToken ct);
    Task<OperationalMaterialLookup?> LookupMaterialAsync(string codeKey, CancellationToken ct);
    Task<CataloguePage<CategoryView>> CategoriesAsync(CatalogueQuery query, CancellationToken ct);
    Task<CategoryView?> CategoryAsync(Guid id, CancellationToken ct);
    Task<CataloguePage<UnitView>> UnitsAsync(CatalogueQuery query, CancellationToken ct);
    Task<UnitView?> UnitAsync(Guid id, CancellationToken ct);
    Task<CataloguePage<CategoryOption>> CategoryOptionsAsync(CatalogueQuery query, CancellationToken ct);
    Task<CataloguePage<UnitOption>> UnitOptionsAsync(CatalogueQuery query, CancellationToken ct);
}

public interface ICatalogueWriter
{
    void Add(Material material, StockPosition position);
    void Add(MaterialCategory category);
    void Add(UnitOfMeasure unit);
    Task<StockPosition?> LockPositionAsync(Guid materialId, CancellationToken ct);
    Task<Material?> LockMaterialAsync(Guid id, CancellationToken ct);
    Task<MaterialCategory?> LockCategoryAsync(Guid id, CancellationToken ct);
    Task<UnitOfMeasure?> LockUnitAsync(Guid id, CancellationToken ct);
    Task<bool> HasActiveCategoryReferencesAsync(Guid id, CancellationToken ct);
    Task<bool> HasActiveUnitReferencesAsync(Guid id, CancellationToken ct);
    Task<bool> HasUnitPrecisionConflictAsync(Guid id, short precision, CancellationToken ct);
    Task<bool> HasRecordedUnitUseAsync(Guid id, CancellationToken ct);
    Task<bool> HasOpeningHistoryAsync(Guid id, CancellationToken ct);
    Task<bool> HasJobRequirementHistoryAsync(Guid id, CancellationToken ct);
    Task<bool> HasActiveApprovedJobDemandAsync(Guid id, CancellationToken ct);
    Task<bool> HasOutstandingReservationsAsync(Guid id, CancellationToken ct);
    Task<bool> HasUnresolvedOpeningAsync(Guid id, CancellationToken ct);
    Task<bool> HasPendingAdjustmentAsync(Guid id, CancellationToken ct);
    Task<bool> HasPendingStockControlAsync(Guid id, CancellationToken ct);
    Task<bool> HasUnreviewedDependentsAsync(CancellationToken ct);
}
