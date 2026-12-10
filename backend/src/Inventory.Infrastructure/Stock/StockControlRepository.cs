using System.Data;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Jobs;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

internal sealed class StockControlRepository(InventoryDbContext db, IStockReader stock) : IStockControlStore
{
    public async Task<StockPage<StockControlSummary>> ListAsync(bool waste, Guid? requester, StockControlPageQuery query, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var result = waste
            ? await ListScopedAsync<PostIssueWasteRequest, PostIssueWasteDecision>(requester, query, true, ct)
            : await ListScopedAsync<StockWriteOffRequest, StockWriteOffDecision>(requester, query, false, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private async Task<StockPage<StockControlSummary>> ListScopedAsync<T, TDecision>(Guid? requester,
        StockControlPageQuery query, bool waste, CancellationToken ct)
        where T : StockControlRequest where TDecision : StockControlDecision
    {
        var visible = Filtered<T>(requester, query);
        var count = await visible.CountAsync(ct);
        var page = visible.OrderByDescending(row => row.RequestedAt).ThenByDescending(row => row.Id)
            .Skip(query.Offset).Take(query.Limit);
        var rows = await Summaries<T, TDecision>(page, waste).ToArrayAsync(ct);
        return new(rows.OrderByDescending(row => row.RequestedAt).ThenByDescending(row => row.Id).ToArray(), count);
    }

    public async Task<StockControlReadRow<StockWriteOffRequest, WriteOffEffect>?> ReadWriteOffAsync(Guid id,
        Guid? requester, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var rows = Visible<StockWriteOffRequest>(requester).Where(row => row.Id == id);
        var request = await rows.SingleOrDefaultAsync(ct);
        if (request is null) return null;

        var summary = await Summaries<StockWriteOffRequest, StockWriteOffDecision>(rows, false).SingleAsync(ct);
        var decision = await ReadDecisionAsync<StockWriteOffDecision>(id, ct);
        var posting = request.Status == StockControlRequest.Posted
            ? await (from header in db.StockPostings.AsNoTracking()
                     join movement in db.StockMovements on header.Id equals movement.PostingId
                     where header.WriteOffRequestId == id
                     select new WriteOffEffect(header.Id, movement.Id, header.EffectiveDate, movement.QuantityDelta,
                         request.ReviewedOnHand + movement.QuantityDelta, request.ReviewedReserved,
                         request.StockVersion + 1, movement.PositionPhysicalVersion)).SingleAsync(ct)
            : null;
        var balance = request.Status == StockControlRequest.Pending ? await stock.BalanceAsync(request.MaterialId, ct) : null;
        await tx.CommitAsync(ct);
        return new(request, summary, decision, posting, balance);
    }

    public async Task<StockControlReadRow<PostIssueWasteRequest, PostIssueWasteEffect>?> ReadWasteAsync(Guid id,
        Guid? requester, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var rows = Visible<PostIssueWasteRequest>(requester).Where(row => row.Id == id);
        var request = await rows.SingleOrDefaultAsync(ct);
        if (request is null) return null;

        var summary = await Summaries<PostIssueWasteRequest, PostIssueWasteDecision>(rows, true).SingleAsync(ct);
        var decision = await ReadDecisionAsync<PostIssueWasteDecision>(id, ct);
        var disposition = request.Status == StockControlRequest.Posted
            ? await db.IssueDispositions.AsNoTracking().Where(row => row.WasteRequestId == id)
                .Select(row => new PostIssueWasteEffect(row.Id, row.EffectiveDate, row.QuantityDelta,
                    new IssueDispositionCapacity(request.IssuedQuantity, request.ReturnedQuantity,
                        request.WasteQuantity + row.QuantityDelta))).SingleAsync(ct)
            : null;
        var context = request.Status == StockControlRequest.Pending
            ? await ReadSourceAsync(request.IssueMovementId, ct) : null;
        await tx.CommitAsync(ct);
        return new(request, summary, decision, disposition, Source: context);
    }

    public Task<StockWriteOffRequest?> FindWriteOffAsync(Guid id, CancellationToken ct) =>
        db.Set<StockWriteOffRequest>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);

    public Task<PostIssueWasteRequest?> FindWasteAsync(Guid id, CancellationToken ct) =>
        db.Set<PostIssueWasteRequest>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);

