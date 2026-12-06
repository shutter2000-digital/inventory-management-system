using Inventory.Application.Stock;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed record DraftLineInput(Guid MaterialId, decimal RequiredQuantity);
public sealed record CreateJobInput(string JobCardReference, string Title, IReadOnlyList<DraftLineInput> Requirements);
public sealed record SetJobRequirementInput(decimal RequiredQuantity, long ExpectedJobVersion, long? ExpectedRequirementVersion, string Reason);

public sealed record JobSummaryView(Guid Id, string JobCardReference, string Title, JobStatus Status, long Version,
    long CurrentRequirementRevision, long? OriginalApprovedRevision, long? CurrentApprovedRevision, int RequirementCount,
    Guid CreatedBy, DateTimeOffset CreatedAt, Guid UpdatedBy, DateTimeOffset UpdatedAt)
{
    public static JobSummaryView From(Job job, int count) => new(job.Id, job.Reference, job.Title, job.Status, job.Version,
        job.CurrentRequirementRevision, job.OriginalApprovedRevision, job.CurrentApprovedRevision, count,
        job.CreatedBy, job.CreatedAt, job.UpdatedBy, job.UpdatedAt);
}

public sealed record JobMaterialView(Guid MaterialId, string Code, string Name, Guid BaseUnitId, string UnitSymbol,
    short QuantityPrecision, bool Active, bool OpeningEstablished);

public sealed record JobRequirementView(Guid Id, long Version, decimal RequiredQuantity, JobMaterialView Material);

public sealed record JobRevisionView(Guid JobId, long Revision, string? Reason, Guid CreatedBy, DateTimeOffset CreatedAt,
    Guid? ApprovedBy, DateTimeOffset? ApprovedAt, IReadOnlyList<JobRequirementView> Lines, string? SignOffReference = null)
{
    public static JobRevisionView From(JobRequirementRevision revision, IReadOnlyList<JobRequirementView> lines) =>
        new(revision.JobId, revision.Revision, revision.Reason, revision.CreatedBy, revision.CreatedAt,
            revision.ApprovedBy, revision.ApprovedAt, lines, revision.SignOffReference);
}

public sealed record JobView(JobSummaryView Job, JobRevisionView RequirementRevision);
public sealed record JobQuery(int Offset, int Limit, string? Search, JobStatus? Status, bool SortByReference, bool Descending);
public sealed record JobPage(IReadOnlyList<JobSummaryView> Items, int TotalCount);

public interface IJobStore
{
    Task<JobPage> ListAsync(JobQuery query, CancellationToken ct);
    Task<JobView?> ReadAsync(Guid jobId, CancellationToken ct);
    Task<JobRevisionView?> ReadRevisionAsync(Guid jobId, long revision, CancellationToken ct);
    Task<Guid[]> DiscoverMaterialsAsync(Guid jobId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, JobMaterialView>> ReadDraftMaterialsAsync(IReadOnlyList<LockedStockPosition> positions,
        CancellationToken ct);
    void Stage(Job job, JobRequirementRevision revision, IReadOnlyList<JobRequirement> newRequirements,
        IEnumerable<JobRequirementRevisionLine> lines, bool created);
}
