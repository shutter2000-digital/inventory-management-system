using System.Data;
using Inventory.Application.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

/// <summary>
/// Reads committed returns and wastage from the existing ledgers. Each event appears once: reusable returns and
/// approved in-stock write-offs from their physical movement, and approved post-issue waste from its nonphysical
/// disposition. The reusable-return disposition row is not read separately, so it cannot double count the movement.
/// </summary>
internal sealed class ReturnsWasteReportReader(InventoryDbContext db) : IReturnsWasteReportReader
{
    public async Task<ReturnsWastePage> ReadAsync(ReturnsWasteQuery query, CancellationToken ct)
    {
        var rows = db.Database.SqlQuery<ReturnsWasteRow>($"""
            SELECT movement.id AS "Id", movement.kind AS "Kind", posting.effective_date AS "EffectiveDate",
                posting.recorded_at AS "RecordedAt", material.id AS "MaterialId", material.code AS "MaterialCode",
                material.name AS "MaterialName", unit.id AS "BaseUnitId", unit.symbol AS "Unit",
                abs(movement.quantity_delta) AS "Quantity", requirement.job_id AS "JobId", job.external_reference AS "JobReference",
                disposition.issue_movement_id AS "IssueMovementId", posting.id AS "PostingId"
            FROM ims.stock_movements AS movement
            JOIN ims.stock_postings AS posting ON posting.id = movement.posting_id
            JOIN ims.materials AS material ON material.id = movement.material_id
            JOIN ims.units_of_measure AS unit ON unit.id = movement.base_unit_id
            LEFT JOIN ims.issue_dispositions AS disposition ON disposition.return_movement_id = movement.id
            LEFT JOIN ims.job_requirements AS requirement ON requirement.id = movement.requirement_id
            LEFT JOIN ims.jobs AS job ON job.id = requirement.job_id
            WHERE movement.kind IN ('reusable_return', 'in_stock_waste')
            UNION ALL
            SELECT disposition.id, disposition.kind, disposition.effective_date, disposition.recorded_at,
                material.id, material.code, material.name, unit.id, unit.symbol, disposition.quantity_delta,
                requirement.job_id, job.external_reference, disposition.issue_movement_id, NULL::uuid
            FROM ims.issue_dispositions AS disposition
            JOIN ims.stock_movements AS source ON source.id = disposition.issue_movement_id
            JOIN ims.materials AS material ON material.id = source.material_id
            JOIN ims.units_of_measure AS unit ON unit.id = source.base_unit_id
            LEFT JOIN ims.job_requirements AS requirement ON requirement.id = source.requirement_id
            LEFT JOIN ims.jobs AS job ON job.id = requirement.job_id
            WHERE disposition.kind = 'post_issue_waste'
            """);
        if (query.MaterialId is Guid material) rows = rows.Where(row => row.MaterialId == material);
        if (query.Kind is { } kind) rows = rows.Where(row => row.Kind == kind);
        if (query.From is DateOnly from) rows = rows.Where(row => row.EffectiveDate >= from);
        if (query.To is DateOnly to) rows = rows.Where(row => row.EffectiveDate <= to);

        var sorted = query.Descending
            ? rows.OrderByDescending(row => row.EffectiveDate).ThenByDescending(row => row.RecordedAt).ThenByDescending(row => row.Id)
            : rows.OrderBy(row => row.EffectiveDate).ThenBy(row => row.RecordedAt).ThenBy(row => row.Id);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var count = await rows.CountAsync(ct);
        var page = await sorted.Skip(query.Offset).Take(query.Limit).ToArrayAsync(ct);
        var totals = await rows
            .GroupBy(row => new { row.MaterialId, row.MaterialCode, row.BaseUnitId, row.Unit })
            .Select(group => new
            {
                group.Key.MaterialId, group.Key.MaterialCode, group.Key.BaseUnitId, group.Key.Unit,
                Returned = group.Sum(row => row.Kind == ReturnsWasteKinds.ReusableReturn ? row.Quantity : 0m),
                InStock = group.Sum(row => row.Kind == ReturnsWasteKinds.InStockWaste ? row.Quantity : 0m),
                PostIssue = group.Sum(row => row.Kind == ReturnsWasteKinds.PostIssueWaste ? row.Quantity : 0m)
            })
            .OrderBy(row => row.MaterialCode).ThenBy(row => row.MaterialId).ThenBy(row => row.BaseUnitId)
            .ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new ReturnsWastePage(page, count, totals.Select(row => new ReturnsWasteMaterialTotal(row.MaterialId,
            row.MaterialCode, row.BaseUnitId, row.Unit, row.Returned, row.InStock, row.PostIssue)).ToArray());
    }
}
