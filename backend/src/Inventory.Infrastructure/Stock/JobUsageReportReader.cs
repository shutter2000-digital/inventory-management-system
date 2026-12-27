using System.Data;
using Inventory.Application.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

internal sealed class JobUsageReportReader(InventoryDbContext db) : IJobUsageReportReader
{
    public async Task<StockPage<JobUsageRow>> ReadAsync(JobUsageQuery query, CancellationToken ct)
    {
        var rows = db.Database.SqlQuery<JobUsageRow>($"""
            SELECT job.id AS "JobId", job.status AS "JobStatus", material.id AS "MaterialId",
                material.code AS "MaterialCode", unit.id AS "BaseUnitId", unit.symbol AS "Unit",
                basis.original_approved_quantity AS "OriginalApproved", basis.approved_quantity AS "CurrentApproved",
                ims.ordinary_job_gross_issued(basis.requirement_id) AS "GrossIssued",
                ims.ordinary_job_gross_issued(basis.requirement_id) - basis.effective_net_issued AS "ReusableReturned",
                basis.effective_net_issued AS "NetIssued",
                extra.replacement_issued AS "ReplacementIssued", extra.replacement_returned AS "ReplacementReturned",
                extra.overrun_issued AS "OverrunIssued", extra.overrun_returned AS "OverrunReturned",
                ims.effective_post_issue_waste(basis.requirement_id) AS "PostIssueWaste", basis.outstanding_reserved AS "Reserved",
                CASE WHEN job.status = 'active' THEN greatest(0, coalesce(basis.approved_quantity, 0)
                    - basis.effective_net_issued - basis.outstanding_reserved) ELSE 0 END AS "Shortage"
            FROM ims.jobs job
            CROSS JOIN LATERAL ims.job_material_commitments(job.id, job.original_approved_revision,
                job.current_approved_revision) basis
            JOIN ims.materials material ON material.id = basis.material_id
            JOIN ims.units_of_measure unit ON unit.id = basis.base_unit_id
            -- Only executed decisions count. Sum returns per source before summing issues so a split return
            -- never multiplies the quantity issued. Neither exception changes ordinary BOM coverage.
            CROSS JOIN LATERAL (
                SELECT coalesce(sum(req.quantity) FILTER (WHERE req.waste_id IS NOT NULL), 0) AS replacement_issued,
                    coalesce(sum(ret.quantity) FILTER (WHERE req.waste_id IS NOT NULL), 0) AS replacement_returned,
                    coalesce(sum(req.quantity) FILTER (WHERE req.waste_id IS NULL), 0) AS overrun_issued,
                    coalesce(sum(ret.quantity) FILTER (WHERE req.waste_id IS NULL), 0) AS overrun_returned
                FROM ims.job_waste_replacement_requests req
                JOIN ims.job_waste_replacement_decisions dec ON dec.request_id = req.id AND dec.movement_id IS NOT NULL
                CROSS JOIN LATERAL (
                    SELECT sum(d.quantity_delta) AS quantity FROM ims.issue_dispositions d
                    WHERE d.issue_movement_id = dec.movement_id AND d.kind = 'reusable_return'
                ) ret
                WHERE req.requirement_id = basis.requirement_id
            ) extra
            WHERE job.current_approved_revision IS NOT NULL
            """);
        if (query.JobId is Guid job) rows = rows.Where(row => row.JobId == job);
        if (query.MaterialId is Guid material) rows = rows.Where(row => row.MaterialId == material);
        if (query.ShortagesOnly) rows = rows.Where(row => row.Shortage > 0m);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var count = await rows.CountAsync(ct);
        var page = await rows.OrderBy(row => row.JobId).ThenBy(row => row.MaterialId)
            .Skip(query.Offset).Take(query.Limit).ToArrayAsync(ct);
        await transaction.CommitAsync(ct);
        return new(page, count);
    }
}
