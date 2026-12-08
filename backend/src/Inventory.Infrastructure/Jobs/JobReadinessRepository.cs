using System.Data;
using System.Text.Json;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Jobs;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobReadinessRepository(InventoryDbContext db, TimeProvider clock) : IJobReadinessStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<JobReadinessSnapshot?> ReadAsync(Guid jobId, bool discloseAvailability, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == jobId, ct);
        if (job is null) return null;

        var materials = await ReadMaterialsAsync(job, discloseAvailability, ct);
        var closure = job.Status is JobStatus.Completed or JobStatus.Cancelled
            ? await db.JobClosures.AsNoTracking().SingleOrDefaultAsync(row => row.JobId == jobId, ct)
            : null;
        await transaction.CommitAsync(ct);
        return new JobReadinessSnapshot(job, materials, closure is null ? null : ToEvidence(closure), clock.GetUtcNow());
    }

    public async Task<IReadOnlyList<JobMaterialFacts>> ReadMaterialsAsync(Job job, bool discloseAvailability, CancellationToken ct)
    {
        if (job.CurrentApprovedRevision is not long approved) return [];

        var rows = await db.Database.SqlQuery<MaterialRow>($"""
            SELECT basis.requirement_id AS "RequirementId", basis.requirement_version AS "RequirementVersion",
                material.id AS "MaterialId", material.code AS "Code", material.name AS "Name",
                basis.base_unit_id AS "BaseUnitId", unit.symbol AS "UnitSymbol",
                basis.quantity_precision AS "QuantityPrecision", material.is_active AS "Active",
                (position.opening_established AND opening.material_id IS NOT NULL) AS "OpeningEstablished",
                basis.original_approved_quantity AS "OriginalApprovedQuantity",
                basis.approved_quantity AS "ApprovedQuantity", ims.ordinary_job_gross_issued(basis.requirement_id) AS "GrossIssued",
                ims.effective_post_issue_waste(basis.requirement_id) AS "EffectivePostIssueWaste",
                (SELECT effective FROM ims.job_waste_replacement_totals(basis.requirement_id, NULL)) AS "EffectiveWasteReplacement",
                overrun.effective AS "EffectiveOverrun", overrun.used AS "ExecutedOverrun",
                basis.effective_net_issued AS "EffectiveNetIssued", basis.outstanding_reserved AS "OutstandingReserved",
                basis.reservation_change_count AS "ReservationChangeCount",
                CASE WHEN {discloseAvailability} AND material.is_active AND position.opening_established
                    AND opening.material_id IS NOT NULL THEN position.on_hand - position.reserved END AS "CurrentAvailable",
                CASE WHEN {discloseAvailability} THEN position.version END AS "StockVersion",
                CASE WHEN {discloseAvailability} THEN position.physical_version END AS "StockPhysicalVersion"
            FROM ims.job_material_commitments({job.Id}, {job.OriginalApprovedRevision}, {approved}) AS basis
            CROSS JOIN LATERAL ims.job_overrun_totals(basis.requirement_id) AS overrun
            JOIN ims.materials AS material ON material.id = basis.material_id
            JOIN ims.units_of_measure AS unit ON unit.id = basis.base_unit_id
            JOIN ims.stock_positions AS position ON position.material_id = material.id
            LEFT JOIN ims.opening_establishments AS opening ON opening.material_id = material.id
            ORDER BY basis.requirement_id
            """).ToArrayAsync(ct);

        return rows.Select(row => new JobMaterialFacts(row.RequirementId, row.RequirementVersion,
            new JobMaterialView(row.MaterialId, row.Code, row.Name, row.BaseUnitId, row.UnitSymbol, row.QuantityPrecision,
                row.Active, row.OpeningEstablished), row.OriginalApprovedQuantity, row.ApprovedQuantity, row.GrossIssued,
            row.EffectiveNetIssued, row.OutstandingReserved, row.ReservationChangeCount, row.CurrentAvailable,
            row.StockVersion, row.StockPhysicalVersion, row.EffectivePostIssueWaste, row.EffectiveWasteReplacement, row.EffectiveOverrun, row.ExecutedOverrun)).ToArray();
    }

    public async Task StageClosureEvidenceAsync(JobClosureEvidenceView evidence, BusinessTransaction transaction, CancellationToken ct)
    {
        var confirmation = evidence.Confirmation;
        db.JobClosures.Add(new JobClosureRecord
        {
            Id = evidence.Id,
            JobId = evidence.JobId,
            OperationReceiptId = transaction.ReceiptId,
            PreviousStatus = evidence.PreviousStatus.ToString().ToLowerInvariant(),
            Outcome = evidence.Status.ToString().ToLowerInvariant(),
            PreviousJobVersion = evidence.PreviousJobVersion,
            ResultingJobVersion = evidence.ResultingJobVersion,
            ApprovedRevision = evidence.ApprovedRevision,
            ActorId = evidence.ActorId,
            RecordedAt = evidence.RecordedAt,
            EffectiveDate = evidence.EffectiveDate,
            Reason = evidence.Reason,
            InstallationConfirmed = confirmation?.InstallationConfirmed ?? false,
            CustomerHandoverConfirmed = confirmation?.CustomerHandoverConfirmed ?? false,
            MaterialReconciliationConfirmed = confirmation?.MaterialReconciliationConfirmed ?? false,
            SupervisorConfirmation = confirmation?.SupervisorConfirmation,
            ExternalHandoverReference = confirmation?.ExternalHandoverReference,
            ReviewedStateToken = evidence.ReviewedStateToken,
            ReviewedMaterials = JsonSerializer.Serialize(evidence.ReviewedMaterials, Json)
        });
        await db.SaveChangesAsync(ct);
    }

    private static JobClosureEvidenceView ToEvidence(JobClosureRecord row) =>
        new(row.Id, row.JobId, Enum.Parse<JobStatus>(row.PreviousStatus, true), Enum.Parse<JobStatus>(row.Outcome, true),
            row.PreviousJobVersion, row.ResultingJobVersion, row.ApprovedRevision, row.ActorId, row.RecordedAt, row.EffectiveDate,
            row.Reason, row.SupervisorConfirmation is { } supervisor ? new JobHandoverConfirmation(row.InstallationConfirmed,
                row.CustomerHandoverConfirmed, row.MaterialReconciliationConfirmed, supervisor, row.ExternalHandoverReference) : null,
            row.ReviewedStateToken, JsonSerializer.Deserialize<ClosureMaterialView[]>(row.ReviewedMaterials, Json)!);

    private sealed record MaterialRow(Guid RequirementId, long? RequirementVersion, Guid MaterialId, string Code,
        string Name, Guid BaseUnitId, string UnitSymbol, short QuantityPrecision, bool Active, bool OpeningEstablished,
        decimal? OriginalApprovedQuantity, decimal? ApprovedQuantity, decimal GrossIssued, decimal EffectiveNetIssued,
        decimal OutstandingReserved, decimal ReservationChangeCount, decimal? CurrentAvailable,
        long? StockVersion, long? StockPhysicalVersion, decimal EffectivePostIssueWaste, decimal EffectiveWasteReplacement, decimal EffectiveOverrun, decimal ExecutedOverrun);
}
