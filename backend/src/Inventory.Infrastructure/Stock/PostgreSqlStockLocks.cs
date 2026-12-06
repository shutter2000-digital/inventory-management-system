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

    public Task<JobRequirement[]> JobRequirementsAsync(Guid[] jobIds, CancellationToken ct)
    {
        RequireTransaction();
        var lockedJobs = db.ChangeTracker.Entries<Job>().Select(entry => entry.Entity.Id).ToHashSet();
        if (jobIds.Any(id => !lockedJobs.Contains(id)))
        {
            throw new InvalidOperationException("Lock parent job rows before reading immutable job requirements.");
        }
        // Rows in ims.job_requirements are trigger-immutable and ims_runtime intentionally has SELECT, INSERT only
        // (PostgreSQL requires UPDATE privilege for explicit FOR KEY SHARE). Serialization comes from the locked job roots.
        return db.JobRequirements.FromSqlInterpolated($"""
            SELECT * FROM ims.job_requirements
            WHERE job_id = ANY({jobIds}) ORDER BY id
            """).AsNoTracking().ToArrayAsync(ct);
    }

    public Task<Reservation[]> JobReservationsAsync(Guid[] jobIds, CancellationToken ct)
    {
        RequireTransaction();
        if (db.ChangeTracker.Entries<Reservation>().Any(entry => jobIds.Contains(entry.Entity.JobId)))
        {
            throw new InvalidOperationException("Read the current reservations for the first time under their transaction locks.");
        }
        return db.Reservations.FromSqlInterpolated($"""
            SELECT * FROM ims.reservations
            WHERE job_id = ANY({jobIds}) ORDER BY id FOR NO KEY UPDATE
            """).ToArrayAsync(ct);
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Stock locks require the active business transaction.");
        }
    }
}
