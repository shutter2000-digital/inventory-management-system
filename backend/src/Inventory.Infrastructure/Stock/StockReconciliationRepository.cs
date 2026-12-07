using System.Data;
using Inventory.Application.Stock;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

internal sealed class StockReconciliationRepository(InventoryDbContext db) : IStockReconciliationStore
{
    public Task<StockCount?> FindCountAsync(Guid id, CancellationToken ct) =>
        db.StockCounts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);

    public async Task<StockPage<StockCountView>> ListCountsAsync(ReconciliationPageQuery query, CancellationToken ct)
    {
        var rows = db.StockCounts.AsNoTracking();
        if (query.MaterialId is Guid materialId) rows = rows.Where(row => row.MaterialId == materialId);
        if (query.From is { } from) rows = rows.Where(row => row.RecordedAt >= from);
        if (query.Until is { } until) rows = rows.Where(row => row.RecordedAt < until);
        var ordered = query.Descending
            ? rows.OrderByDescending(row => row.RecordedAt).ThenByDescending(row => row.Id)
            : rows.OrderBy(row => row.RecordedAt).ThenBy(row => row.Id);
        var page = await PageAsync(ordered, query, ct);
        return new(page.Items.Select(StockCountView.From).ToArray(), page.TotalCount);
    }

    public async Task<AdjustmentView?> ReadAdjustmentAsync(Guid id, CancellationToken ct)
    {
        var row = await AdjustmentRows.SingleOrDefaultAsync(row => row.Request.Id == id, ct);
        return row is null ? null : AdjustmentView.From(row.Request, row.Count, row.PostingId);
    }

    public async Task<StockPage<AdjustmentView>> ListAdjustmentsAsync(ReconciliationPageQuery query, CancellationToken ct)
    {
        var rows = AdjustmentRows;
        if (query.MaterialId is Guid materialId) rows = rows.Where(row => row.Count.MaterialId == materialId);
        if (query.Status is { } status) rows = rows.Where(row => row.Request.Status == status);
        if (query.From is { } from) rows = rows.Where(row => row.Request.RequestedAt >= from);
        if (query.Until is { } until) rows = rows.Where(row => row.Request.RequestedAt < until);
        var ordered = query.Descending
            ? rows.OrderByDescending(row => row.Request.RequestedAt).ThenByDescending(row => row.Request.Id)
            : rows.OrderBy(row => row.Request.RequestedAt).ThenBy(row => row.Request.Id);
        var page = await PageAsync(ordered, query, ct);
        return new(page.Items.Select(row => AdjustmentView.From(row.Request, row.Count, row.PostingId)).ToArray(), page.TotalCount);
    }

    public Task<StockCount?> FindAdjustmentCountAsync(Guid adjustmentId, CancellationToken ct) =>
        (from request in db.AdjustmentRequests.AsNoTracking()
         join count in db.StockCounts.AsNoTracking() on request.CountId equals count.Id
         where request.Id == adjustmentId
         select count).SingleOrDefaultAsync(ct);

    public async Task<AdjustmentRequest?> LockAdjustmentAsync(Guid id, CancellationToken ct)
    {
        var rows = await db.AdjustmentRequests.FromSqlInterpolated($"""
            SELECT * FROM ims.adjustment_requests WHERE id = {id} FOR NO KEY UPDATE
            """).ToArrayAsync(ct);
        return rows.SingleOrDefault();
    }

    public Task<bool> HasOpenOrPostedRequestAsync(Guid countId, CancellationToken ct) =>
        db.AdjustmentRequests.AnyAsync(row => row.CountId == countId &&
            (row.Status == AdjustmentRequest.Pending || row.Status == AdjustmentRequest.Posted), ct);

    public Task<bool> HasVerifiedOpeningAsync(Guid materialId, CancellationToken ct) =>
        db.OpeningEstablishments.AnyAsync(row => row.MaterialId == materialId, ct);

    public void AddCount(StockCount count) => db.StockCounts.Add(count);
    public void AddAdjustment(AdjustmentRequest request) => db.AdjustmentRequests.Add(request);

    private IQueryable<AdjustmentRow> AdjustmentRows =>
        from request in db.AdjustmentRequests.AsNoTracking()
        join count in db.StockCounts.AsNoTracking() on request.CountId equals count.Id
        join posting in db.StockPostings.AsNoTracking() on (Guid?)request.Id equals posting.AdjustmentRequestId into postings
        from posting in postings.DefaultIfEmpty()
        select new AdjustmentRow { Request = request, Count = count, PostingId = posting == null ? null : posting.Id };

    private async Task<StockPage<T>> PageAsync<T>(IQueryable<T> rows, ReconciliationPageQuery query, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await rows.CountAsync(ct);
        var items = await rows.Skip(query.Offset).Take(query.Limit).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new(items, total);
    }

    private sealed class AdjustmentRow
    {
        public required AdjustmentRequest Request { get; init; }
        public required StockCount Count { get; init; }
        public Guid? PostingId { get; init; }
    }
}
