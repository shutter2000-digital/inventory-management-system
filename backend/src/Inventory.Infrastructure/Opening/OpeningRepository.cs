using System.Data;
using Inventory.Application.Opening;
using Inventory.Domain.Opening;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Opening;

internal sealed class OpeningRepository(InventoryDbContext db) : IOpeningStore
{
    public async Task<OpeningBatchPage> ListAsync(int offset, int size, OpeningStatus? status, bool descending, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var rows = db.OpeningBatches.AsNoTracking();
        if (status is OpeningStatus filter) rows = rows.Where(batch => batch.Status == filter);
        var count = await rows.CountAsync(ct);
        var sorted = descending ? rows.OrderByDescending(batch => batch.PreparedAt).ThenByDescending(batch => batch.Id)
            : rows.OrderBy(batch => batch.PreparedAt).ThenBy(batch => batch.Id);
        var page = await sorted.Skip(offset).Take(size).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new OpeningBatchPage(page.Select(OpeningBatchSummary.From).ToArray(), count);
    }

    public async Task<OpeningBatchView?> FindAsync(Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var batch = await db.OpeningBatches.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct);
        if (batch is null) return null;

        var lines = await (
            from line in db.OpeningLines.AsNoTracking()
            where line.BatchId == id
            join establishment in db.OpeningEstablishments on line.Id equals establishment.OpeningLineId into establishments
            from evidence in establishments.DefaultIfEmpty()
            orderby line.LineNumber
            select new OpeningLineView(line.Id, line.LineNumber, line.MaterialId, line.BaseUnitId, line.Quantity,
                line.SourceRowReference, evidence == null ? null : evidence.OpeningMovementId)
        ).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new OpeningBatchView(OpeningBatchSummary.From(batch), lines);
    }

    public async Task<OpeningLockSet[]?> DiscoverAsync(Guid id, CancellationToken ct)
    {
        if (!await db.OpeningBatches.AnyAsync(item => item.Id == id, ct)) return null;
        return await db.OpeningLines.Where(line => line.BatchId == id)
            .Select(line => new OpeningLockSet(line.MaterialId, line.BaseUnitId)).ToArrayAsync(ct);
    }

    public async Task<IReadOnlySet<Guid>> LockActiveUnitsAsync(Guid[] unitIds, CancellationToken ct)
    {
        var units = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM ims.units_of_measure
            WHERE id = ANY({unitIds}) AND is_active ORDER BY id FOR NO KEY UPDATE
            """).ToArrayAsync(ct);
        return units.ToHashSet();
    }

    public async Task<LockedOpeningBatch?> LockBatchAsync(Guid id, CancellationToken ct)
    {
        var batch = await db.OpeningBatches.FromSqlInterpolated($"""
            SELECT * FROM ims.opening_batches WHERE id = {id} FOR NO KEY UPDATE
            """).SingleOrDefaultAsync(ct);
        if (batch is null) return null;

        var lines = await db.OpeningLines.FromSqlInterpolated($"""
            SELECT * FROM ims.opening_lines WHERE batch_id = {id} ORDER BY id FOR NO KEY UPDATE
            """).AsNoTracking().ToArrayAsync(ct);
        return new LockedOpeningBatch(batch, lines.OrderBy(line => line.LineNumber).ToArray());
    }

    public async Task<IReadOnlyList<OpeningBalanceLabels>> BalanceLabelsAsync(Guid[] materialIds, CancellationToken ct) =>
        await (
            from material in db.Materials.AsNoTracking()
            where materialIds.Contains(material.Id)
            join category in db.MaterialCategories on material.CategoryId equals category.Id
            join unit in db.UnitsOfMeasure on material.BaseUnitId equals unit.Id
            select new OpeningBalanceLabels(material.Id, material.Code, material.Name, category.Name, unit.Symbol,
                material.AllowedDecimalPlaces, material.IsActive, material.LowStockThreshold)
        ).ToArrayAsync(ct);

    public void Add(OpeningBatch batch) => db.OpeningBatches.Add(batch);
    public void AddLines(IReadOnlyList<OpeningLine> lines) => db.OpeningLines.AddRange(lines);

    public async Task RemoveDraftLinesAsync(Guid batchId, CancellationToken ct) =>
        await db.OpeningLines.Where(line => line.BatchId == batchId).ExecuteDeleteAsync(ct);
}
