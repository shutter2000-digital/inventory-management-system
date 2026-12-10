using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed record ReductionReservationRelease(Guid ReservationId, decimal Quantity, long ExpectedReservationVersion);

public sealed record CreateJobReductionInput(Guid RequirementId, long ExpectedJobVersion, long ExpectedApprovedRevision,
    long ExpectedRequirementVersion, string ReviewToken, decimal ProposedApprovedQuantity, bool ConfirmScopeRevision,
    string ScopeReference, string Reason, IReadOnlyList<ReductionReservationRelease>? ReleasePlan = null);

public sealed record JobReductionRequest(Guid Id, Guid JobId, Guid RequirementId, long JobVersion,
    long OriginalApprovedRevision, long ApprovedRevision, long RequirementVersion, decimal PreviousQuantity,
    decimal ProposedQuantity, decimal EffectiveNetIssued, decimal OutstandingReserved, string ReviewToken,
    string ScopeReference, string Reason, Guid RequestedBy, DateTimeOffset RequestedAt, IReadOnlyList<ReductionReservationRelease>? ReleasePlan = null);

public sealed record JobReductionDecision(Guid ActorId, DateTimeOffset RecordedAt, string Reason, long? ApprovedRevision);

public sealed record JobReductionReview(JobReductionRequest Request, JobReductionDecision? Decision,
    string? ReviewToken = null, string? ApprovalBlocker = null);

public interface IJobReductionStore
{
    Task<JobReductionRequest?> ReadAsync(Guid jobId, Guid requestId, Guid? requesterId, CancellationToken ct);
    Task InsertAsync(JobReductionRequest request, Guid receiptId, CancellationToken ct);
    Task<JobReductionDecision?> ReadDecisionAsync(Guid requestId, CancellationToken ct);
    Task InsertDecisionAsync(JobReductionRequest request, JobReductionDecision decision, Guid receiptId, CancellationToken ct);
}

