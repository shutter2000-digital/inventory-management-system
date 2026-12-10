using System.Data;
using Inventory.Application.Jobs;
using Inventory.Application.Stock;
using Inventory.Domain.Jobs;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobRepository(InventoryDbContext db, PostgreSqlStockLocks locks) : IJobStore
{
    public async Task<JobPage> ListAsync(JobQuery query, CancellationToken ct)
    {
        var jobs = db.Jobs.AsNoTracking();
        if (query.Status is { } status) jobs = jobs.Where(job => job.Status == status);
        if (query.Search is { Length: > 0 } search)
        {
            var pattern = "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            jobs = jobs.Where(job => EF.Functions.ILike(job.Reference, pattern, "\\") || EF.Functions.ILike(job.Title, pattern, "\\"));
        }
        var ordered = (query.SortByReference, query.Descending) switch
        {
            (true, true) => jobs.OrderByDescending(job => job.ReferenceKey).ThenByDescending(job => job.Id),
            (true, false) => jobs.OrderBy(job => job.ReferenceKey).ThenBy(job => job.Id),
            (false, true) => jobs.OrderByDescending(job => job.UpdatedAt).ThenByDescending(job => job.Id),
            _ => jobs.OrderBy(job => job.UpdatedAt).ThenBy(job => job.Id)
        };

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await jobs.CountAsync(ct);
        var items = await Summaries(ordered.Skip(query.Offset).Take(query.Limit)).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new JobPage(items, total);
    }

    public async Task<JobView?> ReadAsync(Guid jobId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var job = await Summaries(db.Jobs.AsNoTracking().Where(row => row.Id == jobId)).SingleOrDefaultAsync(ct);
        if (job is null) return null;
        var revision = await ReadRevisionAsync(job.Id, job.CurrentRequirementRevision, ct)
            ?? throw new InvalidOperationException("A job requires its current requirement revision.");
        await transaction.CommitAsync(ct);
        return new JobView(job, revision);
    }

    public async Task<JobRevisionView?> ReadRevisionAsync(Guid jobId, long revision, CancellationToken ct)
    {
        var snapshot = await db.JobRequirementRevisions.AsNoTracking()
            .SingleOrDefaultAsync(row => row.JobId == jobId && row.Revision == revision, ct);
        if (snapshot is null) return null;
        var lines = await (from line in db.JobRequirementRevisionLines.AsNoTracking()
                           join identity in db.JobRequirements on line.RequirementId equals identity.Id
                           join material in db.Materials on identity.MaterialId equals material.Id
                           join unit in db.UnitsOfMeasure on identity.BaseUnitId equals unit.Id
                           join position in db.StockPositions on material.Id equals position.MaterialId
                           where line.JobId == jobId && line.Revision == revision
                           orderby material.Id
                           select new JobRequirementView(identity.Id, line.RequirementVersion, line.RequiredQuantity,
                               new JobMaterialView(material.Id, material.Code, material.Name, unit.Id, unit.Symbol,
                                   identity.QuantityPrecision, material.IsActive, position.OpeningEstablished))).ToArrayAsync(ct);
        return JobRevisionView.From(snapshot, lines);
    }

    public Task<Guid[]> DiscoverMaterialsAsync(Guid jobId, CancellationToken ct) =>
        (from job in db.Jobs.AsNoTracking()
         join line in db.JobRequirementRevisionLines on new { JobId = job.Id, Revision = job.CurrentRequirementRevision }
             equals new { line.JobId, line.Revision }
         join identity in db.JobRequirements on line.RequirementId equals identity.Id
         where job.Id == jobId
         select identity.MaterialId).ToArrayAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, JobMaterialView>> ReadDraftMaterialsAsync(
        IReadOnlyList<LockedStockPosition> positions, CancellationToken ct)
    {
        var byMaterial = positions.ToDictionary(position => position.MaterialId);
        var materials = db.Materials.Local.Where(row => byMaterial.ContainsKey(row.Id)).ToArray();
        var categories = (await locks.CategoriesAsync(materials.Select(row => row.CategoryId).Distinct().ToArray(), ct))
            .Where(row => row.IsActive).Select(row => row.Id).ToHashSet();
        var units = (await locks.UnitsAsync(materials.Select(row => row.BaseUnitId).Distinct().ToArray(), ct))
            .Where(row => row.IsActive).ToDictionary(row => row.Id);

        Dictionary<Guid, JobMaterialView> result = [];
        foreach (var material in materials)
        {
            if (!material.IsActive || !categories.Contains(material.CategoryId) ||
                !units.TryGetValue(material.BaseUnitId, out var unit) || unit.MaxDecimalPlaces < material.AllowedDecimalPlaces)
                continue;
            result.Add(material.Id, new JobMaterialView(material.Id, material.Code, material.Name, unit.Id, unit.Symbol,
                material.AllowedDecimalPlaces, material.IsActive, byMaterial[material.Id].State.OpeningEstablished));
        }
        return result;
    }

    public void Stage(Job job, JobRequirementRevision revision, IReadOnlyList<JobRequirement> newRequirements,
        IEnumerable<JobRequirementRevisionLine> lines, bool created)
    {
        if (created) db.Jobs.Add(job);
        db.JobRequirements.AddRange(newRequirements);
        db.JobRequirementRevisions.Add(revision);
        db.JobRequirementRevisionLines.AddRange(lines);
    }

    private IQueryable<JobSummaryView> Summaries(IQueryable<Job> jobs) =>
        jobs.Select(job => new JobSummaryView(job.Id, job.Reference, job.Title, job.Status, job.Version,
            job.CurrentRequirementRevision, job.OriginalApprovedRevision, job.CurrentApprovedRevision,
            db.JobRequirementRevisions.Where(revision => revision.JobId == job.Id && revision.Revision == job.CurrentRequirementRevision)
                .Select(revision => revision.LineCount).Single(),
            job.CreatedBy, job.CreatedAt, job.UpdatedBy, job.UpdatedAt));
}
