using System.Data;
using System.Globalization;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Domain.Jobs;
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
        var page = await PageAsync(OrderBalances(FilterBalances(query), query), query.Offset, query.Limit, ct);
        return ProjectBalances(page.Items, page.TotalCount, clock.GetUtcNow());
    }

    public async Task<CurrentStockReport> ReportBalancesAsync(StockBalanceQuery query, CancellationToken ct)
    {
        var rows = FilterBalances(query);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var asOf = clock.GetUtcNow();
        var count = await rows.CountAsync(ct);
        var page = await OrderBalances(rows, query).Skip(query.Offset).Take(query.Limit).ToArrayAsync(ct);
        var totals = await rows.Where(row => row.Established)
            .GroupBy(row => new { row.BaseUnitId, row.Unit })
            .Select(group => new
            {
                group.Key.BaseUnitId, group.Key.Unit,
                OnHand = group.Sum(row => row.OnHand), Reserved = group.Sum(row => row.Reserved)
            })
            .OrderBy(total => total.BaseUnitId).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new CurrentStockReport(ProjectBalances(page, count, asOf),
            totals.Select(total => new StockUnitTotal(total.BaseUnitId, total.Unit, total.OnHand, total.Reserved)).ToArray(), asOf);
    }

    private IQueryable<BalanceRow> FilterBalances(StockBalanceQuery query)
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
        return query.LowStock switch
        {
            LowStockStatus.Uninitialized => rows.Where(row => !row.Established),
            LowStockStatus.Unconfigured => rows.Where(row => row.Established && row.Threshold == null),
            LowStockStatus.Low => rows.Where(row => row.Established && row.Active && row.Threshold != null &&
                row.OnHand - row.Reserved <= row.Threshold),
            LowStockStatus.Normal => rows.Where(row => row.Established && row.Threshold != null &&
                (!row.Active || row.OnHand - row.Reserved > row.Threshold)),
            _ => rows
        };

    }

    private static IOrderedQueryable<BalanceRow> OrderBalances(IQueryable<BalanceRow> rows, StockBalanceQuery query)
    {
        var sort = query.Sort switch
        {
            "available" => query.Descending ? rows.OrderByDescending(row => row.OnHand - row.Reserved)
                : rows.OrderBy(row => row.OnHand - row.Reserved),
            "code" => query.Descending ? rows.OrderByDescending(row => row.CodeKey) : rows.OrderBy(row => row.CodeKey),
            _ => query.Descending ? rows.OrderByDescending(row => EF.Functions.Collate(row.Name, "C"))
                : rows.OrderBy(row => EF.Functions.Collate(row.Name, "C"))
        };

        return sort.ThenBy(row => row.MaterialId);
    }

    private static StockPage<StockBalanceView> ProjectBalances(IReadOnlyList<BalanceRow> rows, int count, DateTimeOffset asOf) =>
        new(rows.Select(row => BalanceView(row, asOf)).ToArray(), count);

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

    public async Task<StockPage<StockMovementView>> MovementsAsync(StockMovementQuery query, bool supplierScope,
        bool jobScope, CancellationToken ct)
    {
        // Page ledger keys first. Joining the full display projection before the limit
        // forces history-wide work for actor, material, job and disposition details.
        var lines = db.StockMovements.AsNoTracking();
        if (query.MaterialId is Guid material) lines = lines.Where(line => line.MaterialId == material);
        if (query.Kind is { } kind) lines = lines.Where(line => line.Kind == kind);
        if (query.JobId is Guid jobId) lines = jobScope
            ? lines.Where(line => db.JobRequirements.Any(req => req.Id == line.RequirementId && req.JobId == jobId))
            : lines.Where(_ => false);

        var rows = from line in lines
                   join posting in db.StockPostings on line.PostingId equals posting.Id
                   select new { Line = line, Posting = posting };
        if (query.SupplierId is Guid supplier) rows = supplierScope
            ? rows.Where(row => row.Posting.SupplierId == supplier) : rows.Where(_ => false);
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

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var count = await rows.CountAsync(ct);
        var ids = await sorted.ThenBy(row => row.Line.LineNumber).Skip(query.Offset).Take(query.Limit)
            .Select(row => row.Line.Id).ToArrayAsync(ct);
        StockMovementView[] views = [];
        if (ids.Length > 0)
        {
            var details = await MovementRows.Where(row => ids.Contains(row.Line.Id)).ToDictionaryAsync(row => row.Line.Id, ct);
            // An IN lookup has no ordering guarantee. Preserve posting order and ascending line numbers.
            views = await ProjectMovementsAsync(ids.Select(id => details[id]).ToArray(), supplierScope, jobScope, ct);
        }
        await transaction.CommitAsync(ct);
        return new StockPage<StockMovementView>(views, count);
    }

    public async Task<StockMovementView?> MovementAsync(Guid id, bool supplierScope, bool jobScope, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var raw = await MovementRows.Where(row => row.Line.Id == id).SingleOrDefaultAsync(ct);
        if (raw is null) return null;
        var views = await ProjectMovementsAsync([raw], supplierScope, jobScope, ct);
        await transaction.CommitAsync(ct);
        return views[0];
    }

    public async Task<StockPostingView?> PostingAsync(Guid id, bool supplierScope, bool jobScope, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var header = await (
            from posting in db.StockPostings.AsNoTracking()
            where posting.Id == id
            join actor in db.Users on posting.ActorId equals actor.Id
            select new
            {
                posting.Id, posting.Kind, posting.EffectiveDate, posting.RecordedAt,
                posting.SupplierId, posting.DeliveryReference, posting.IssueReference, posting.Reason, posting.OpeningBatchId,
                HasJobLines = db.StockMovements.Any(m => m.PostingId == posting.Id && m.RequirementId != null),
                Actor = new StockActor(actor.Id, actor.DisplayName)
            }
        ).SingleOrDefaultAsync(ct);
        if (header is null) return null;

        var rawLines = await MovementRows.Where(row => row.Posting.Id == id).OrderBy(row => row.Line.LineNumber)
            .ToArrayAsync(ct);
        var lines = await ProjectMovementsAsync(rawLines, supplierScope, jobScope, ct);
        await transaction.CommitAsync(ct);

        var disclosedIssueRef = header.Kind == "issue" && (jobScope || !header.HasJobLines) ? header.IssueReference : null;
        var source = new StockHistorySource(
            supplierScope ? header.SupplierId : null,
            header.Kind == "receipt" ? (supplierScope ? header.DeliveryReference : null) : disclosedIssueRef,
            supplierScope || header.Kind != "receipt" ? header.Reason : null,
            header.OpeningBatchId,
            disclosedIssueRef);
        return new StockPostingView(header.Id, header.Kind, header.EffectiveDate, header.RecordedAt, header.Actor, source, lines);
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
            BaseUnitId = unit.Id,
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
            new StockBalanceLabels(row.MaterialId, row.Code, row.Name, row.CategoryName, row.Unit, row.Precision, row.Active, row.Threshold,
                row.BaseUnitId),
            new StockState(row.OnHand, row.Reserved, row.PhysicalVersion, row.Version, row.Established), asOf);

    public async Task<IReadOnlyDictionary<Guid, OriginalIssueView>> OriginalIssuesAsync(Guid[] ids, bool jobScope, CancellationToken ct) =>
        await (
            from movement in db.StockMovements.AsNoTracking()
            join posting in db.StockPostings on movement.PostingId equals posting.Id
            join receipt in db.OperationReceipts on posting.OperationReceiptId equals receipt.Id
            join material in db.Materials on movement.MaterialId equals material.Id
            join unit in db.UnitsOfMeasure on movement.BaseUnitId equals unit.Id
            join requirement in db.JobRequirements on movement.RequirementId equals requirement.Id into requirements
            from requirement in requirements.DefaultIfEmpty()
            where ids.Contains(movement.Id) && movement.Kind == "issue" && movement.IssueSource != null && receipt.CommittedAt != null
                && (jobScope || movement.RequirementId == null)
            select new OriginalIssueView(movement.Id, movement.MaterialId, movement.BaseUnitId, unit.Symbol,
                material.AllowedDecimalPlaces, requirement == null ? null : requirement.JobId, movement.RequirementId,
                -movement.QuantityDelta, receipt.Action == IssueCommands.Post)
        ).ToDictionaryAsync(issue => issue.MovementId, ct);

    public async Task<IReadOnlyDictionary<Guid, IssueDispositionTotals>> DispositionTotalsAsync(Guid[] issueIds, CancellationToken ct) =>
        await db.IssueDispositions.AsNoTracking()
            .Where(row => issueIds.Contains(row.IssueMovementId))
            .GroupBy(row => row.IssueMovementId)
            .Select(group => new { IssueId = group.Key,
                Returned = group.Sum(row => row.Kind == IssueDisposition.ReusableReturn ? (decimal?)row.QuantityDelta : null) ?? 0m,
                Waste = group.Sum(row => row.Kind == IssueDisposition.PostIssueWaste ? (decimal?)row.QuantityDelta : null) ?? 0m,
                Events = group.Count() })
            .ToDictionaryAsync(row => row.IssueId, row => new IssueDispositionTotals(
                row.Returned == 0 ? 0m : row.Returned, row.Waste == 0 ? 0m : row.Waste, row.Events), ct);

    public async Task<IssueDispositionsView?> DispositionsAsync(Guid issueId, int offset, int limit, bool jobScope, CancellationToken ct)
    {
        // Capacity and the page describe the same committed snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var sources = await OriginalIssuesAsync([issueId], jobScope, ct);
        if (!sources.TryGetValue(issueId, out var issue)) return null;

        var totals = await DispositionTotalsAsync([issueId], ct);
        var capacity = (totals.GetValueOrDefault(issueId) ?? new IssueDispositionTotals()).Against(issue);
        var history = db.IssueDispositions.AsNoTracking().Where(row => row.IssueMovementId == issueId);
        var count = await history.CountAsync(ct);
        var items = await (
            from row in history
            join actor in db.Users on row.ActorId equals actor.Id
            orderby row.RecordedAt descending, row.EventNo descending, row.Id descending
            select new IssueDispositionView(row.Id, row.EventNo, row.Kind, row.QuantityDelta, row.ReturnMovementId,
                row.EffectiveDate, row.RecordedAt, new StockActor(actor.Id, actor.DisplayName),
                row.Kind == IssueDisposition.ReusableReturn ? row.Reason : null)
        ).Skip(offset).Take(limit).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new IssueDispositionsView(issue, capacity, new StockPage<IssueDispositionView>(items, count));
    }

    private IQueryable<MovementRow> MovementRows =>
        from line in db.StockMovements.AsNoTracking()
        join posting in db.StockPostings on line.PostingId equals posting.Id
        join material in db.Materials on line.MaterialId equals material.Id
        join unit in db.UnitsOfMeasure on line.BaseUnitId equals unit.Id
        join actor in db.Users on posting.ActorId equals actor.Id
        join requirement in db.JobRequirements on line.RequirementId equals requirement.Id into reqJoin
        from req in reqJoin.DefaultIfEmpty()
        join job in db.Jobs on req.JobId equals job.Id into jobJoin
        from j in jobJoin.DefaultIfEmpty()
        join disposition in db.IssueDispositions on line.Id equals disposition.ReturnMovementId into dispositionJoin
        from disposition in dispositionJoin.DefaultIfEmpty()
        select new MovementRow
        {
            Line = line,
            Posting = posting,
            MaterialCode = material.Code,
            MaterialName = material.Name,
            Unit = unit.Symbol,
            ActorName = actor.DisplayName,
            JobId = req != null ? (Guid?)req.JobId : null,
            JobCardReference = j != null ? j.Reference : null,
            DispositionId = disposition != null ? disposition.Id : null,
            OriginalIssueMovementId = disposition != null ? disposition.IssueMovementId : null,
            ReturnReason = disposition != null ? disposition.Reason : null,
            PostingHasJobLines = posting.Kind == "issue" && db.StockMovements.Any(m => m.PostingId == posting.Id && m.RequirementId != null)
        };

    private async Task<StockMovementView[]> ProjectMovementsAsync(MovementRow[] rows, bool supplierScope,
        bool jobScope, CancellationToken ct)
    {
        if (rows.Length == 0) return [];
        Dictionary<Guid, StockMovementConsumptionView[]> consumptionsByMovement = [];
        if (jobScope)
        {
            var reservedIds = rows
                .Where(row => row.Line.Kind == "issue" && row.Line.IssueSource == "reserved")
                .Select(row => row.Line.Id)
                .ToArray();
            if (reservedIds.Length > 0)
            {
                var events = await db.ReservationEvents.AsNoTracking()
                    .Where(ev => ev.Kind == ReservationEventKind.Consumed && ev.IssueMovementId != null
                        && reservedIds.Contains(ev.IssueMovementId.Value))
                    .OrderBy(ev => ev.EventNo).ThenBy(ev => ev.Id)
                    .Select(ev => new
                    {
                        MovementId = ev.IssueMovementId!.Value,
                        ev.Id,
                        ev.ReservationId,
                        ev.Quantity,
                        ev.PositionVersion
                    })
                    .ToArrayAsync(ct);
                consumptionsByMovement = events
                    .GroupBy(ev => ev.MovementId)
                    .ToDictionary(
                        grp => grp.Key,
                        grp => grp.Select(ev => new StockMovementConsumptionView(ev.Id, ev.ReservationId,
                            ev.Quantity, ev.PositionVersion)).ToArray());
            }
        }

        return rows.Select(row =>
        {
            var disclosedIssueRef = row.Posting.Kind == "issue" && (jobScope || !row.PostingHasJobLines)
                ? row.Posting.IssueReference : null;
            var reference = row.Posting.Kind == "receipt"
                ? (supplierScope ? row.Posting.DeliveryReference : null)
                : disclosedIssueRef;
            var reason = supplierScope || row.Posting.Kind != "receipt"
                ? row.Line.NonJobPurpose ?? row.Posting.Reason : null;
            var discloseDisposition = jobScope || row.Line.RequirementId == null;
            if (discloseDisposition && row.DispositionId.HasValue) reason = row.ReturnReason;
            IReadOnlyList<StockMovementConsumptionView>? consumed = jobScope
                && consumptionsByMovement.TryGetValue(row.Line.Id, out var list) ? list : null;
            return new StockMovementView(
                row.Line.Id, row.Posting.Id, row.Line.LineNumber, row.Line.MaterialId,
                row.MaterialCode, row.MaterialName, row.Line.BaseUnitId, row.Unit, row.Line.Kind,
                row.Line.QuantityDelta, row.Line.PositionPhysicalVersion, row.Posting.EffectiveDate, row.Posting.RecordedAt,
                new StockActor(row.Posting.ActorId, row.ActorName),
                new StockHistorySource(supplierScope ? row.Posting.SupplierId : null, reference, reason,
                    row.Posting.OpeningBatchId, disclosedIssueRef),
                row.Line.OpeningLineId,
                jobScope ? row.JobId : null,
                jobScope ? row.Line.RequirementId : null,
                jobScope ? row.JobCardReference : null,
                row.Line.IssueSource,
                consumed,
                discloseDisposition ? row.OriginalIssueMovementId : null,
                discloseDisposition ? row.DispositionId : null);
        }).ToArray();
    }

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
        public Guid? JobId { get; init; }
        public string? JobCardReference { get; init; }
        public Guid? DispositionId { get; init; }
        public Guid? OriginalIssueMovementId { get; init; }
        public string? ReturnReason { get; init; }
        public bool PostingHasJobLines { get; init; }
    }

    private sealed class BalanceRow
    {
        public Guid MaterialId { get; init; }
        public required string Code { get; init; }
        public required string CodeKey { get; init; }
        public required string Name { get; init; }
        public Guid CategoryId { get; init; }
        public Guid BaseUnitId { get; init; }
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