    public async Task<StockWriteOffRequest?> LockWriteOffAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM ims.stock_write_off_requests WHERE id = {id} FOR UPDATE", ct);
        return await db.Set<StockWriteOffRequest>().SingleOrDefaultAsync(row => row.Id == id, ct);
    }

    public async Task<PostIssueWasteRequest?> LockWasteAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM ims.post_issue_waste_requests WHERE id = {id} FOR UPDATE", ct);
        return await db.Set<PostIssueWasteRequest>().SingleOrDefaultAsync(row => row.Id == id, ct);
    }

    public Task<StockControlMaterial?> FindMaterialAsync(Guid materialId, short precision, CancellationToken ct) =>
        (from material in db.Materials.AsNoTracking()
         join unit in db.UnitsOfMeasure on material.BaseUnitId equals unit.Id
         where material.Id == materialId
         select new StockControlMaterial(material.Id, material.Code, material.Name, unit.Id, unit.Symbol, precision))
        .SingleOrDefaultAsync(ct);

    public Task<StockActor> FindActorAsync(Guid id, CancellationToken ct) =>
        db.Users.AsNoTracking().Where(row => row.Id == id).Select(row => new StockActor(row.Id, row.DisplayName)).SingleAsync(ct);

    public async Task<PostIssueWasteSourceContext?> ReadSourceAsync(Guid issueMovementId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await SourceAsync(issueMovementId, ct);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var context = await SourceAsync(issueMovementId, ct);
        await tx.CommitAsync(ct);
        return context;
    }

    private async Task<PostIssueWasteSourceContext?> SourceAsync(Guid issueMovementId, CancellationToken ct)
    {
        var sources = await stock.OriginalIssuesAsync([issueMovementId], jobScope: true, ct);
        if (!sources.TryGetValue(issueMovementId, out var issue) || !issue.Ordinary
            || issue.JobId is not Guid jobId || issue.RequirementId is null)
            return null;

        var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == jobId, ct);
        var totalByIssue = await stock.DispositionTotalsAsync([issueMovementId], ct);
        var totals = totalByIssue.GetValueOrDefault(issueMovementId) ?? new IssueDispositionTotals();
        var capacity = totals.Against(issue);
        var current = await stock.BalanceAsync(issue.MaterialId, ct);
        var material = await FindMaterialAsync(issue.MaterialId, issue.QuantityPrecision, ct)
            ?? throw new InvalidOperationException("The original issue must retain its material.");
        var blocker = job.Status != JobStatus.Active ? "control.variantUnavailable"
            : current is null || !current.Labels.Active || material.BaseUnitId != issue.BaseUnitId ? "stock.materialInactive"
            : !current.State.OpeningEstablished ? "stock.openingRequired"
            : capacity.RemainingQuantity <= 0m ? "stock.dispositionCapacity" : null;
        var token = OperationFingerprint.Compute("ReviewPostIssueWasteSource", issueMovementId,
            new { issue.MaterialId, issue.BaseUnitId, issue.QuantityPrecision, issue.JobId, issue.RequirementId,
                issue.IssuedQuantity, job.Version, job.Status, totals.Returned, totals.Waste, totals.Events });
        return new(issue, material, new(job.Id, job.Reference), job.Version, capacity, token, blocker is null, blocker);
    }

    public Task<bool> CanSupersedeAsync(bool waste, Guid previousId, Guid requester, Guid targetId, CancellationToken ct)
    {
        if (waste)
        {
            var rows = db.Set<PostIssueWasteRequest>().AsNoTracking();
            return rows.AnyAsync(row => row.Id == previousId && row.RequestedBy == requester && row.IssueMovementId == targetId
                && row.Status == StockControlRequest.Rejected && !rows.Any(next => next.SupersedesRequestId == row.Id), ct);
        }

        var writeOffs = db.Set<StockWriteOffRequest>().AsNoTracking();
        return writeOffs.AnyAsync(row => row.Id == previousId && row.RequestedBy == requester && row.MaterialId == targetId
            && row.Status == StockControlRequest.Rejected && !writeOffs.Any(next => next.SupersedesRequestId == row.Id), ct);
    }

    public Task<bool> HasVerifiedOpeningAsync(Guid materialId, CancellationToken ct) =>
        db.OpeningEstablishments.AnyAsync(row => row.MaterialId == materialId, ct);

    public void Add(StockWriteOffRequest request) => db.Add(request);
    public void Add(PostIssueWasteRequest request) => db.Add(request);
    public void Add(StockWriteOffDecision decision) => db.Add(decision);
    public void Add(PostIssueWasteDecision decision) => db.Add(decision);

    private IQueryable<T> Visible<T>(Guid? requester) where T : StockControlRequest =>
        db.Set<T>().AsNoTracking().Where(row => requester == null || row.RequestedBy == requester);

    private IQueryable<T> Filtered<T>(Guid? requester, StockControlPageQuery query) where T : StockControlRequest =>
        Visible<T>(requester).Where(row => (query.MaterialId == null || row.MaterialId == query.MaterialId)
            && (query.Status == null || row.Status == query.Status) && (query.From == null || row.RequestedAt >= query.From)
            && (query.Until == null || row.RequestedAt < query.Until));

    private IQueryable<StockControlSummary> Summaries<T, TDecision>(IQueryable<T> source, bool waste)
        where T : StockControlRequest where TDecision : StockControlDecision =>
        from request in source
        join staff in db.Users on request.RequestedBy equals staff.Id
        join material in db.Materials on request.MaterialId equals material.Id
        join unit in db.UnitsOfMeasure on request.BaseUnitId equals unit.Id
        join decision in db.Set<TDecision>() on request.Id equals decision.RequestId into decisions
        from decision in decisions.DefaultIfEmpty()
        join job in db.Jobs on (waste ? (Guid?)EF.Property<Guid>(request, nameof(PostIssueWasteRequest.JobId)) : null)
            equals (Guid?)job.Id into jobs
        from job in jobs.DefaultIfEmpty()
        select new StockControlSummary(request.Id, waste ? "postIssueWaste" : "writeOff", request.Status, request.Version,
            new StockActor(staff.Id, staff.DisplayName), request.RequestedAt, request.Quantity,
            new StockControlMaterial(material.Id, material.Code, material.Name, unit.Id, unit.Symbol, request.QuantityPrecision),
            job == null ? null : new StockControlJob(job.Id, job.Reference), decision == null ? null : decision.DecidedAt);

    private Task<StockControlDecisionView?> ReadDecisionAsync<T>(Guid id, CancellationToken ct) where T : StockControlDecision =>
        (from decision in db.Set<T>().AsNoTracking()
         join staff in db.Users on decision.DecidedBy equals staff.Id
         join receipt in db.OperationReceipts on decision.OperationReceiptId equals receipt.Id
         where decision.RequestId == id
         select new StockControlDecisionView(decision.Outcome, new StockActor(staff.Id, staff.DisplayName), decision.DecidedAt,
             decision.Reason, receipt.ClientOperationId, decision.ResultingVersion)).SingleOrDefaultAsync(ct);
}
