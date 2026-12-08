using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed record JobMaterialFacts(Guid RequirementId, long? RequirementVersion, JobMaterialView Material,
    decimal? OriginalApprovedQuantity, decimal? ApprovedQuantity, decimal GrossIssued, decimal EffectiveNetIssued,
    decimal OutstandingReserved, decimal ReservationChangeCount, decimal? CurrentAvailable,
    long? StockVersion, long? StockPhysicalVersion, decimal EffectivePostIssueWaste = 0m, decimal EffectiveWasteReplacement = 0m, decimal EffectiveOverrun = 0m, decimal ExecutedOverrun = 0m)
{
    public JobMaterialCommitment Commitment => new(ApprovedQuantity ?? 0m, GrossIssued, EffectiveNetIssued,
        OutstandingReserved, EffectivePostIssueWaste);

    public ClosureMaterialView ToClosureMaterial() => new(RequirementId, Material.MaterialId, Material.BaseUnitId,
        Material.UnitSymbol, Material.QuantityPrecision, OriginalApprovedQuantity, ApprovedQuantity, GrossIssued,
        Commitment.ReusableReturned, EffectiveNetIssued, OutstandingReserved);
}

public sealed record ClosureMaterialView(Guid RequirementId, Guid MaterialId, Guid BaseUnitId, string UnitSymbol,
    short QuantityPrecision, decimal? OriginalApprovedQuantity, decimal? ApprovedQuantity, decimal GrossIssued,
    decimal ReusableReturned, decimal EffectiveNetIssued, decimal OutstandingReserved);

public sealed record JobHandoverConfirmation(bool InstallationConfirmed, bool CustomerHandoverConfirmed,
    bool MaterialReconciliationConfirmed, string SupervisorConfirmation, string? ExternalHandoverReference);

public sealed record JobClosureEvidenceView(Guid Id, Guid JobId, JobStatus PreviousStatus, JobStatus Status,
    long PreviousJobVersion, long ResultingJobVersion, long? ApprovedRevision, Guid ActorId, DateTimeOffset RecordedAt,
    DateOnly EffectiveDate, string Reason, JobHandoverConfirmation? Confirmation, string ReviewedStateToken,
    IReadOnlyList<ClosureMaterialView> ReviewedMaterials);

public sealed record JobReadinessSnapshot(Job Job, IReadOnlyList<JobMaterialFacts> Materials,
    JobClosureEvidenceView? Closure, DateTimeOffset AsOf);

public sealed record JobReadinessView(JobReadinessSnapshot Snapshot, string? ReviewToken, bool ActorCanClose, bool DiscloseAvailability,
    string? CompletionBlocker, string? CancellationBlocker);

public interface IJobReadinessStore
{
    Task<JobReadinessSnapshot?> ReadAsync(Guid jobId, bool discloseAvailability, CancellationToken ct);
    Task<IReadOnlyList<JobMaterialFacts>> ReadMaterialsAsync(Job job, bool discloseAvailability, CancellationToken ct);
    Task StageClosureEvidenceAsync(JobClosureEvidenceView evidence, BusinessTransaction transaction, CancellationToken ct);
}

public sealed class JobReadiness(IJobReadinessStore store, StaffAuthorization authorization)
{
    public async Task<JobReadinessView?> ReadAsync(Guid jobId, CancellationToken ct)
    {
        var discloseAvailability = InventoryReadVisibility.StockBalances(authorization.Actor) == InventoryReadScope.Standard;
        var snapshot = await store.ReadAsync(jobId, discloseAvailability, ct);
        if (snapshot is null) return null;

        var (job, materials, _, _) = snapshot;
        var reviewToken = job.Status is JobStatus.Draft or JobStatus.Active ? ReviewToken(job, materials) : null;
        return new JobReadinessView(snapshot, reviewToken, authorization.HasPermission(PermissionKeys.JobsClose), discloseAvailability,
            ClosureBlocker(job, JobStatus.Completed, materials), ClosureBlocker(job, JobStatus.Cancelled, materials));
    }

    internal static string ReviewToken(Job job, IReadOnlyList<JobMaterialFacts> materials)
    {
        var basis = new
        {
            job.Status, job.Version, job.CurrentRequirementRevision, job.OriginalApprovedRevision, job.CurrentApprovedRevision,
            Materials = materials.OrderBy(item => item.RequirementId).Select(item => new
            {
                item.RequirementId, item.RequirementVersion, item.Material.MaterialId, item.Material.BaseUnitId,
                item.Material.QuantityPrecision, item.OriginalApprovedQuantity, item.ApprovedQuantity,
                item.GrossIssued, item.EffectiveNetIssued, item.OutstandingReserved, item.ReservationChangeCount
            }).ToArray()
        };
        var waste = materials.Where(item => item.EffectivePostIssueWaste > 0m).OrderBy(item => item.RequirementId)
            .Select(item => new { item.RequirementId, item.EffectivePostIssueWaste }).ToArray();
        var replacements = materials.Where(item => item.EffectiveWasteReplacement > 0m).OrderBy(item => item.RequirementId)
            .Select(item => new { item.RequirementId, item.EffectiveWasteReplacement }).ToArray();
        var overruns = materials.Where(item => item.ExecutedOverrun > 0m).OrderBy(item => item.RequirementId)
            .Select(item => new { item.RequirementId, item.EffectiveOverrun, item.ExecutedOverrun }).ToArray();
        if (overruns.Length != 0)
            return OperationFingerprint.Compute("ReviewJobClosure", job.Id, new { Basis = basis, Waste = waste, Replacements = replacements, Overruns = overruns });
        if (replacements.Length != 0)
            return OperationFingerprint.Compute("ReviewJobClosure", job.Id, new { Basis = basis, Waste = waste, Replacements = replacements });
        // Preserve review tokens for jobs without replacement activity.
        return waste.Length == 0
            ? OperationFingerprint.Compute("ReviewJobClosure", job.Id, basis)
            : OperationFingerprint.Compute("ReviewJobClosure", job.Id, new { Basis = basis, Waste = waste });
    }

    internal static string? ClosureBlocker(Job job, JobStatus outcome, IReadOnlyList<JobMaterialFacts> materials)
    {
        if (!job.CanCloseAs(outcome)) return "job.invalidClosureState";
        if (materials.Any(item => item.EffectivePostIssueWaste > 0m || item.EffectiveOverrun > 0m)) return "job.wasteSettlementRequired";

        if (outcome == JobStatus.Completed)
            return job.CurrentApprovedRevision.HasValue && materials.Any(item => item.ApprovedQuantity.HasValue)
                && materials.All(item => item.Commitment.AllowsOrdinaryCompletion) ? null : "job.closureReconciliation";

        return materials.All(item => item.Commitment.AllowsOrdinaryCancellation) ? null : "job.closureReconciliation";
    }
}
