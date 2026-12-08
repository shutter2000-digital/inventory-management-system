using Inventory.Application.Jobs;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobWasteReplacementStore(InventoryDbContext db) : IJobWasteReplacementStore
{
    public Task<WasteReplacementBasis?> ReadBasisAsync(Guid jobId, Guid wasteId, CancellationToken ct) =>
        ReadBasisCoreAsync(jobId, wasteId, false, ct);

    public Task<WasteReplacementBasis?> ReadOverrunBasisAsync(Guid jobId, Guid requirementId, CancellationToken ct) =>
        ReadBasisCoreAsync(jobId, requirementId, true, ct);

    private Task<WasteReplacementBasis?> ReadBasisCoreAsync(Guid jobId, Guid source, bool overrun, CancellationToken ct) =>
        db.Database.SqlQuery<WasteReplacementBasis>($"""
            SELECT waste_id AS "WasteId", job_id AS "JobId", requirement_id AS "RequirementId",
                material_id AS "MaterialId", base_unit_id AS "BaseUnitId", quantity_precision AS "Precision",
                job_version AS "JobVersion", original_revision AS "OriginalRevision", approved_revision AS "ApprovedRevision",
                requirement_version AS "RequirementVersion", approved AS "Approved", ordinary_issued AS "OrdinaryIssued",
                reserved_for_requirement AS "ReservedForRequirement", waste_quantity AS "WasteQuantity", waste_used AS "WasteUsed",
                total_waste AS "TotalWaste", effective_replacements AS "EffectiveReplacements", stock_version AS "StockVersion",
                physical_version AS "PhysicalVersion", on_hand AS "OnHand", reserved AS "Reserved", eligible AS "Eligible",
                effective_overrun AS "EffectiveOverrun", overrun_executed AS "OverrunExecuted"
            FROM ims.job_exception_stock_basis({jobId}, {source}, {overrun})
            """).SingleOrDefaultAsync(ct);

    public Task<WasteReplacementRequest?> ReadRequestAsync(Guid jobId, Guid id, Guid? requester, bool overrun, CancellationToken ct) =>
        db.Database.SqlQuery<WasteReplacementRequest>($"""
            SELECT id AS "Id", waste_id AS "WasteId", job_id AS "JobId", requirement_id AS "RequirementId",
                material_id AS "MaterialId", base_unit_id AS "BaseUnitId", quantity AS "Quantity",
                approved_revision AS "ApprovedRevision", basis_token AS "BasisToken", stock_version AS "StockVersion",
                physical_version AS "PhysicalVersion", reviewed_on_hand AS "ReviewedOnHand", reviewed_reserved AS "ReviewedReserved",
                requested_by AS "RequestedBy", requested_at AS "RequestedAt", reason AS "Reason"
            FROM ims.job_waste_replacement_requests
            WHERE id = {id} AND job_id = {jobId} AND (waste_id IS NULL) = {overrun} AND ({requester}::uuid IS NULL OR requested_by = {requester})
            """).SingleOrDefaultAsync(ct);

    public Task<WasteReplacementDecision?> ReadDecisionAsync(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<WasteReplacementDecision>($"""
            SELECT actor_id AS "ActorId", recorded_at AS "RecordedAt", reason AS "Reason",
                posting_id AS "PostingId", movement_id AS "MovementId"
            FROM ims.job_waste_replacement_decisions WHERE request_id = {id}
            """).SingleOrDefaultAsync(ct);

    public Task InsertRequestAsync(WasteReplacementRequest row, Guid receiptId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.job_waste_replacement_requests (id, waste_id, job_id, requirement_id, material_id, base_unit_id,
                quantity, approved_revision, basis_token, stock_version, physical_version, reviewed_on_hand, reviewed_reserved,
                requested_by, requested_at, reason, operation_receipt_id)
            VALUES ({row.Id}, {row.WasteId}, {row.JobId}, {row.RequirementId}, {row.MaterialId}, {row.BaseUnitId},
                {row.Quantity}, {row.ApprovedRevision}, {row.BasisToken}, {row.StockVersion}, {row.PhysicalVersion},
                {row.ReviewedOnHand}, {row.ReviewedReserved}, {row.RequestedBy}, {row.RequestedAt}, {row.Reason}, {receiptId})
            """, ct);

    public Task InsertDecisionAsync(Guid id, WasteReplacementDecision row, Guid receiptId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.job_waste_replacement_decisions
                (request_id, actor_id, recorded_at, reason, posting_id, movement_id, operation_receipt_id)
            VALUES ({id}, {row.ActorId}, {row.RecordedAt}, {row.Reason}, {row.PostingId}, {row.MovementId}, {receiptId})
            """, ct);
}