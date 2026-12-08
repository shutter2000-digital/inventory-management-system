using System.Data;
using Inventory.Application.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

internal sealed class ReceiptCorrectionStore(InventoryDbContext db) : IReceiptCorrectionStore
{
    public Task<ReceiptCorrectionTarget?> TargetAsync(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<ReceiptCorrectionTarget>($"""
            SELECT movement.id AS "MovementId", movement.posting_id AS "PostingId", movement.material_id AS "MaterialId",
                movement.base_unit_id AS "BaseUnitId", material.allowed_decimal_places AS "Precision",
                movement.quantity_delta AS "Received", COALESCE(compensations.quantity, 0) AS "Corrected",
                (material.is_active AND position.opening_established AND material.base_unit_id = movement.base_unit_id
                    AND EXISTS (SELECT 1 FROM ims.opening_establishments WHERE material_id = movement.material_id)) AS "IsEligible",
                EXISTS (
                    SELECT 1 FROM ims.stock_movements AS later
                    WHERE later.material_id = movement.material_id
                      AND later.position_physical_version > movement.position_physical_version AND later.quantity_delta < 0
                      AND NOT EXISTS (
                          SELECT 1 FROM ims.receipt_correction_decisions AS decision
                          JOIN ims.receipt_correction_requests AS request ON request.id = decision.request_id
                          WHERE decision.movement_id = later.id AND request.target_movement_id = movement.id
                      )
                ) AS "HasLaterDeduction",
                position.on_hand AS "OnHand", position.reserved AS "Reserved",
                position.version AS "StockVersion", position.physical_version AS "PhysicalVersion"
            FROM ims.stock_movements AS movement
            JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id AND posting.kind = 'receipt'
            JOIN control.operation_receipts AS original ON original.id = posting.operation_receipt_id
                AND original.action = 'PostStockReceipt' AND original.committed_at IS NOT NULL
            JOIN ims.materials AS material ON material.id = movement.material_id
            JOIN ims.stock_positions AS position ON position.material_id = material.id
            LEFT JOIN LATERAL (
                SELECT sum(request.quantity) AS quantity
                FROM ims.receipt_correction_requests AS request
                JOIN ims.receipt_correction_decisions AS decision ON decision.request_id = request.id
                WHERE request.target_movement_id = movement.id AND decision.posting_id IS NOT NULL
            ) AS compensations ON true
            WHERE movement.id = {id} AND movement.kind = 'receipt' AND movement.quantity_delta > 0
            """).SingleOrDefaultAsync(ct);

    public async Task<ReceiptCorrectionRecord?> RequestAsync(Guid id, Guid? requester, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<CorrectionRow>($"""
            SELECT req.id AS "Id", req.target_movement_id AS "MovementId", req.material_id AS "MaterialId",
                req.base_unit_id AS "BaseUnitId", req.quantity AS "Quantity", req.on_hand AS "OnHand",
                req.reserved AS "Reserved", req.stock_version AS "StockVersion", req.physical_version AS "PhysicalVersion",
                req.target_token AS "TargetToken", req.requested_by AS "RequestedBy", req.requested_at AS "RequestedAt",
                req.operation_receipt_id AS "RequestReceiptId", req.reason AS "RequestReason",
                req.delivery_evidence_reference AS "DeliveryEvidenceReference",
                req.reconciliation_reference AS "ReconciliationReference", dec.actor_id AS "DecidedBy",
                dec.recorded_at AS "DecidedAt", dec.operation_receipt_id AS "DecisionReceiptId", dec.reason AS "DecisionReason",
                dec.posting_id AS "PostingId", dec.movement_id AS "CompensationMovementId"
            FROM ims.receipt_correction_requests AS req
            LEFT JOIN ims.receipt_correction_decisions AS dec ON dec.request_id = req.id
            WHERE req.id = {id} AND ({requester.HasValue} = false OR req.requested_by = {requester.GetValueOrDefault()})
            """).SingleOrDefaultAsync(ct);
        return row is null ? null : new(new(row.Id, row.MovementId, row.MaterialId, row.BaseUnitId, row.Quantity,
                row.OnHand, row.Reserved, row.StockVersion, row.PhysicalVersion, row.TargetToken, row.RequestedBy,
                row.RequestedAt, row.RequestReceiptId, row.RequestReason, row.DeliveryEvidenceReference, row.ReconciliationReference),
            row.DecidedBy is { } actor ? new(row.Id, actor, row.DecidedAt!.Value, row.DecisionReceiptId!.Value,
                row.DecisionReason!, row.PostingId, row.CompensationMovementId) : null);
    }

    public async Task<StockPage<ReceiptCorrectionSummary>> ListAsync(Guid? requester, string? status, int offset, int size, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var filtered = db.Database.SqlQuery<ReceiptCorrectionSummary>($"""
            SELECT req.id AS "Id", req.target_movement_id AS "MovementId", req.material_id AS "MaterialId",
                req.quantity AS "Quantity", req.requested_by AS "RequestedBy", req.requested_at AS "RequestedAt",
                CASE WHEN dec.request_id IS NULL THEN 'pending' WHEN dec.posting_id IS NULL THEN 'rejected' ELSE 'posted' END AS "Status"
            FROM ims.receipt_correction_requests AS req
            LEFT JOIN ims.receipt_correction_decisions AS dec ON dec.request_id = req.id
            WHERE {requester.HasValue} = false OR req.requested_by = {requester.GetValueOrDefault()}
            """);
        if (status is not null) filtered = filtered.Where(row => row.Status == status);
        var total = await filtered.CountAsync(ct);
        var rows = await filtered.OrderByDescending(row => row.RequestedAt).ThenByDescending(row => row.Id)
            .Skip(offset).Take(size).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new(rows, total);
    }

    public Task InsertAsync(ReceiptCorrectionRequest row, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.receipt_correction_requests
                (id, target_movement_id, material_id, base_unit_id, quantity, on_hand, reserved, stock_version,
                 physical_version, target_token, requested_by, requested_at, operation_receipt_id, reason,
                 delivery_evidence_reference, reconciliation_reference)
            VALUES ({row.Id}, {row.MovementId}, {row.MaterialId}, {row.BaseUnitId}, {row.Quantity}, {row.OnHand},
                {row.Reserved}, {row.StockVersion}, {row.PhysicalVersion}, {row.TargetToken}, {row.RequestedBy},
                {row.RequestedAt}, {row.OperationReceiptId}, {row.Reason}, {row.DeliveryEvidenceReference}, {row.ReconciliationReference})
            """, ct);

    public Task InsertAsync(ReceiptCorrectionDecision row, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.receipt_correction_decisions (request_id, actor_id, recorded_at, operation_receipt_id, reason, posting_id, movement_id)
            VALUES ({row.RequestId}, {row.ActorId}, {row.RecordedAt}, {row.OperationReceiptId}, {row.Reason}, {row.PostingId}, {row.MovementId})
            """, ct);

    private sealed record CorrectionRow(Guid Id, Guid MovementId, Guid MaterialId, Guid BaseUnitId,
        decimal Quantity, decimal OnHand, decimal Reserved, long StockVersion, long PhysicalVersion,
        string TargetToken, Guid RequestedBy, DateTimeOffset RequestedAt, Guid RequestReceiptId, string RequestReason,
        string DeliveryEvidenceReference, string ReconciliationReference, Guid? DecidedBy, DateTimeOffset? DecidedAt,
        Guid? DecisionReceiptId, string? DecisionReason, Guid? PostingId, Guid? CompensationMovementId);
}
