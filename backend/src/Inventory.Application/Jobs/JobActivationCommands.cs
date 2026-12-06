using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

/// <summary>
/// Atomic BOM approval, automatic maximum initial reservation and job activation (confirmed Q-04/Q-05, ADR-022).
/// Authenticated digital sign-off is authoritative; external sign-off reference is optional.
/// Ordinary BOM approval allows self-prepared drafts (Q04-D2) without weakening independent approval on opening/reconciliation.
/// </summary>
public sealed class JobActivationCommands(IBusinessOperations operations, IJobReservationStore store,
    IStockWriter stock, IStockReader stockRead, StaffAuthorization authorization)
{
    public const string ActionName = "ActivateJob";

    public static BusinessAction Action { get; } =
        new(ActionName, PermissionKeys.JobsActivate, JobCommands.Target, BusinessResponseScope.StandardJob,
            [PermissionKeys.JobsReserve]);

    public async Task<BusinessResult<ActivateJobResultView>> ActivateAsync(Guid key, Guid jobId,
        ActivateJobInput input, CancellationToken ct)
    {
        var access = Action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(access));
        if (jobId == Guid.Empty) return Reject(BusinessFailure.NotFound);
        if (input.ExpectedJobVersion < 0)
            return Reject(BusinessFailure.Invalid("expectedJobVersion", "Supply a nonnegative job version."));
        if (input.ExpectedRequirementRevision <= 0)
            return Reject(BusinessFailure.Invalid("expectedRequirementRevision", "Supply a positive draft requirement revision."));
        if (string.IsNullOrWhiteSpace(input.Reason) || !CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength))
            return Reject(BusinessFailure.Invalid("reason", "Enter an activation and sign-off reason of up to 1000 characters."));

        string? normalizedSignOff = null;
        if (input.SignOffReference is not null)
        {
            if (!CatalogueText.TryCreate(input.SignOffReference, Reservation.SignOffReferenceLength, out var signOff)
                || signOff.Display.Any(char.IsControl))
            {
                return Reject(BusinessFailure.Invalid("signOffReference",
                    "Omit signOffReference or pass null when no external reference applies, or enter a nonblank single-line reference of up to 128 characters."));
            }
            normalizedSignOff = signOff.Display;
        }

        if (input.Allocations.Count == 0)
            return Reject(EmptyBom());
        if (input.Allocations.Count > Job.MaximumRequirements)
            return Reject(BusinessFailure.Invalid("allocations",
                $"A job supports at most {Job.MaximumRequirements} distinct materials.", "job.requirementLimit"));

        HashSet<Guid> seen = [];
        var lines = input.Allocations.ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.RequirementId == Guid.Empty)
                return Reject(BusinessFailure.Invalid($"allocations[{i}].requirementId", "Supply a nonempty requirement UUID."));
            if (!seen.Add(line.RequirementId))
                return Reject(BusinessFailure.Invalid($"allocations[{i}].requirementId",
                    "Include each requirement exactly once in the activation allocation plan.", "job.duplicateRequirement"));
            if (line.MaterialId == Guid.Empty)
                return Reject(BusinessFailure.Invalid($"allocations[{i}].materialId", "Supply a nonempty material UUID."));
            if (line.ExpectedStockVersion < 0)
                return Reject(BusinessFailure.Invalid($"allocations[{i}].expectedStockVersion",
                    "Supply the reviewed nonnegative stock projection version."));
            if (JobReservationCommands.PositiveQuantityError(line.RequiredQuantity, QuantityLimits.MaximumPrecision,
                    $"allocations[{i}].requiredQuantity") is { } reqFailure)
                return Reject(reqFailure);
            if (!QuantityLimits.ValidThreshold(line.ProposedAllocation)
                || !QuantityLimits.FitsPrecision(line.ProposedAllocation, QuantityLimits.MaximumPrecision))
                return Reject(BusinessFailure.Invalid($"allocations[{i}].proposedAllocation",
                    "Supply a nonnegative exact proposed allocation within the supported range.", "quantity.invalid"));
            if (line.ProposedAllocation > line.RequiredQuantity)
                return Reject(JobReservationCommands.RequirementConflict($"allocations[{i}].proposedAllocation",
                    "Proposed allocation cannot exceed required quantity."));
        }

        var precisions = await stockRead.PrecisionsAsync(lines.Select(line => line.MaterialId).Distinct().ToArray(), ct);
        for (var i = 0; i < lines.Length; i++)
        {
            if (precisions.TryGetValue(lines[i].MaterialId, out var precision))
            {
                if (!QuantityLimits.FitsPrecision(lines[i].RequiredQuantity, precision))
                    return Reject(JobReservationCommands.InvalidPrecision($"allocations[{i}].requiredQuantity"));
                if (!QuantityLimits.FitsPrecision(lines[i].ProposedAllocation, precision))
                    return Reject(JobReservationCommands.InvalidPrecision($"allocations[{i}].proposedAllocation"));
            }
        }

        var normalizedReason = input.Reason.Trim();
        var canonical = new
        {
            input.ExpectedJobVersion,
            input.ExpectedRequirementRevision,
            reason = normalizedReason,
            signOffReference = normalizedSignOff,
            allocations = lines.OrderBy(line => line.RequirementId).ToArray()
        };
        var normalizedInput = new ActivateJobInput(input.ExpectedJobVersion, input.ExpectedRequirementRevision,
            normalizedReason, lines, normalizedSignOff);

        return await operations.ExecuteAsync(new BusinessOperation(key, ActionName, jobId), canonical,
            (transaction, token) => StageActivateAsync(transaction, jobId, normalizedInput, token), ct);
    }

    private async Task<BusinessResult<ActivateJobResultView>> StageActivateAsync(BusinessTransaction transaction,
        Guid jobId, ActivateJobInput input, CancellationToken ct)
    {
        var submittedMaterials = input.Allocations.Select(line => line.MaterialId);
        var discovered = await store.DiscoverJobMaterialsAsync([jobId], ct);
        var plan = new StockLockPlan(discovered.Concat(submittedMaterials), [jobId]);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } lockFailure) return Reject(lockFailure);

        var latest = await store.DiscoverJobMaterialsAsync([jobId], ct);
        if (!plan.Matches(new StockLockPlan(latest.Concat(submittedMaterials), [jobId])))
            return BusinessResult<ActivateJobResultView>.ResourcesChanged();

        var job = locked.Jobs.Single();
        var eligibility = await store.LockMaterialContextAsync(locked.Positions, ct);
        var requirements = (await store.LockRequirementsAsync([jobId], ct)).ToDictionary(row => row.Id);
        _ = await store.LockReservationsAsync([jobId], ct);

        if (job.Status != JobStatus.Draft || job.OriginalApprovedRevision is not null || job.CurrentApprovedRevision is not null)
            return Reject(new BusinessFailure(409, "job.invalidState", "Only an unapproved draft job can be activated."));
        if (job.Version != input.ExpectedJobVersion)
            return Reject(BusinessFailure.StaleVersion with { Field = "expectedJobVersion" });
        if (job.CurrentRequirementRevision != input.ExpectedRequirementRevision)
            return Reject(BusinessFailure.StaleVersion with { Field = "expectedRequirementRevision" });

        var draftLines = (await store.ReadRevisionLinesAsync(jobId, job.CurrentRequirementRevision, ct))
            .ToDictionary(line => line.RequirementId);
        if (draftLines.Count == 0)
            return Reject(EmptyBom());
        if (draftLines.Count != input.Allocations.Count)
            return Reject(StalePlan("allocations", "The allocation plan must include every requirement in the reviewed draft BOM."));

        var positions = locked.Positions.ToDictionary(position => position.MaterialId);
        var validated = new List<(ActivationAllocationLineInput PlanLine, JobRequirementRevisionLine DraftLine,
            JobRequirement Requirement, LockedMaterialEligibility Material, LockedStockPosition Position)>(input.Allocations.Count);

        for (var i = 0; i < input.Allocations.Count; i++)
        {
            var planLine = input.Allocations[i];
            if (!draftLines.TryGetValue(planLine.RequirementId, out var draftLine)
                || !requirements.TryGetValue(planLine.RequirementId, out var requirement))
            {
                return Reject(StalePlan($"allocations[{i}].requirementId",
                    "The submitted requirement does not match the current draft BOM snapshot."));
            }
            if (requirement.MaterialId != planLine.MaterialId)
                return Reject(StalePlan($"allocations[{i}].materialId",
                    "The submitted material does not match the reviewed job requirement."));
            if (draftLine.RequiredQuantity != planLine.RequiredQuantity)
                return Reject(StalePlan($"allocations[{i}].requiredQuantity",
                    "The submitted required quantity differs from the reviewed draft BOM."));

            var position = positions[requirement.MaterialId];
            var material = eligibility[requirement.MaterialId];
            // Enforce full eligibility even when proposedAllocation is zero (Q05-D3).
            if (!material.IsCatalogueActive || !material.MatchesRequirement(requirement))
                return Reject(JobReservationCommands.InactiveMaterial($"allocations[{i}].materialId"));
            if (!material.HasVerifiedOpening)
                return Reject(JobReservationCommands.OpeningRequired($"allocations[{i}].materialId"));
            if (!QuantityLimits.FitsPrecision(planLine.RequiredQuantity, requirement.QuantityPrecision))
                return Reject(JobReservationCommands.InvalidPrecision($"allocations[{i}].requiredQuantity"));
            if (!QuantityLimits.FitsPrecision(planLine.ProposedAllocation, requirement.QuantityPrecision))
                return Reject(JobReservationCommands.InvalidPrecision($"allocations[{i}].proposedAllocation"));
            if (position.State.Version != planLine.ExpectedStockVersion)
                return Reject(StalePlan($"allocations[{i}].expectedStockVersion",
                    "Stock projection changed since the allocation preview. Refresh the plan and review again."));

            if (planLine.ProposedAllocation > position.State.Available)
                return Reject(JobReservationCommands.InsufficientAvailable($"allocations[{i}].proposedAllocation"));

            // Confirmed Q05-D2: automatic maximum eligible initial allocation; reject deliberate under-allocation.
            var expectedAllocation = Reservation.ProposedInitialAllocation(draftLine.RequiredQuantity, position.State.Available);
            if (planLine.ProposedAllocation != expectedAllocation)
            {
                return Reject(StalePlan($"allocations[{i}].proposedAllocation",
                    "Initial allocation must match the full eligible available stock up to the approved requirement. Refresh and re-review the allocation plan."));
            }

            validated.Add((planLine, draftLine, requirement, material, position));
        }

        var ordered = validated.OrderBy(item => item.Requirement.MaterialId).ToArray();
        var reviewedDraftRevision = job.CurrentRequirementRevision;
        var previousJobVersion = job.Version;
        // Self-prepared drafts are permitted for ordinary BOM approval (Q04-D2).
        job.Activate(transaction.Actor.UserId, transaction.RecordedAt);
        var approvedRevision = JobRequirementRevision.Approved(job, transaction.ReceiptId, input.Reason, ordered.Length,
            input.SignOffReference);
        var copiedLines = ordered.Select(item =>
            new JobRequirementRevisionLine(approvedRevision, item.Requirement.Id, item.DraftLine.RequiredQuantity,
                item.DraftLine.RequirementVersion)).ToArray();

        await store.StageApprovedRevisionAsync(approvedRevision, copiedLines, ct);

        var positiveEffects = ordered
            .Where(item => item.PlanLine.ProposedAllocation > 0)
            .Select(item => new ReservationStockEffect(item.Requirement.MaterialId, item.PlanLine.ProposedAllocation))
            .ToArray();

        DateOnly effectiveDate;
        IReadOnlyList<PostedPosition> postedPositions = [];
        Dictionary<Guid, PostedPosition> afterByMaterial = [];
        if (positiveEffects.Length > 0)
        {
            var stage = stock.StageReservations(transaction, positiveEffects);
            if (stage.RecomputeResources) return BusinessResult<ActivateJobResultView>.ResourcesChanged();
            if (stage.Failure is { } stageFailure) return Reject(stageFailure);
            effectiveDate = stage.Staged!.EffectiveDate;
            postedPositions = stage.Staged.Positions;
            afterByMaterial = postedPositions.ToDictionary(item => item.MaterialId);
        }
        else
        {
            effectiveDate = StockBusinessDate.At(transaction.RecordedAt);
        }

        List<Reservation> createdReservations = [];
        List<ReservationEvent> createdEvents = [];
        List<ActivationLineResultView> lineResults = new(ordered.Length);
        var eventNo = 1;

        foreach (var (planLine, draftLine, requirement, material, position) in ordered)
        {
            var shortage = draftLine.RequiredQuantity - planLine.ProposedAllocation;
            if (planLine.ProposedAllocation > 0)
            {
                var after = afterByMaterial[requirement.MaterialId].After;
                var reservation = new Reservation(Guid.NewGuid(), requirement.Id, job.Id, requirement.MaterialId,
                    planLine.ProposedAllocation, requirement.QuantityPrecision, transaction.Actor.UserId, transaction.RecordedAt);
                var allocationEvent = ReservationEvent.Allocated(Guid.NewGuid(), reservation, transaction.ReceiptId,
                    eventNo++, requirement.QuantityPrecision, after.Version, effectiveDate, input.Reason);
                createdReservations.Add(reservation);
                createdEvents.Add(allocationEvent);
                lineResults.Add(new ActivationLineResultView(requirement.Id, requirement.MaterialId, requirement.BaseUnitId,
                    material.UnitSymbol, requirement.QuantityPrecision, draftLine.RequiredQuantity,
                    planLine.ProposedAllocation, shortage, reservation.Id, allocationEvent.Id,
                    after.Version, after.PhysicalVersion));
            }
            else
            {
                // Eligible zero-availability requirement: omit zero-quantity reservation/event and keep stock version unchanged (Q05-D3).
                lineResults.Add(new ActivationLineResultView(requirement.Id, requirement.MaterialId, requirement.BaseUnitId,
                    material.UnitSymbol, requirement.QuantityPrecision, draftLine.RequiredQuantity,
                    0m, shortage, null, null, position.State.Version, position.State.PhysicalVersion));
            }
        }

        if (createdReservations.Count > 0)
        {
            store.StageReservations(createdReservations, createdEvents);
        }

        var revisionViews = ordered.Select(item => new JobRequirementView(item.Requirement.Id,
            item.DraftLine.RequirementVersion, item.DraftLine.RequiredQuantity,
            item.Material.ToMaterialView(item.Requirement))).ToArray();
        var jobView = new JobView(JobSummaryView.From(job, ordered.Length),
            JobRevisionView.From(approvedRevision, revisionViews));

        var related = JobReservationCommands.BuildReferences(ordered.Select(item => item.Requirement.Id),
            createdReservations.Select(row => row.Id), createdEvents.Select(row => row.Id));
        OperationReference[] allReferences = [new(JobCommands.Target, job.Id), .. related];

        var audit = new BusinessAudit(JobCommands.Target, job.Id,
            new
            {
                status = "draft",
                version = previousJobVersion,
                reviewedDraftRevision,
                positions = postedPositions.Select(JobReservationCommands.AuditPositionBefore).ToArray()
            },
            new
            {
                status = "active",
                job.Version,
                reviewedDraftRevision,
                originalApprovedRevision = job.OriginalApprovedRevision,
                currentApprovedRevision = job.CurrentApprovedRevision,
                approvedBy = approvedRevision.ApprovedBy,
                approvedAt = approvedRevision.ApprovedAt,
                signOffReference = approvedRevision.SignOffReference,
                effectiveDate,
                allocations = lineResults.Select(item => new
                {
                    item.RequirementId,
                    item.MaterialId,
                    item.RequiredQuantity,
                    item.AllocatedQuantity,
                    item.Shortage,
                    item.ReservationId,
                    item.EventId,
                    item.PositionVersion,
                    item.PositionPhysicalVersion
                }).ToArray(),
                positions = postedPositions.Select(JobReservationCommands.AuditPositionAfter).ToArray()
            },
            input.Reason, related);

        var result = new ActivateJobResultView(jobView, reviewedDraftRevision, effectiveDate, input.Reason,
            approvedRevision.SignOffReference, approvedRevision.ApprovedBy!.Value, approvedRevision.ApprovedAt!.Value,
            lineResults, allReferences);
        return BusinessResult<ActivateJobResultView>.Change(result, audit);
    }

    private static BusinessFailure EmptyBom() =>
        new(409, "job.emptyBom", "Add at least one active, initialized material requirement before activating a job.", "allocations");

    private static BusinessFailure StalePlan(string field, string title) =>
        new(409, "job.staleAllocationPlan", title, field);

    private static BusinessResult<ActivateJobResultView> Reject(BusinessFailure failure) =>
        BusinessResult<ActivateJobResultView>.Reject(failure);
}
