using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed record CreateJobReductionInput(Guid RequirementId, long ExpectedJobVersion, long ExpectedApprovedRevision,
    long ExpectedRequirementVersion, string ReviewToken, decimal ProposedApprovedQuantity, bool ConfirmScopeRevision,
    string ScopeReference, string Reason);

public sealed record JobReductionRequest(Guid Id, Guid JobId, Guid RequirementId, long JobVersion,
    long OriginalApprovedRevision, long ApprovedRevision, long RequirementVersion, decimal PreviousQuantity,
    decimal ProposedQuantity, decimal EffectiveNetIssued, decimal OutstandingReserved, string ReviewToken,
    string ScopeReference, string Reason, Guid RequestedBy, DateTimeOffset RequestedAt);

public interface IJobReductionStore
{
    Task<JobReductionRequest?> ReadAsync(Guid jobId, Guid requestId, Guid? requesterId, CancellationToken ct);
    Task InsertAsync(JobReductionRequest request, Guid receiptId, CancellationToken ct);
}

public sealed class JobRequirementReductions(IBusinessOperations operations, IStockWriter stock,
    IJobReadinessStore readiness, IJobReductionStore reductions, StaffAuthorization authorization)
{
    public const string Create = "CreateJobRequirementReduction";
    public const string Target = "job_requirement_reduction";
    public static readonly BusinessAction CreateAction = new(Create, PermissionKeys.JobsExceptionRequest, Target,
        BusinessResponseScope.FactoryManagerJob, [PermissionKeys.JobsActivate, PermissionKeys.JobsRead]);

    private static readonly BusinessAction ReviewAccess = new("ReviewJobRequirementReduction", PermissionKeys.JobsExceptionApprove,
        Target, BusinessResponseScope.StandardJob, [PermissionKeys.DirectorDecide]);

    public AccessDecision ReadAccess => ReviewAccess.Check(authorization.Actor) == AccessDecision.Allowed
        ? AccessDecision.Allowed : CreateAction.Check(authorization.Actor);

    public Task<JobReductionRequest?> ReadAsync(Guid jobId, Guid requestId, CancellationToken ct) =>
        reductions.ReadAsync(jobId, requestId, ReviewAccess.Check(authorization.Actor) == AccessDecision.Allowed
            ? null : authorization.Actor!.UserId, ct);

    public Task<BusinessResult<JobReductionRequest>> CreateAsync(Guid jobId, Guid key, CreateJobReductionInput input, CancellationToken ct)
    {
        var access = CreateAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (input.RequirementId == Guid.Empty || input.ExpectedJobVersion < 0 || input.ExpectedApprovedRevision <= 0
            || input.ExpectedRequirementVersion < 0 || input.ReviewToken is not { Length: 64 }
            || input.ReviewToken.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return Task.FromResult(Reject(BusinessFailure.Invalid("reviewToken", "Supply the current approved requirement and job review basis.")));
        if (!JobRequirement.IsPositiveQuantity(input.ProposedApprovedQuantity)
            || !QuantityLimits.FitsPrecision(input.ProposedApprovedQuantity, QuantityLimits.MaximumPrecision))
            return Task.FromResult(Reject(BusinessFailure.Invalid("proposedApprovedQuantity", "Supply a positive quantity within the supported range.")));
        if (!input.ConfirmScopeRevision)
            return Task.FromResult(Reject(BusinessFailure.Invalid("confirmScopeRevision", "Confirm the documented change in approved scope.")));
        if (!CatalogueText.TryCreate(input.ScopeReference, Reservation.SignOffReferenceLength, out var scope)
            || !scope.Display.Any(char.IsLetterOrDigit) || scope.Display.Any(char.IsControl))
            return Task.FromResult(Reject(BusinessFailure.Invalid("scopeReference", "Supply a single-line reference to the revised scope or drawing.")));
        if (string.IsNullOrWhiteSpace(input.Reason) || !CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength)
            || !input.Reason.Any(char.IsLetterOrDigit))
            return Task.FromResult(Reject(BusinessFailure.Invalid("reason", "Supply a meaningful reason of up to 1000 characters.")));

        var normalized = input with { ScopeReference = scope.Display, Reason = input.Reason.Trim() };
        return operations.ExecuteAsync(new BusinessOperation(key, Create, jobId), normalized,
            (tx, token) => StageAsync(jobId, normalized, tx, token), ct);
    }

    private async Task<BusinessResult<JobReductionRequest>> StageAsync(Guid jobId, CreateJobReductionInput input,
        BusinessTransaction tx, CancellationToken ct)
    {
        var locked = await stock.LockAsync(new StockLockPlan([], [jobId]), ct);
        if (locked.Failure is { } failure) return Reject(failure);

        var job = locked.Jobs.Single();
        if (job.Status != JobStatus.Active || job.OriginalApprovedRevision is not long original
            || job.CurrentApprovedRevision is not long approved)
            return Reject(new BusinessFailure(409, "job.invalidReductionState", "Only an active job with an approved BOM can request a reduction."));
        if (job.Version != input.ExpectedJobVersion || approved != input.ExpectedApprovedRevision)
            return Reject(Stale);

        // Every reservation, issue, return and disposition mutation for this requirement serializes on its job.
        var facts = await readiness.ReadMaterialsAsync(job, discloseAvailability: false, ct);
        if (JobReadiness.ReviewToken(job, facts) != input.ReviewToken) return Reject(Stale);
        var line = facts.SingleOrDefault(row => row.RequirementId == input.RequirementId);
        if (line?.ApprovedQuantity is not decimal previous) return Reject(BusinessFailure.NotFound);
        if (line.RequirementVersion != input.ExpectedRequirementVersion) return Reject(Stale);
        var proposed = input.ProposedApprovedQuantity;
        if (!QuantityLimits.FitsPrecision(proposed, line.Material.QuantityPrecision))
            return Reject(BusinessFailure.Invalid("proposedApprovedQuantity", "Use the approved material precision.", "quantity.precision"));
        if (proposed >= previous)
            return Reject(BusinessFailure.Invalid("proposedApprovedQuantity", "The proposed quantity must be below the approved quantity."));
        if (line.EffectivePostIssueWaste > 0)
            return Reject(new BusinessFailure(409, "job.wasteSettlementRequired", "Unsettled waste prevents this reduction."));
        if (!JobRequirement.CoversCommitments(proposed, line.EffectiveNetIssued, line.OutstandingReserved))
            return Reject(new BusinessFailure(409, "job.reductionBelowCommitments", "The proposed quantity must cover effective issues and outstanding reservations."));

        var request = new JobReductionRequest(Guid.NewGuid(), jobId, line.RequirementId, job.Version, original, approved,
            input.ExpectedRequirementVersion, previous, proposed, line.EffectiveNetIssued, line.OutstandingReserved,
            input.ReviewToken, input.ScopeReference, input.Reason, tx.Actor.UserId, tx.RecordedAt);
        await reductions.InsertAsync(request, tx.ReceiptId, ct);
        return BusinessResult<JobReductionRequest>.Change(request, new BusinessAudit(Target, request.Id,
            new { approvedQuantity = previous, revision = approved },
            new { status = "pending", proposedQuantity = proposed, requirementId = line.RequirementId },
            "Requirement reduction requested", [new("job", jobId)]),
            $"/api/v1/jobs/{jobId}/requirement-reduction-requests/{request.Id}");
    }

    private static BusinessFailure Stale { get; } = new(409, "control.staleReview", "The job or approved requirement changed. Review fresh evidence.");
    private static BusinessResult<JobReductionRequest> Reject(BusinessFailure failure) => BusinessResult<JobReductionRequest>.Reject(failure);
}