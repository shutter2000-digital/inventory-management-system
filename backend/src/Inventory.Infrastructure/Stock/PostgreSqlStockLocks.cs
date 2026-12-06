using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

internal sealed class PostgreSqlStockLocks(InventoryDbContext db)
{
    public Task<Job[]> JobsAsync(Guid[] ids, CancellationToken ct)
    {
        RequireTransaction();
        if (db.ChangeTracker.Entries<Job>().Any(entry => ids.Contains(entry.Entity.Id)))
        {
            throw new InvalidOperationException("Read the current job for the first time under its transaction lock.");
        }
        return db.Jobs.FromSqlInterpolated($"""
            SELECT * FROM ims.jobs WHERE id = ANY({ids}) ORDER BY id
            FOR NO KEY UPDATE
            """).ToArrayAsync(ct);
    }

    public Task<StockPosition[]> PositionsAsync(Guid[] ids, CancellationToken ct)
    {
        RequireTransaction();
        if (db.ChangeTracker.Entries<StockPosition>().Any(entry => ids.Contains(entry.Entity.MaterialId)))
        {
            throw new InvalidOperationException("Read the current stock position for the first time under its transaction lock.");
        }
        return db.StockPositions.FromSqlInterpolated($"""
            SELECT * FROM ims.stock_positions
            WHERE material_id = ANY({ids}) ORDER BY material_id
            FOR NO KEY UPDATE
            """).ToArrayAsync(ct);
    }

    public Task<Material[]> MaterialsAsync(Guid[] ids, CancellationToken ct)
    {
        RequireTransaction();
        if (db.ChangeTracker.Entries<Material>().Any(entry => ids.Contains(entry.Entity.Id)))
        {
            throw new InvalidOperationException("Read the current material for the first time under its transaction lock.");
        }
        return db.Materials.FromSqlInterpolated($"""
            SELECT * FROM ims.materials
            WHERE id = ANY({ids}) ORDER BY id
            FOR NO KEY UPDATE
            """).ToArrayAsync(ct);
    }

    public Task<MaterialCategory[]> CategoriesAsync(Guid[] ids, CancellationToken ct)
    {
        RequireTransaction();
        return db.MaterialCategories.FromSqlInterpolated($"""
            SELECT * FROM ims.material_categories
            WHERE id = ANY({ids}) ORDER BY id FOR NO KEY UPDATE
            """).AsNoTracking().ToArrayAsync(ct);
    }

    public Task<UnitOfMeasure[]> UnitsAsync(Guid[] ids, CancellationToken ct)
    {
        RequireTransaction();
        return db.UnitsOfMeasure.FromSqlInterpolated($"""
            SELECT * FROM ims.units_of_measure
            WHERE id = ANY({ids}) ORDER BY id FOR NO KEY UPDATE
            """).AsNoTracking().ToArrayAsync(ct);
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Stock locks require the active business transaction.");
        }
    }
}
