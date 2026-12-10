using System.Data;
using System.Linq.Expressions;
using Inventory.Application.Authorization;
using Inventory.Application.Catalogue;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Domain.Opening;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Catalogue;

internal sealed class CatalogueRepository(InventoryDbContext db, PostgreSqlStockLocks locks) :
    ICatalogueReader, ICatalogueWriter, ISupplierCatalogue
{
    private IQueryable<MaterialRow> MaterialRows =>
        from material in db.Materials.AsNoTracking()
        join stock in db.StockPositions on material.Id equals stock.MaterialId
        join unit in db.UnitsOfMeasure on material.BaseUnitId equals unit.Id
        select new MaterialRow { Material = material, Stock = stock, Unit = unit };

    private static readonly Expression<Func<MaterialRow, MaterialView>> MaterialViewProjection =
        row => new MaterialView(row.Material.Id, row.Material.Code, row.Material.Name, row.Material.CategoryId, row.Unit.Id,
            new UnitSummary(row.Unit.Id, row.Unit.Symbol, row.Unit.Name, row.Unit.MaxDecimalPlaces),
            row.Material.AllowedDecimalPlaces, row.Material.LowStockThreshold, row.Material.Notes, row.Material.IsActive,
            row.Material.Version, row.Stock.OpeningEstablished, row.Material.CreatedAt, row.Material.UpdatedAt);

    private static readonly Expression<Func<MaterialRow, OperationalMaterialLookup>> LookupProjection =
        row => new OperationalMaterialLookup(row.Material.Code, row.Material.Name, row.Unit.Symbol);

    private static readonly Expression<Func<MaterialCategory, CategoryView>> CategoryProjection =
        row => new CategoryView(row.Id, row.Code, row.Name, row.IsActive, row.Version, row.CreatedAt, row.UpdatedAt);

    private static readonly Expression<Func<UnitOfMeasure, UnitView>> UnitProjection =
        row => new UnitView(row.Id, row.Code, row.Name, row.Symbol, row.MaxDecimalPlaces, row.IsActive, row.Version, row.CreatedAt, row.UpdatedAt);

    private static readonly Expression<Func<Supplier, SupplierView>> SupplierDetailsProjection =
        row => new SupplierView(row.Id, row.Code, row.Name, row.ContactName, row.Phone, row.Email, row.Notes,
            row.IsActive, row.Version, row.CreatedAt, row.UpdatedAt);

    private static readonly Expression<Func<Supplier, SupplierView>> SupplierSummaryProjection =
        row => new SupplierView(row.Id, row.Code, row.Name, null, null, null, null,
            row.IsActive, row.Version, row.CreatedAt, row.UpdatedAt);

    public Task<CataloguePage<SupplierView>> SuppliersAsync(CatalogueQuery query, bool includeDetails, CancellationToken ct) =>
        PageAsync(FilterEntries(db.Suppliers.AsNoTracking(), query)
            .Select(includeDetails ? SupplierDetailsProjection : SupplierSummaryProjection), query, ct);

    public Task<SupplierView?> SupplierAsync(Guid id, bool includeDetails, CancellationToken ct) =>
        db.Suppliers.AsNoTracking().Where(row => row.Id == id)
            .Select(includeDetails ? SupplierDetailsProjection : SupplierSummaryProjection).SingleOrDefaultAsync(ct);

    public Task<CataloguePage<MaterialView>> MaterialsAsync(CatalogueQuery query, CancellationToken ct) =>
        PageAsync(FilterMaterials(MaterialRows, query).Select(MaterialViewProjection), query, ct);

    public Task<MaterialView?> MaterialAsync(Guid id, CancellationToken ct) =>
        MaterialRows.Where(row => row.Material.Id == id).Select(MaterialViewProjection).SingleOrDefaultAsync(ct);

    public Task<CataloguePage<OperationalMaterialLookup>> LookupMaterialsAsync(CatalogueQuery query, CancellationToken ct) =>
        PageAsync(FilterMaterials(MaterialRows.Where(row => row.Material.IsActive), query with
            { Active = null, CategoryId = null, OpeningEstablished = null }).Select(LookupProjection), query, ct);

    public Task<OperationalMaterialLookup?> LookupMaterialAsync(string codeKey, CancellationToken ct) =>
        MaterialRows.Where(row => row.Material.IsActive && row.Material.CodeKey == codeKey)
            .Select(LookupProjection).SingleOrDefaultAsync(ct);

    public Task<CataloguePage<CategoryView>> CategoriesAsync(CatalogueQuery query, CancellationToken ct) =>
        PageAsync(FilterEntries(db.MaterialCategories.AsNoTracking(), query).Select(CategoryProjection), query, ct);

    public Task<CategoryView?> CategoryAsync(Guid id, CancellationToken ct) =>
        db.MaterialCategories.AsNoTracking().Where(row => row.Id == id).Select(CategoryProjection).SingleOrDefaultAsync(ct);

    public Task<CataloguePage<UnitView>> UnitsAsync(CatalogueQuery query, CancellationToken ct) =>
        PageAsync(FilterEntries(db.UnitsOfMeasure.AsNoTracking(), query).Select(UnitProjection), query, ct);

    public Task<UnitView?> UnitAsync(Guid id, CancellationToken ct) =>
        db.UnitsOfMeasure.AsNoTracking().Where(row => row.Id == id).Select(UnitProjection).SingleOrDefaultAsync(ct);

    public Task<CataloguePage<CategoryOption>> CategoryOptionsAsync(CatalogueQuery query, CancellationToken ct)
    {
        var options = db.MaterialCategories.AsNoTracking()
            .Where(row => row.IsActive && db.Materials.Any(material => material.IsActive && material.CategoryId == row.Id));
        return PageAsync(FilterEntries(options, query with { Active = null })
            .Select(row => new CategoryOption(row.Code, row.Name)), query, ct);
    }

    public Task<CataloguePage<UnitOption>> UnitOptionsAsync(CatalogueQuery query, CancellationToken ct)
    {
        var options = db.UnitsOfMeasure.AsNoTracking()
            .Where(row => row.IsActive && db.Materials.Any(material => material.IsActive && material.BaseUnitId == row.Id));
        // Search and sort only fields disclosed by the operational projection.
        if (query.Search is { Length: > 0 })
        {
            var pattern = SearchPattern(query.Search);
            options = options.Where(row => EF.Functions.ILike(row.Name, pattern, "\\") || EF.Functions.ILike(row.Symbol, pattern, "\\"));
        }
        return PageAsync(Order(options, row => EF.Functions.Collate(row.Name, "C"), query.Descending)
            .ThenBy(row => row.Id).Select(row => new UnitOption(row.Symbol, row.Name)), query, ct);
    }

    private async Task<CataloguePage<T>> PageAsync<T>(IQueryable<T> rows, CatalogueQuery query, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var count = await rows.CountAsync(ct);
        var items = await rows.Skip(query.Offset).Take(query.Limit).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new CataloguePage<T>(items, count);
    }

    private static IQueryable<MaterialRow> FilterMaterials(IQueryable<MaterialRow> rows, CatalogueQuery query)
    {
        if (query.Active is bool active) rows = rows.Where(row => row.Material.IsActive == active);
        if (query.CategoryId is Guid category) rows = rows.Where(row => row.Material.CategoryId == category);
        if (query.OpeningEstablished is bool established) rows = rows.Where(row => row.Stock.OpeningEstablished == established);
        if (query.Search is { Length: > 0 })
        {
            var pattern = SearchPattern(query.Search);
            rows = rows.Where(row => EF.Functions.ILike(row.Material.Code, pattern, "\\")
                || EF.Functions.ILike(row.Material.Name, pattern, "\\"));
        }

        return Order(rows, query.Sort == "code" ? row => row.Material.CodeKey
                : row => EF.Functions.Collate(row.Material.Name, "C"), query.Descending)
            .ThenBy(row => row.Material.Id);
    }

    private static IQueryable<T> FilterEntries<T>(IQueryable<T> rows, CatalogueQuery query) where T : CatalogueEntry
    {
        if (query.Active is bool active) rows = rows.Where(row => row.IsActive == active);
        if (query.Search is { Length: > 0 })
        {
            var pattern = SearchPattern(query.Search);
            rows = rows.Where(row => EF.Functions.ILike(row.Code, pattern, "\\") || EF.Functions.ILike(row.Name, pattern, "\\"));
        }

        return Order(rows, query.Sort == "code" ? row => row.CodeKey : row => EF.Functions.Collate(row.Name, "C"),
            query.Descending).ThenBy(row => row.Id);
    }

    private static IOrderedQueryable<T> Order<T>(IQueryable<T> rows, Expression<Func<T, string>> selector, bool descending) =>
        descending ? rows.OrderByDescending(selector) : rows.OrderBy(selector);

    private static string SearchPattern(string value) =>
        "%" + value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public void Add(Material material, StockPosition position)
    {
        db.Materials.Add(material);
        db.StockPositions.Add(position);
    }

    public void Add(MaterialCategory category) => db.MaterialCategories.Add(category);
    public void Add(UnitOfMeasure unit) => db.UnitsOfMeasure.Add(unit);
    public void Add(Supplier supplier) => db.Suppliers.Add(supplier);

    public async Task<StockPosition?> LockPositionAsync(Guid materialId, CancellationToken ct) =>
        (await locks.PositionsAsync([materialId], ct)).SingleOrDefault();

    public async Task<Material?> LockMaterialAsync(Guid id, CancellationToken ct) =>
        (await locks.MaterialsAsync([id], ct)).SingleOrDefault();

    public Task<MaterialCategory?> LockCategoryAsync(Guid id, CancellationToken ct) =>
        db.MaterialCategories.FromSqlInterpolated($"""
            SELECT * FROM ims.material_categories WHERE id = {id} FOR NO KEY UPDATE
            """).SingleOrDefaultAsync(ct);

    public Task<UnitOfMeasure?> LockUnitAsync(Guid id, CancellationToken ct) =>
        db.UnitsOfMeasure.FromSqlInterpolated($"""
            SELECT * FROM ims.units_of_measure WHERE id = {id} FOR NO KEY UPDATE
            """).SingleOrDefaultAsync(ct);

    public Task<Supplier?> LockSupplierAsync(Guid id, CancellationToken ct) =>
        db.Suppliers.FromSqlInterpolated($"""
            SELECT * FROM ims.suppliers WHERE id = {id} FOR NO KEY UPDATE
            """).SingleOrDefaultAsync(ct);

    public Task<bool> HasActiveCategoryReferencesAsync(Guid id, CancellationToken ct) =>
        db.Materials.AnyAsync(row => row.CategoryId == id && row.IsActive, ct);

    public Task<bool> HasActiveUnitReferencesAsync(Guid id, CancellationToken ct) =>
        db.Materials.AnyAsync(row => row.BaseUnitId == id && row.IsActive, ct);

    public Task<bool> HasUnitPrecisionConflictAsync(Guid id, short precision, CancellationToken ct) =>
        db.Materials.AnyAsync(row => row.BaseUnitId == id && row.AllowedDecimalPlaces > precision, ct);

    public async Task<bool> HasRecordedUnitUseAsync(Guid id, CancellationToken ct) =>
        await db.OpeningLines.AnyAsync(line => line.BaseUnitId == id, ct) ||
        await db.JobRequirements.AnyAsync(requirement => requirement.BaseUnitId == id, ct) ||
        await MaterialRows.AnyAsync(row => row.Unit.Id == id && (row.Stock.OpeningEstablished ||
            row.Stock.OnHand != 0 || row.Stock.Reserved != 0 || row.Stock.PhysicalVersion != 0 || row.Stock.Version != 0), ct);

    public Task<bool> HasOpeningHistoryAsync(Guid id, CancellationToken ct) =>
        db.OpeningLines.AnyAsync(line => line.MaterialId == id, ct);

    public Task<bool> HasJobRequirementHistoryAsync(Guid id, CancellationToken ct) =>
        db.JobRequirements.AnyAsync(row => row.MaterialId == id, ct);

    public Task<bool> HasActiveApprovedJobDemandAsync(Guid id, CancellationToken ct) =>
        (from requirement in db.JobRequirements
         join job in db.Jobs on requirement.JobId equals job.Id
         join line in db.JobRequirementRevisionLines on requirement.Id equals line.RequirementId
         where requirement.MaterialId == id && job.Status == JobStatus.Active && line.Revision == job.CurrentApprovedRevision
         select line.RequirementId).AnyAsync(ct);

    public Task<bool> HasOutstandingReservationsAsync(Guid id, CancellationToken ct) =>
        db.Reservations.AnyAsync(row => row.MaterialId == id && row.RemainingQuantity > 0, ct);

    public Task<bool> HasUnresolvedOpeningAsync(Guid id, CancellationToken ct) =>
        (from line in db.OpeningLines
         join batch in db.OpeningBatches on line.BatchId equals batch.Id
         where line.MaterialId == id && (batch.Status == OpeningStatus.Draft || batch.Status == OpeningStatus.Pending)
         select line.Id).AnyAsync(ct);

    public Task<bool> HasPendingAdjustmentAsync(Guid id, CancellationToken ct) =>
        (from request in db.AdjustmentRequests
         join count in db.StockCounts on request.CountId equals count.Id
         where count.MaterialId == id && request.Status == AdjustmentRequest.Pending
         select request.Id).AnyAsync(ct);

    public Task<bool> HasUnreviewedDependentsAsync(CancellationToken ct) =>
        db.Database.SqlQueryRaw<bool>("""
            SELECT (to_regclass('ims.correction_requests') IS NOT NULL OR to_regclass('ims.correction_lines') IS NOT NULL) AS "Value"
            """).SingleAsync(ct);

    public Task<bool> HasPendingStockControlAsync(Guid id, CancellationToken ct) =>
        db.Set<StockControlRequest>().AnyAsync(row => row.MaterialId == id && row.Status == StockControlRequest.Pending, ct);

    private sealed class MaterialRow
    {
        public required Material Material { get; init; }
        public required StockPosition Stock { get; init; }
        public required UnitOfMeasure Unit { get; init; }
    }
}
