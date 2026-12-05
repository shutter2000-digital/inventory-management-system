using System.Data;
using System.Globalization;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

internal sealed class PostgreSqlStockReader(InventoryDbContext db, TimeProvider clock) : IStockReader
{
    public async Task<IReadOnlyDictionary<Guid, short>> PrecisionsAsync(Guid[] materialIds, CancellationToken ct) =>
        await db.Materials.AsNoTracking().Where(material => materialIds.Contains(material.Id))
            .ToDictionaryAsync(material => material.Id, material => material.AllowedDecimalPlaces, ct);

    public async Task<StockPage<StockBalanceView>> BalancesAsync(StockBalanceQuery query, CancellationToken ct)
    {
        var rows = BalanceRows;
        if (query.CategoryId is Guid category) rows = rows.Where(row => row.CategoryId == category);
        if (query.Active is bool active) rows = rows.Where(row => row.Active == active);
        if (query.OpeningEstablished is bool established) rows = rows.Where(row => row.Established == established);
        if (query.Search is { Length: > 0 } search)
        {
            var pattern = SearchPattern(search);
            rows = rows.Where(row => EF.Functions.ILike(row.Code, pattern, "\\") ||
                EF.Functions.ILike(row.Name, pattern, "\\"));
        }
        rows = query.LowStock switch
        {
            LowStockStatus.Uninitialized => rows.Where(row => !row.Established),
            LowStockStatus.Unconfigured => rows.Where(row => row.Established && row.Threshold == null),
            LowStockStatus.Low => rows.Where(row => row.Established && row.Active && row.Threshold != null &&
                row.OnHand - row.Reserved <= row.Threshold),
            LowStockStatus.Normal => rows.Where(row => row.Established && row.Threshold != null &&
                (!row.Active || row.OnHand - row.Reserved > row.Threshold)),
            _ => rows
        };

        var sort = query.Sort switch
        {
            "available" => query.Descending ? rows.OrderByDescending(row => row.OnHand - row.Reserved)
                : rows.OrderBy(row => row.OnHand - row.Reserved),
            "code" => query.Descending ? rows.OrderByDescending(row => row.CodeKey) : rows.OrderBy(row => row.CodeKey),
            _ => query.Descending ? rows.OrderByDescending(row => EF.Functions.Collate(row.Name, "C"))
                : rows.OrderBy(row => EF.Functions.Collate(row.Name, "C"))
        };

        var page = await PageAsync(sort.ThenBy(row => row.MaterialId), query.Offset, query.Limit, ct);
        var asOf = clock.GetUtcNow();
        return new StockPage<StockBalanceView>(page.Items.Select(row => BalanceView(row, asOf)).ToArray(), page.TotalCount);
    }

    public async Task<StockBalanceView?> BalanceAsync(Guid materialId, CancellationToken ct)
    {
        var row = await BalanceRows.SingleOrDefaultAsync(row => row.MaterialId == materialId, ct);
        return row is null ? null : BalanceView(row, clock.GetUtcNow());
    }

    public async Task<OperationalStockLookup?> LookupAsync(string codeKey, CancellationToken ct)
    {
        var lookup = await (
            from material in db.Materials.AsNoTracking()
            where material.IsActive && material.CodeKey == codeKey
            join unit in db.UnitsOfMeasure on material.BaseUnitId equals unit.Id
            join position in db.StockPositions on material.Id equals position.MaterialId
            let established = position.OpeningEstablished && db.OpeningEstablishments.Any(row => row.MaterialId == material.Id)
            select new
            {
                material.Code, material.Name, unit.Symbol,
                Available = established ? position.OnHand - position.Reserved : (decimal?)null
            }
        ).SingleOrDefaultAsync(ct);
        return lookup is null ? null : new OperationalStockLookup(lookup.Code, lookup.Name, lookup.Symbol,
            lookup.Available?.ToString(CultureInfo.InvariantCulture));
    }

    public async Task<StockPage<StockMovementView>> MovementsAsync(StockMovementQuery query, bool supplierScope, CancellationToken ct)
    {
        var rows = MovementRows;
        if (query.MaterialId is Guid material) rows = rows.Where(row => row.Line.MaterialId == material);
        if (query.SupplierId is Guid supplier) rows = supplierScope
            ? rows.Where(row => row.Posting.SupplierId == supplier) : rows.Where(_ => false);
        if (query.Kind is { } kind) rows = rows.Where(row => row.Line.Kind == kind);
        if (query.From is DateOnly from) rows = rows.Where(row => row.Posting.EffectiveDate >= from);
        if (query.To is DateOnly to) rows = rows.Where(row => row.Posting.EffectiveDate <= to);
        if (query.Search is { Length: > 0 } search)
        {
            var pattern = SearchPattern(search);
            rows = supplierScope ? rows.Where(row => row.Posting.DeliveryReference != null &&
                EF.Functions.ILike(row.Posting.DeliveryReference, pattern, "\\")) : rows.Where(_ => false);
        }

        var sorted = query.Descending
            ? rows.OrderByDescending(row => row.Posting.EffectiveDate).ThenByDescending(row => row.Posting.RecordedAt)
                .ThenByDescending(row => row.Posting.Id)
            : rows.OrderBy(row => row.Posting.EffectiveDate).ThenBy(row => row.Posting.RecordedAt).ThenBy(row => row.Posting.Id);
        return await PageAsync(MovementViews(sorted.ThenBy(row => row.Line.LineNumber), supplierScope), query.Offset, query.Limit, ct);
    }

