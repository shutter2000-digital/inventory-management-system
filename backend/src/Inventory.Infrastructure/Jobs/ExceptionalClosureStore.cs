using System.Text.Json;
using Inventory.Application.Jobs;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Jobs;

internal sealed class ExceptionalClosureStore(InventoryDbContext db) : IExceptionalClosureStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Envelope(ExceptionalClosureBasis Basis, IReadOnlyList<SettlementLine> Lines, JobHandoverConfirmation? Confirmation);
    private sealed record RequestRow(Guid Id, Guid JobId, string Variant, string Evidence, string Reason, Guid RequestedBy, DateTimeOffset RequestedAt);

    public async Task<IReadOnlyList<ClosureActivity>> ReadActivityAsync(Guid job, CancellationToken ct) =>
        await db.Database.SqlQuery<ClosureActivity>($"""
            SELECT movement.id AS "Id", movement.requirement_id AS "RequirementId",
                CASE WHEN movement.kind = 'reusable_return' THEN 'reusable_return_movement' ELSE movement.kind END AS "Kind",
                NULL::uuid AS "SourceIssueId"
            FROM ims.stock_movements AS movement
            JOIN ims.job_requirements AS requirement ON requirement.id = movement.requirement_id
            WHERE requirement.job_id = {job} AND movement.kind IN ('issue', 'reusable_return')
            UNION ALL
            SELECT disposition.id, source.requirement_id, disposition.kind, source.id
            FROM ims.issue_dispositions AS disposition
            JOIN ims.stock_movements AS source ON source.id = disposition.issue_movement_id
            JOIN ims.job_requirements AS requirement ON requirement.id = source.requirement_id
            WHERE requirement.job_id = {job}
            UNION ALL
            SELECT request.id, request.requirement_id,
                CASE WHEN request.waste_id IS NULL THEN 'approved_overrun' ELSE 'approved_replacement' END,
                NULL::uuid
            FROM ims.job_waste_replacement_requests AS request
            JOIN ims.job_waste_replacement_decisions AS decision ON decision.request_id = request.id
            WHERE request.job_id = {job} AND decision.movement_id IS NOT NULL
            ORDER BY "Id"
            """).ToListAsync(ct);

    public async Task<ExceptionalClosureRequest?> ReadRequestAsync(Guid job, Guid id, Guid? requester, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<RequestRow>($"""
            SELECT id AS "Id", job_id AS "JobId", variant AS "Variant", evidence::text AS "Evidence",
                reason AS "Reason", requested_by AS "RequestedBy", requested_at AS "RequestedAt"
            FROM ims.exceptional_job_closure_requests
            WHERE id = {id} AND job_id = {job} AND ({requester}::uuid IS NULL OR requested_by = {requester})
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var evidence = JsonSerializer.Deserialize<Envelope>(row.Evidence, Json)!;
        return new(row.Id, row.JobId, row.Variant, evidence.Basis, evidence.Lines, row.Reason, evidence.Confirmation, row.RequestedBy, row.RequestedAt);
    }

    public Task<ExceptionalClosureDecision?> ReadDecisionAsync(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<ExceptionalClosureDecision>($"""
            SELECT actor_id AS "ActorId", recorded_at AS "RecordedAt", reason AS "Reason", approved AS "Approved"
            FROM ims.exceptional_job_closure_decisions WHERE request_id = {id}
            """).SingleOrDefaultAsync(ct);

    public Task InsertRequestAsync(ExceptionalClosureRequest request, Guid receipt, CancellationToken ct)
    {
        var evidence = JsonSerializer.Serialize(new Envelope(request.Basis, request.Lines, request.Confirmation), Json);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.exceptional_job_closure_requests
                (id, job_id, variant, job_version, original_revision, approved_revision, evidence, reason, requested_by, requested_at, operation_receipt_id)
            VALUES ({request.Id}, {request.JobId}, {request.Variant}, {request.Basis.JobVersion}, {request.Basis.OriginalRevision},
                {request.Basis.ApprovedRevision}, {evidence}::jsonb, {request.Reason}, {request.RequestedBy}, {request.RequestedAt}, {receipt})
            """, ct);
    }

    public Task InsertDecisionAsync(Guid id, ExceptionalClosureDecision decision, Guid receipt, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.exceptional_job_closure_decisions (request_id, actor_id, recorded_at, reason, approved, operation_receipt_id)
            VALUES ({id}, {decision.ActorId}, {decision.RecordedAt}, {decision.Reason}, {decision.Approved}, {receipt})
            """, ct);
}