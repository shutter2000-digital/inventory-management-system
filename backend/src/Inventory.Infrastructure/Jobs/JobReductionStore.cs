using System.Text.Json;
using Inventory.Application.Jobs;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobReductionStore(InventoryDbContext db) : IJobReductionStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<JobReductionRequest?> ReadAsync(Guid jobId, Guid requestId, Guid? requesterId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<RequestRow>($"""
            SELECT id AS "Id", job_id AS "JobId", requirement_id AS "RequirementId",
                job_version AS "JobVersion", original_approved_revision AS "OriginalApprovedRevision",
                approved_revision AS "ApprovedRevision", requirement_version AS "RequirementVersion",
                previous_quantity AS "PreviousQuantity", proposed_quantity AS "ProposedQuantity",
                effective_net_issued AS "EffectiveNetIssued", outstanding_reserved AS "OutstandingReserved",
                review_token AS "ReviewToken", scope_reference AS "ScopeReference", reason AS "Reason",
                requested_by AS "RequestedBy", requested_at AS "RequestedAt", release_plan::text AS "ReleasePlan"
            FROM ims.job_requirement_reduction_requests
            WHERE id = {requestId} AND job_id = {jobId} AND ({requesterId}::uuid IS NULL OR requested_by = {requesterId})
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var release = JsonSerializer.Deserialize<ReductionReservationRelease[]>(row.ReleasePlan, Json)!;
        return new(row.Id, row.JobId, row.RequirementId, row.JobVersion, row.OriginalApprovedRevision, row.ApprovedRevision,
            row.RequirementVersion, row.PreviousQuantity, row.ProposedQuantity, row.EffectiveNetIssued, row.OutstandingReserved,
            row.ReviewToken, row.ScopeReference, row.Reason, row.RequestedBy, row.RequestedAt, release.Length > 0 ? release : null);
    }

    private sealed record RequestRow(Guid Id, Guid JobId, Guid RequirementId, long JobVersion, long OriginalApprovedRevision,
        long ApprovedRevision, long RequirementVersion, decimal PreviousQuantity, decimal ProposedQuantity, decimal EffectiveNetIssued,
        decimal OutstandingReserved, string ReviewToken, string ScopeReference, string Reason, Guid RequestedBy, DateTimeOffset RequestedAt,
        string ReleasePlan);

    public Task InsertAsync(JobReductionRequest row, Guid receiptId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.job_requirement_reduction_requests (
                id, job_id, requirement_id, job_version, original_approved_revision, approved_revision, requirement_version,
                previous_quantity, proposed_quantity, effective_net_issued, outstanding_reserved, review_token,
                scope_reference, reason, requested_by, requested_at, operation_receipt_id, release_plan)
            VALUES ({row.Id}, {row.JobId}, {row.RequirementId}, {row.JobVersion}, {row.OriginalApprovedRevision},
                {row.ApprovedRevision}, {row.RequirementVersion}, {row.PreviousQuantity}, {row.ProposedQuantity},
                {row.EffectiveNetIssued}, {row.OutstandingReserved}, {row.ReviewToken}, {row.ScopeReference},
                {row.Reason}, {row.RequestedBy}, {row.RequestedAt}, {receiptId}, {JsonSerializer.Serialize(row.ReleasePlan ?? [], Json)}::jsonb)
            """, ct);

    public Task<JobReductionDecision?> ReadDecisionAsync(Guid requestId, CancellationToken ct) =>
        db.Database.SqlQuery<JobReductionDecision>($"""
            SELECT actor_id AS "ActorId", recorded_at AS "RecordedAt", reason AS "Reason", approved_revision AS "ApprovedRevision"
            FROM ims.job_requirement_reduction_decisions WHERE request_id = {requestId}
            """).SingleOrDefaultAsync(ct);

    public Task InsertDecisionAsync(JobReductionRequest request, JobReductionDecision decision, Guid receiptId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.job_requirement_reduction_decisions
                (request_id, job_id, actor_id, recorded_at, reason, approved_revision, operation_receipt_id)
            VALUES ({request.Id}, {request.JobId}, {decision.ActorId}, {decision.RecordedAt},
                {decision.Reason}, {decision.ApprovedRevision}, {receiptId})
            """, ct);
}