    public Task<StockMovementView?> MovementAsync(Guid id, bool supplierScope, CancellationToken ct) =>
        MovementViews(MovementRows.Where(row => row.Line.Id == id), supplierScope).SingleOrDefaultAsync(ct);

    public async Task<StockPostingView?> PostingAsync(Guid id, bool supplierScope, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var header = await (
            from posting in db.StockPostings.AsNoTracking()
            where posting.Id == id
            join actor in db.Users on posting.ActorId equals actor.Id
            select new
            {
                posting.Id, posting.Kind, posting.EffectiveDate, posting.RecordedAt,
                Actor = new StockActor(actor.Id, actor.DisplayName),
                Source = new StockHistorySource(supplierScope ? posting.SupplierId : null,
                    supplierScope ? posting.DeliveryReference : null,
                    supplierScope || posting.Kind != "receipt" ? posting.Reason : null, posting.OpeningBatchId)
            }
        ).SingleOrDefaultAsync(ct);
        if (header is null) return null;

        var lines = await MovementViews(MovementRows.Where(row => row.Posting.Id == id).OrderBy(row => row.Line.LineNumber),
            supplierScope).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new StockPostingView(header.Id, header.Kind, header.EffectiveDate, header.RecordedAt, header.Actor, header.Source, lines);
    }

    private async Task<StockPage<T>> PageAsync<T>(IQueryable<T> rows, int offset, int size, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var count = await rows.CountAsync(ct);
        var page = await rows.Skip(offset).Take(size).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new StockPage<T>(page, count);
    }

    private IQueryable<BalanceRow> BalanceRows =>
        from material in db.Materials.AsNoTracking()
        join stock in db.StockPositions on material.Id equals stock.MaterialId
        join category in db.MaterialCategories on material.CategoryId equals category.Id
        join unit in db.UnitsOfMeasure on material.BaseUnitId equals unit.Id
        select new BalanceRow
        {
            MaterialId = material.Id,
            Code = material.Code,
            CodeKey = material.CodeKey,
            Name = material.Name,
            CategoryId = category.Id,
            CategoryName = category.Name,
            Unit = unit.Symbol,
            Precision = material.AllowedDecimalPlaces,
            Active = material.IsActive,
            Threshold = material.LowStockThreshold,
            OnHand = stock.OnHand,
            Reserved = stock.Reserved,
            PhysicalVersion = stock.PhysicalVersion,
            Version = stock.Version,
            Established = stock.OpeningEstablished && db.OpeningEstablishments.Any(row => row.MaterialId == material.Id)
        };

    private static StockBalanceView BalanceView(BalanceRow row, DateTimeOffset asOf) =>
        new(
            new StockBalanceLabels(row.MaterialId, row.Code, row.Name, row.CategoryName, row.Unit, row.Precision, row.Active, row.Threshold),
            new StockState(row.OnHand, row.Reserved, row.PhysicalVersion, row.Version, row.Established), asOf);

    private IQueryable<MovementRow> MovementRows =>
        from line in db.StockMovements.AsNoTracking()
        join posting in db.StockPostings on line.PostingId equals posting.Id
        join material in db.Materials on line.MaterialId equals material.Id
        join unit in db.UnitsOfMeasure on line.BaseUnitId equals unit.Id
        join actor in db.Users on posting.ActorId equals actor.Id
        select new MovementRow
        {
            Line = line, Posting = posting, MaterialCode = material.Code, MaterialName = material.Name,
            Unit = unit.Symbol, ActorName = actor.DisplayName
        };

    private static IQueryable<StockMovementView> MovementViews(IQueryable<MovementRow> rows, bool supplierScope) =>
        rows.Select(row => new StockMovementView(row.Line.Id, row.Posting.Id, row.Line.LineNumber, row.Line.MaterialId,
            row.MaterialCode, row.MaterialName, row.Line.BaseUnitId, row.Unit, row.Line.Kind, row.Line.QuantityDelta,
            row.Line.PositionPhysicalVersion, row.Posting.EffectiveDate, row.Posting.RecordedAt,
            new StockActor(row.Posting.ActorId, row.ActorName),
            new StockHistorySource(supplierScope ? row.Posting.SupplierId : null,
                supplierScope ? row.Posting.DeliveryReference : null,
                supplierScope || row.Posting.Kind != "receipt" ? row.Line.NonJobPurpose ?? row.Posting.Reason : null,
                row.Posting.OpeningBatchId), row.Line.OpeningLineId));

    private static string SearchPattern(string text) =>
        "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    private sealed class MovementRow
    {
        public required StockMovement Line { get; init; }
        public required StockPosting Posting { get; init; }
        public required string MaterialCode { get; init; }
        public required string MaterialName { get; init; }
        public required string Unit { get; init; }
        public required string ActorName { get; init; }
    }

    private sealed class BalanceRow
    {
        public Guid MaterialId { get; init; }
        public required string Code { get; init; }
        public required string CodeKey { get; init; }
        public required string Name { get; init; }
        public Guid CategoryId { get; init; }
        public required string CategoryName { get; init; }
        public required string Unit { get; init; }
        public short Precision { get; init; }
        public bool Active { get; init; }
        public decimal? Threshold { get; init; }
        public decimal OnHand { get; init; }
        public decimal Reserved { get; init; }
        public long PhysicalVersion { get; init; }
        public long Version { get; init; }
        public bool Established { get; init; }
    }
}