public sealed class JobRequirementReductions(IBusinessOperations operations, IStockWriter stock,
    IJobReadinessStore readiness, IJobReductionStore reductions, IJobReservationStore reservations, StaffAuthorization authorization)
{
    public const string Create = "CreateJobRequirementReduction";
    public const string Target = "job_requirement_reduction";
    public static readonly BusinessAction CreateAction = new(Create, PermissionKeys.JobsExceptionRequest, Target,
        BusinessResponseScope.FactoryManagerJob, [PermissionKeys.JobsActivate, PermissionKeys.JobsRead]);

    public const string Approve = "ApproveJobRequirementReduction";
    public const string RejectDecision = "RejectJobRequirementReduction";
    public static readonly BusinessAction ApproveAction = new(Approve, PermissionKeys.JobsExceptionApprove,
        JobCommands.Target, BusinessResponseScope.StandardJob, [PermissionKeys.DirectorDecide, PermissionKeys.JobsRead]);
    public static readonly BusinessAction RejectAction = ApproveAction with { Name = RejectDecision };

    public AccessDecision ReadAccess => ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed
        ? AccessDecision.Allowed : CreateAction.Check(authorization.Actor);

    public async Task<JobReductionReview?> ReadAsync(Guid jobId, Guid requestId, CancellationToken ct)
    {
        var reviewer = ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed;
        var actor = authorization.Actor!;
        var request = await reductions.ReadAsync(jobId, requestId, reviewer ? null : actor.UserId, ct);
        if (request is null) return null;
        var decision = await reductions.ReadDecisionAsync(requestId, ct);
        if (decision is not null || !reviewer || request.RequestedBy == actor.UserId) return new(request, decision);

        var latest = await readiness.ReadAsync(jobId, discloseAvailability: false, ct);
        if (latest is null || !HasCurrentBasis(request, latest.Job, latest.Materials))
            return new(request, null, ApprovalBlocker: Stale.Code);
        if (request.ReleasePlan is { Count: > 0 } && !authorization.HasPermission(PermissionKeys.JobsRelease))
            return new(request, null, ApprovalBlocker: "job.releaseApprovalRequired");
        return new(request, null, DecisionToken(request, actor.UserId));
    }

    public Task<BusinessResult<JobReductionReview>> DecideAsync(Guid jobId, Guid requestId, Guid key, string reason,
        string? proof, bool approve, CancellationToken ct)
    {
        var action = approve ? ApproveAction : RejectAction;
        var access = action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed)
            return Task.FromResult(BusinessResult<JobReductionReview>.Reject(BusinessFailure.Denied(access)));
        if (!Meaningful(reason))
            return Task.FromResult(BusinessResult<JobReductionReview>.Reject(
                BusinessFailure.Invalid("reason", "Supply a meaningful decision reason of up to 1000 characters.")));
        if (approve && !ValidToken(proof))
            return Task.FromResult(BusinessResult<JobReductionReview>.Reject(
                BusinessFailure.Invalid("reviewToken", "Supply the current Director review token.")));

        var normalizedReason = reason.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, action.Name, jobId), new { requestId, normalizedReason, proof },
            (tx, token) => StageDecisionAsync(jobId, requestId, normalizedReason, proof, approve, tx, token), ct);
    }

    private async Task<BusinessResult<JobReductionReview>> StageDecisionAsync(Guid jobId, Guid requestId, string reason,
        string? proof, bool approve, BusinessTransaction tx, CancellationToken ct)
    {
        var request = await reductions.ReadAsync(jobId, requestId, null, ct);
        if (request is null) return BusinessResult<JobReductionReview>.Reject(BusinessFailure.NotFound);
        var releases = request.ReleasePlan ?? [];
        var releaseStock = approve && releases.Count > 0;
        Guid[] jobIds = [jobId];
        var lockPlan = new StockLockPlan(releaseStock ? await reservations.DiscoverJobMaterialsAsync(jobIds, ct) : [], jobIds);
        var locked = await stock.LockAsync(lockPlan, ct);
        if (locked.Failure is { } failure) return BusinessResult<JobReductionReview>.Reject(failure);
        if (releaseStock && !lockPlan.Matches(new StockLockPlan(await reservations.DiscoverJobMaterialsAsync(jobIds, ct), jobIds)))
            return BusinessResult<JobReductionReview>.ResourcesChanged();
        var job = locked.Jobs.Single();

        var access = IndependentApproval.Check(tx.Actor, ApprovalKind.JobException, request.RequestedBy);
        if (access != AccessDecision.Allowed) return BusinessResult<JobReductionReview>.Reject(BusinessFailure.Denied(access));
        if (await reductions.ReadDecisionAsync(requestId, ct) is not null)
            return BusinessResult<JobReductionReview>.Reject(new(409, "job.reductionAlreadyDecided", "This request already has a decision."));

        long? approvedRevision = null;
        IReadOnlyList<ReservationEvent> events = [];
        IReadOnlyList<PostedPosition> positions = [];
        if (approve)
        {
            var facts = await readiness.ReadMaterialsAsync(job, discloseAvailability: false, ct);
            if (!HasCurrentBasis(request, job, facts) || proof != DecisionToken(request, tx.Actor.UserId))
                return BusinessResult<JobReductionReview>.Reject(Stale);
            if (releaseStock)
            {
                var releaseAccess = StaffAuthorization.Check(tx.Actor, [PermissionKeys.JobsRelease]);
                if (releaseAccess != AccessDecision.Allowed)
                    return BusinessResult<JobReductionReview>.Reject(BusinessFailure.Denied(releaseAccess));
                var line = facts.Single(row => row.RequirementId == request.RequirementId);
                var owned = await reservations.LockReservationsAsync(jobIds, ct);
                if (!HasExactReleases(line, request.ProposedQuantity, releases, owned))
                    return BusinessResult<JobReductionReview>.Reject(Stale);
                var staged = stock.StageReservations(tx, releases.Select(row =>
                    new ReservationStockEffect(line.Material.MaterialId, -row.Quantity)).ToArray());
                if (staged.RecomputeResources) return BusinessResult<JobReductionReview>.ResourcesChanged();
                if (staged.Failure is { } stageFailure) return BusinessResult<JobReductionReview>.Reject(stageFailure);
                positions = staged.Staged!.Positions;
                var positionVersion = positions.Single().After.Version;
                var byId = owned.ToDictionary(row => row.Id);
                var effectiveDate = StockBusinessDate.At(tx.RecordedAt);
                events = releases.Select((release, index) =>
                {
                    var reservation = byId[release.ReservationId];
                    reservation.Release(release.Quantity, line.Material.QuantityPrecision);
                    return ReservationEvent.Released(Guid.NewGuid(), reservation, tx.ReceiptId, index + 1, release.Quantity,
                        line.Material.QuantityPrecision, positionVersion, tx.Actor.UserId, tx.RecordedAt, effectiveDate,
                        "Unused allocation released by approved BOM reduction");
                }).ToArray();
                reservations.StageReservations([], events);
            }
            approvedRevision = checked(job.CurrentRequirementRevision + 1);
        }

        var decision = new JobReductionDecision(tx.Actor.UserId, tx.RecordedAt, reason, approvedRevision);
        await reductions.InsertDecisionAsync(request, decision, tx.ReceiptId, ct);

        var status = approve ? "approved" : "rejected";
        var before = new { requestId, status = "pending", request.RequirementId, revision = job.CurrentApprovedRevision,
            Positions = positions.Select(row => new { row.MaterialId, State = row.Before }).ToArray() };
        var after = new { requestId, status, request.RequirementId,
            revision = approvedRevision ?? job.CurrentApprovedRevision, quantity = approve ? (decimal?)request.ProposedQuantity : null,
            Releases = events.Select(row => new { row.Id, row.ReservationId, row.Quantity }).ToArray(),
            Positions = positions.Select(row => new { row.MaterialId, State = row.After }).ToArray() };
        return BusinessResult<JobReductionReview>.Change(new(request, decision),
            new BusinessAudit(JobCommands.Target, jobId, before, after, $"Requirement reduction {status}",
                [new(Target, requestId), .. events.Select(row => new OperationReference("reservation_event", row.Id))]));
    }

    private static bool HasCurrentBasis(JobReductionRequest request, Job job, IReadOnlyList<JobMaterialFacts> facts) =>
        job.Status == JobStatus.Active && job.Version == request.JobVersion
        && job.OriginalApprovedRevision == request.OriginalApprovedRevision && job.CurrentApprovedRevision == request.ApprovedRevision
        && JobReadiness.ReviewToken(job, facts) == request.ReviewToken;

    private static string DecisionToken(JobReductionRequest request, Guid reviewerId) =>
        OperationFingerprint.Compute("ReviewJobRequirementReduction", request.Id, new { reviewerId, request.ReviewToken });

    private static bool ValidToken(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool Meaningful(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) && CatalogueText.ValidText(reason, CatalogueText.NotesLength) && reason.Any(char.IsLetterOrDigit);

    public Task<BusinessResult<JobReductionRequest>> CreateAsync(Guid jobId, Guid key, CreateJobReductionInput input, CancellationToken ct)
    {
        var access = CreateAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (input.RequirementId == Guid.Empty || input.ExpectedJobVersion < 0 || input.ExpectedApprovedRevision <= 0
            || input.ExpectedRequirementVersion < 0 || !ValidToken(input.ReviewToken))
            return Task.FromResult(Reject(BusinessFailure.Invalid("reviewToken", "Supply the current approved requirement and job review basis.")));
        if (!JobRequirement.IsPositiveQuantity(input.ProposedApprovedQuantity)
            || !QuantityLimits.FitsPrecision(input.ProposedApprovedQuantity, QuantityLimits.MaximumPrecision))
            return Task.FromResult(Reject(BusinessFailure.Invalid("proposedApprovedQuantity", "Supply a positive quantity within the supported range.")));
        if (!input.ConfirmScopeRevision)
            return Task.FromResult(Reject(BusinessFailure.Invalid("confirmScopeRevision", "Confirm the documented change in approved scope.")));
        if (!CatalogueText.TryCreate(input.ScopeReference, Reservation.SignOffReferenceLength, out var scope)
            || !scope.Display.Any(char.IsLetterOrDigit) || scope.Display.Any(char.IsControl))
            return Task.FromResult(Reject(BusinessFailure.Invalid("scopeReference", "Supply a single-line reference to the revised scope or drawing.")));
        if (!Meaningful(input.Reason))
            return Task.FromResult(Reject(BusinessFailure.Invalid("reason", "Supply a meaningful reason of up to 1000 characters.")));

        var release = input.ReleasePlan ?? [];
        if (release.Count > Reservation.MaximumLines || release.Any(row => row is null || row.ReservationId == Guid.Empty
            || row.ExpectedReservationVersion < 0 || row.Quantity <= 0 || row.Quantity > QuantityLimits.Maximum)
            || release.Select(row => row.ReservationId).Distinct().Count() != release.Count)
            return Task.FromResult(Reject(BusinessFailure.Invalid("releasePlan", "Supply a unique reservation, positive quantity and current version for each release.")));
        if (release.Count > 0 && !authorization.HasPermission(PermissionKeys.JobsRelease))
            return Task.FromResult(Reject(BusinessFailure.Denied(AccessDecision.Forbidden)));

        var normalized = input with { ScopeReference = scope.Display, Reason = input.Reason.Trim(),
            ReleasePlan = release.Count > 0 ? release.OrderBy(row => row.ReservationId).ToArray() : null };
        // The original no-release request shape remains replayable with its original key.
        object payload = normalized.ReleasePlan is null
            ? new { normalized.RequirementId, normalized.ExpectedJobVersion, normalized.ExpectedApprovedRevision,
                normalized.ExpectedRequirementVersion, normalized.ReviewToken, normalized.ProposedApprovedQuantity,
                normalized.ConfirmScopeRevision, normalized.ScopeReference, normalized.Reason }
            : normalized;
        return operations.ExecuteAsync(new BusinessOperation(key, Create, jobId), payload,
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
        if (line.EffectivePostIssueWaste > 0 || line.ExecutedOverrun > 0)
            return Reject(new BusinessFailure(409, "job.wasteSettlementRequired", "Recorded waste or issued overrun prevents this reduction."));
        var release = input.ReleasePlan ?? [];
        var owned = release.Count > 0 ? await reservations.LockReservationsAsync([jobId], ct) : [];
        if (!HasExactReleases(line, proposed, release, owned))
            return Reject(new BusinessFailure(409, "job.reductionBelowCommitments",
                "The quantity must cover effective issues. Bind each exact unused reservation release required by the proposed reduction.", "releasePlan"));

        var request = new JobReductionRequest(Guid.NewGuid(), jobId, line.RequirementId, job.Version, original, approved,
            input.ExpectedRequirementVersion, previous, proposed, line.EffectiveNetIssued, line.OutstandingReserved,
            input.ReviewToken, input.ScopeReference, input.Reason, tx.Actor.UserId, tx.RecordedAt, input.ReleasePlan);
        await reductions.InsertAsync(request, tx.ReceiptId, ct);
        return BusinessResult<JobReductionRequest>.Change(request, new BusinessAudit(Target, request.Id,
            new { approvedQuantity = previous, revision = approved },
            new { status = "pending", proposedQuantity = proposed, requirementId = line.RequirementId, input.ReleasePlan },
            "Requirement reduction requested", [new("job", jobId)]),
            $"/api/v1/jobs/{jobId}/requirement-reduction-requests/{request.Id}");
    }

    private static bool HasExactReleases(JobMaterialFacts line, decimal proposed,
        IReadOnlyList<ReductionReservationRelease> release, IReadOnlyList<Reservation> owned)
    {
        if (proposed < line.EffectiveNetIssued) return false;
        var required = Math.Max(0m, line.EffectiveNetIssued + line.OutstandingReserved - proposed);
        if (release.Sum(row => row.Quantity) != required) return false;
        var byId = owned.ToDictionary(row => row.Id);
        return release.All(row => byId.TryGetValue(row.ReservationId, out var reservation)
            && reservation.RequirementId == line.RequirementId && reservation.Version == row.ExpectedReservationVersion
            && reservation.CanRelease(row.Quantity, line.Material.QuantityPrecision));
    }

    private static BusinessFailure Stale { get; } = new(409, "control.staleReview", "The job or approved requirement changed. Review fresh evidence.");
    private static BusinessResult<JobReductionRequest> Reject(BusinessFailure failure) => BusinessResult<JobReductionRequest>.Reject(failure);
}