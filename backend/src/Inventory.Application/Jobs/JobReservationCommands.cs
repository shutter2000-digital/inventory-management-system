using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed class JobReservationCommands(IBusinessOperations operations, IJobReservationStore store,
    IStockWriter stock, IStockReader stockRead, StaffAuthorization authorization)
{
    public const string Reserve = "ReserveJobStock";
    public const string Release = "ReleaseJobReservation";
    public const string Reallocate = "ReallocateJobStock";

    public static BusinessAction ReserveAction { get; } =
        new(Reserve, PermissionKeys.JobsReserve, JobCommands.Target, BusinessResponseScope.StandardJob);
    public static BusinessAction ReleaseAction { get; } =
        new(Release, PermissionKeys.JobsRelease, JobCommands.Target, BusinessResponseScope.StandardJob);
    public static BusinessAction ReallocateAction { get; } =
        new(Reallocate, PermissionKeys.JobsRelease, JobCommands.Target, BusinessResponseScope.StandardJob,
            [PermissionKeys.JobsReserve]);

    public async Task<BusinessResult<JobReservationOperationView>> ReserveAsync(Guid key, Guid jobId,
        ReserveJobStockInput input, CancellationToken ct)
    {
        var access = ReserveAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject<JobReservationOperationView>(BusinessFailure.Denied(access));
        if (jobId == Guid.Empty) return Reject<JobReservationOperationView>(BusinessFailure.NotFound);
        if (input.ExpectedJobVersion < 0)
            return Reject<JobReservationOperationView>(BusinessFailure.Invalid("expectedJobVersion", "Supply a nonnegative job version."));
        if (input.ExpectedApprovedRevision <= 0)
            return Reject<JobReservationOperationView>(BusinessFailure.Invalid("expectedApprovedRevision", "Supply a positive approved requirement revision."));
        if (!CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength))
            return Reject<JobReservationOperationView>(BusinessFailure.Invalid("reason", "Use at most 1000 characters."));
        if (input.Lines.Count is < 1 or > Reservation.MaximumLines)
            return Reject<JobReservationOperationView>(BusinessFailure.Invalid("lines", $"Supply between 1 and {Reservation.MaximumLines} reservation lines."));

        HashSet<Guid> seenRequirements = [];
        var lines = input.Lines.ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.RequirementId == Guid.Empty)
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].requirementId", "Supply a nonempty requirement UUID."));
            if (!seenRequirements.Add(line.RequirementId))
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].requirementId",
                    "Include each job requirement only once per allocation command.", "job.duplicateRequirement"));
            if (line.MaterialId == Guid.Empty)
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].materialId", "Supply a nonempty material UUID."));
            if (line.ExpectedStockVersion is < 0)
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].expectedStockVersion",
                    "Supply a nonnegative stock projection version or null."));
            if (PositiveQuantityError(line.Quantity, QuantityLimits.MaximumPrecision, $"lines[{i}].quantity") is { } quantityFailure)
                return Reject<JobReservationOperationView>(quantityFailure);
        }

        // Validate submitted decimal scale before fingerprint canonicalization strips trailing zeroes.
        var precisions = await stockRead.PrecisionsAsync(lines.Select(line => line.MaterialId).Distinct().ToArray(), ct);
        for (var i = 0; i < lines.Length; i++)
        {
            if (precisions.TryGetValue(lines[i].MaterialId, out var precision)
                && !QuantityLimits.FitsPrecision(lines[i].Quantity, precision))
            {
                return Reject<JobReservationOperationView>(InvalidPrecision($"lines[{i}].quantity"));
            }
        }

        var normalized = new ReserveJobStockInput(input.ExpectedJobVersion, input.ExpectedApprovedRevision,
            lines, NormalizeOptional(input.Reason));
        return await operations.ExecuteAsync(new BusinessOperation(key, Reserve, jobId), normalized,
            (transaction, token) => StageReserveAsync(transaction, jobId, normalized, token), ct);
    }

    public async Task<BusinessResult<JobReservationOperationView>> ReleaseAsync(Guid key, Guid jobId,
        ReleaseJobReservationInput input, CancellationToken ct)
    {
        var access = ReleaseAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject<JobReservationOperationView>(BusinessFailure.Denied(access));
        if (jobId == Guid.Empty) return Reject<JobReservationOperationView>(BusinessFailure.NotFound);
        if (input.ExpectedJobVersion < 0)
            return Reject<JobReservationOperationView>(BusinessFailure.Invalid("expectedJobVersion", "Supply a nonnegative job version."));
        if (string.IsNullOrWhiteSpace(input.Reason) || !CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength))
            return Reject<JobReservationOperationView>(BusinessFailure.Invalid("reason", "Enter a release reason of up to 1000 characters."));
        if (input.Lines.Count is < 1 or > Reservation.MaximumLines)
            return Reject<JobReservationOperationView>(BusinessFailure.Invalid("lines", $"Supply between 1 and {Reservation.MaximumLines} release lines."));

        HashSet<Guid> seenReservations = [];
        var lines = input.Lines.ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.ReservationId == Guid.Empty)
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].reservationId", "Supply a nonempty reservation UUID."));
            if (!seenReservations.Add(line.ReservationId))
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].reservationId",
                    "Include each reservation only once per release command.", "stock.duplicateReservation"));
            if (line.RequirementId == Guid.Empty)
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].requirementId", "Supply a nonempty requirement UUID."));
            if (line.MaterialId == Guid.Empty)
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].materialId", "Supply a nonempty material UUID."));
            if (line.ExpectedReservationVersion < 0)
                return Reject<JobReservationOperationView>(BusinessFailure.Invalid($"lines[{i}].expectedReservationVersion",
                    "Supply a nonnegative reservation version."));
            if (PositiveQuantityError(line.Quantity, QuantityLimits.MaximumPrecision, $"lines[{i}].quantity") is { } quantityFailure)
                return Reject<JobReservationOperationView>(quantityFailure);
        }

        var precisions = await stockRead.PrecisionsAsync(lines.Select(line => line.MaterialId).Distinct().ToArray(), ct);
        for (var i = 0; i < lines.Length; i++)
        {
            if (precisions.TryGetValue(lines[i].MaterialId, out var precision)
                && !QuantityLimits.FitsPrecision(lines[i].Quantity, precision))
            {
                return Reject<JobReservationOperationView>(InvalidPrecision($"lines[{i}].quantity"));
            }
        }

        var normalized = new ReleaseJobReservationInput(input.ExpectedJobVersion, input.Reason.Trim(), lines);
        return await operations.ExecuteAsync(new BusinessOperation(key, Release, jobId), normalized,
            (transaction, token) => StageReleaseAsync(transaction, jobId, normalized, token), ct);
    }

    public async Task<BusinessResult<JobReallocationOperationView>> ReallocateAsync(Guid key,
        ReallocateJobStockInput input, CancellationToken ct)
    {
        var access = ReallocateAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject<JobReallocationOperationView>(BusinessFailure.Denied(access));
        if (input.SourceJobId == Guid.Empty)
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("sourceJobId", "Supply a nonempty source job UUID."));
        if (input.DestinationJobId == Guid.Empty)
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("destinationJobId", "Supply a nonempty destination job UUID."));
        if (input.SourceJobId == input.DestinationJobId)
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("destinationJobId",
                "Choose two distinct active jobs for cross-job reallocation."));
        if (input.ExpectedSourceJobVersion < 0)
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("expectedSourceJobVersion",
                "Supply a nonnegative source job version."));
        if (input.ExpectedDestinationJobVersion < 0)
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("expectedDestinationJobVersion",
                "Supply a nonnegative destination job version."));
        if (input.ExpectedDestinationApprovedRevision <= 0)
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("expectedDestinationApprovedRevision",
                "Supply a positive approved requirement revision for the destination job."));
        if (string.IsNullOrWhiteSpace(input.Reason) || !CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength))
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("reason",
                "Enter a reallocation reason of up to 1000 characters."));
        if (input.Lines.Count is < 1 or > Reservation.MaximumLines)
            return Reject<JobReallocationOperationView>(BusinessFailure.Invalid("lines",
                $"Supply between 1 and {Reservation.MaximumLines} reallocation lines."));

        HashSet<Guid> seenSources = [];
        var lines = input.Lines.ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.SourceReservationId == Guid.Empty)
                return Reject<JobReallocationOperationView>(BusinessFailure.Invalid($"lines[{i}].sourceReservationId",
                    "Supply a nonempty source reservation UUID."));
            if (!seenSources.Add(line.SourceReservationId))
                return Reject<JobReallocationOperationView>(BusinessFailure.Invalid($"lines[{i}].sourceReservationId",
                    "Include each source reservation only once per reallocation command.", "stock.duplicateReservation"));
            if (line.SourceRequirementId == Guid.Empty)
                return Reject<JobReallocationOperationView>(BusinessFailure.Invalid($"lines[{i}].sourceRequirementId",
                    "Supply a nonempty source requirement UUID."));
            if (line.DestinationRequirementId == Guid.Empty)
                return Reject<JobReallocationOperationView>(BusinessFailure.Invalid($"lines[{i}].destinationRequirementId",
                    "Supply a nonempty destination requirement UUID."));
            if (line.MaterialId == Guid.Empty)
                return Reject<JobReallocationOperationView>(BusinessFailure.Invalid($"lines[{i}].materialId",
                    "Supply a nonempty material UUID."));
            if (line.ExpectedSourceReservationVersion < 0)
                return Reject<JobReallocationOperationView>(BusinessFailure.Invalid($"lines[{i}].expectedSourceReservationVersion",
                    "Supply a nonnegative source reservation version."));
            if (PositiveQuantityError(line.Quantity, QuantityLimits.MaximumPrecision, $"lines[{i}].quantity") is { } quantityFailure)
                return Reject<JobReallocationOperationView>(quantityFailure);
        }

        var precisions = await stockRead.PrecisionsAsync(lines.Select(line => line.MaterialId).Distinct().ToArray(), ct);
        for (var i = 0; i < lines.Length; i++)
        {
            if (precisions.TryGetValue(lines[i].MaterialId, out var precision)
                && !QuantityLimits.FitsPrecision(lines[i].Quantity, precision))
            {
                return Reject<JobReallocationOperationView>(InvalidPrecision($"lines[{i}].quantity"));
            }
        }

        var normalized = input with { Reason = input.Reason.Trim(), Lines = lines };
        return await operations.ExecuteAsync(new BusinessOperation(key, Reallocate, input.SourceJobId), normalized,
            (transaction, token) => StageReallocateAsync(transaction, normalized, token), ct);
    }

    private async Task<BusinessResult<JobReservationOperationView>> StageReserveAsync(BusinessTransaction transaction,
        Guid jobId, ReserveJobStockInput input, CancellationToken ct)
    {
        var submittedMaterials = input.Lines.Select(line => line.MaterialId);
        var discovered = await store.DiscoverJobMaterialsAsync([jobId], ct);
        var plan = new StockLockPlan(discovered.Concat(submittedMaterials), [jobId]);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } lockFailure) return Reject<JobReservationOperationView>(lockFailure);

        var latestPlan = new StockLockPlan((await store.DiscoverJobMaterialsAsync([jobId], ct)).Concat(submittedMaterials), [jobId]);
        if (!plan.Matches(latestPlan)) return BusinessResult<JobReservationOperationView>.ResourcesChanged();

        var job = locked.Jobs.Single();
        var eligibility = await store.LockMaterialContextAsync(locked.Positions, ct);
        var requirements = (await store.LockRequirementsAsync([jobId], ct)).ToDictionary(row => row.Id);
        var existingReservations = await store.LockReservationsAsync([jobId], ct);

        if (job.Status != JobStatus.Active || job.CurrentApprovedRevision is not long approvedRevision)
            return Reject<JobReservationOperationView>(ActiveJobRequired());
        if (job.Version != input.ExpectedJobVersion)
            return Reject<JobReservationOperationView>(BusinessFailure.StaleVersion with { Field = "expectedJobVersion" });
        if (approvedRevision != input.ExpectedApprovedRevision)
            return Reject<JobReservationOperationView>(BusinessFailure.StaleVersion with { Field = "expectedApprovedRevision" });

        var approvedLines = (await store.ReadRevisionLinesAsync(jobId, approvedRevision, ct)).ToDictionary(line => line.RequirementId);
        var netIssuedByRequirement = await store.ReadEffectiveNetIssuedByRequirementAsync([jobId], ct);
        var missingRequirements = input.Lines.Select(line => line.RequirementId)
            .Where(id => !requirements.ContainsKey(id)).Distinct().ToArray();
        var foreignRequirements = missingRequirements.Length == 0
            ? []
            : await store.FindForeignRequirementIdsAsync(missingRequirements, jobId, ct);

        var outstandingByRequirement = existingReservations
            .GroupBy(row => row.RequirementId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.RemainingQuantity));
        var positions = locked.Positions.ToDictionary(position => position.MaterialId);
        var requestedByMaterial = new Dictionary<Guid, decimal>();
        var validated = new List<(ReserveJobStockLineInput Line, JobRequirement Requirement, LockedMaterialEligibility Material, decimal UnallocatedAfter)>(input.Lines.Count);

        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            if (!requirements.TryGetValue(line.RequirementId, out var requirement))
            {
                return Reject<JobReservationOperationView>(foreignRequirements.Contains(line.RequirementId)
                    ? RequirementConflict($"lines[{i}].requirementId", "The requirement belongs to a different job.")
                    : BusinessFailure.NotFound with { Field = $"lines[{i}].requirementId" });
            }
            if (requirement.MaterialId != line.MaterialId)
                return Reject<JobReservationOperationView>(RequirementConflict($"lines[{i}].materialId",
                    "The submitted material does not match the job requirement."));
            if (!approvedLines.TryGetValue(line.RequirementId, out var approvedLine))
                return Reject<JobReservationOperationView>(RequirementConflict($"lines[{i}].requirementId",
                    "The requirement is not part of the job's current approved BOM."));

            var position = positions[line.MaterialId];
            var material = eligibility[line.MaterialId];
            if (!material.IsCatalogueActive || !material.MatchesRequirement(requirement))
                return Reject<JobReservationOperationView>(InactiveMaterial($"lines[{i}].materialId"));
            if (!material.HasVerifiedOpening)
                return Reject<JobReservationOperationView>(OpeningRequired($"lines[{i}].materialId"));
            if (PositiveQuantityError(line.Quantity, requirement.QuantityPrecision, $"lines[{i}].quantity") is { } quantityFailure)
                return Reject<JobReservationOperationView>(quantityFailure);
            if (line.ExpectedStockVersion is long expectedStock && position.State.Version != expectedStock)
                return Reject<JobReservationOperationView>(BusinessFailure.StaleVersion with { Field = $"lines[{i}].expectedStockVersion" });

            var existingNetIssued = netIssuedByRequirement.GetValueOrDefault(line.RequirementId);
            var existingOutstanding = outstandingByRequirement.GetValueOrDefault(line.RequirementId);
            var unallocated = Reservation.UnallocatedDemand(approvedLine.RequiredQuantity, existingNetIssued, existingOutstanding);
            if (line.Quantity > unallocated)
                return Reject<JobReservationOperationView>(RequirementConflict($"lines[{i}].quantity",
                    "Requested allocation exceeds the requirement's remaining unallocated approved demand."));

            var cumulative = requestedByMaterial.GetValueOrDefault(line.MaterialId) + line.Quantity;
            if (cumulative > position.State.Available)
                return Reject<JobReservationOperationView>(InsufficientAvailable($"lines[{i}].quantity"));
            requestedByMaterial[line.MaterialId] = cumulative;
            validated.Add((line, requirement, material, unallocated - line.Quantity));
        }

        var effects = validated.Select(item => new ReservationStockEffect(item.Line.MaterialId, item.Line.Quantity)).ToArray();
        var stage = stock.StageReservations(transaction, effects);
        if (stage.RecomputeResources) return BusinessResult<JobReservationOperationView>.ResourcesChanged();
        if (stage.Failure is { } stageFailure) return Reject<JobReservationOperationView>(stageFailure);

        var stagedPositions = stage.Staged!;
        var afterByMaterial = stagedPositions.Positions.ToDictionary(item => item.MaterialId);
        List<Reservation> created = new(validated.Count);
        List<ReservationEvent> events = new(validated.Count);
        List<CommittedReservationLineView> committedLines = new(validated.Count);

        for (var i = 0; i < validated.Count; i++)
        {
            var (line, requirement, material, unallocatedAfter) = validated[i];
            var after = afterByMaterial[line.MaterialId].After;
            var reservation = new Reservation(Guid.NewGuid(), requirement.Id, job.Id, requirement.MaterialId,
                line.Quantity, requirement.QuantityPrecision, transaction.Actor.UserId, transaction.RecordedAt);
            var reservationEvent = ReservationEvent.Allocated(Guid.NewGuid(), reservation, transaction.ReceiptId,
                i + 1, requirement.QuantityPrecision, after.Version, stagedPositions.EffectiveDate, input.Reason);
            created.Add(reservation);
            events.Add(reservationEvent);
            committedLines.Add(new CommittedReservationLineView(
                reservation.Id, requirement.Id, requirement.MaterialId, requirement.BaseUnitId, material.UnitSymbol,
                requirement.QuantityPrecision, reservation.AllocatedQuantity, 0m, reservation.RemainingQuantity,
                line.Quantity, reservation.Version, reservationEvent.Id, reservationEvent.EventNo,
                reservationEvent.Kind, after.Version, after.PhysicalVersion, unallocatedAfter));
        }

        store.StageReservations(created, events);
        var related = BuildReferences(validated.Select(item => item.Requirement.Id), created.Select(row => row.Id),
            events.Select(row => row.Id));
        OperationReference[] allReferences = [new(JobCommands.Target, job.Id), .. related];

        var audit = new BusinessAudit(JobCommands.Target, job.Id,
            new
            {
                job.Version,
                approvedRevision,
                positions = stagedPositions.Positions.Select(AuditPositionBefore).ToArray()
            },
            new
            {
                job.Version,
                approvedRevision,
                effectiveDate = stagedPositions.EffectiveDate,
                reservations = committedLines.Select(AuditReservationLine).ToArray(),
                positions = stagedPositions.Positions.Select(AuditPositionAfter).ToArray()
            },
            input.Reason, related);

        var view = new JobReservationOperationView(Reserve, stagedPositions.EffectiveDate, job.Id, job.Version,
            approvedRevision, input.Reason, committedLines, allReferences);
        return BusinessResult<JobReservationOperationView>.Change(view, audit, $"/api/v1/jobs/{job.Id}/reservations");
    }

    private async Task<BusinessResult<JobReservationOperationView>> StageReleaseAsync(BusinessTransaction transaction,
        Guid jobId, ReleaseJobReservationInput input, CancellationToken ct)
    {
        var reservationIds = input.Lines.Select(line => line.ReservationId).Distinct().ToArray();
        var submittedMaterials = input.Lines.Select(line => line.MaterialId);
        var discoveredMaterials = await store.DiscoverJobMaterialsAsync([jobId], ct);
        var plan = new StockLockPlan(discoveredMaterials.Concat(submittedMaterials), [jobId]);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } lockFailure) return Reject<JobReservationOperationView>(lockFailure);

        var latestMaterials = await store.DiscoverJobMaterialsAsync([jobId], ct);
        if (!plan.Matches(new StockLockPlan(latestMaterials.Concat(submittedMaterials), [jobId])))
            return BusinessResult<JobReservationOperationView>.ResourcesChanged();

        var job = locked.Jobs.Single();
        var eligibility = await store.LockMaterialContextAsync(locked.Positions, ct);
        var requirements = (await store.LockRequirementsAsync([jobId], ct)).ToDictionary(row => row.Id);
        var reservations = (await store.LockReservationsAsync([jobId], ct)).ToDictionary(row => row.Id);

        if (job.Status != JobStatus.Active || job.CurrentApprovedRevision is not long approvedRevision)
            return Reject<JobReservationOperationView>(ActiveJobRequired());
        if (job.Version != input.ExpectedJobVersion)
            return Reject<JobReservationOperationView>(BusinessFailure.StaleVersion with { Field = "expectedJobVersion" });

        var missingReservations = reservationIds.Where(id => !reservations.ContainsKey(id)).ToArray();
        var foreignReservations = missingReservations.Length == 0
            ? []
            : await store.FindForeignReservationIdsAsync(missingReservations, jobId, ct);

        var approvedLines = (await store.ReadRevisionLinesAsync(jobId, approvedRevision, ct)).ToDictionary(line => line.RequirementId);
        var netIssuedByRequirement = await store.ReadEffectiveNetIssuedByRequirementAsync([jobId], ct);
        var outstandingByRequirement = reservations.Values
            .GroupBy(row => row.RequirementId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.RemainingQuantity));

        var validated = new List<(ReleaseJobReservationLineInput Line, Reservation Reservation, JobRequirement Requirement,
            LockedMaterialEligibility Material, decimal PreviousRemaining)>(input.Lines.Count);

        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            if (!reservations.TryGetValue(line.ReservationId, out var reservation))
            {
                return Reject<JobReservationOperationView>(foreignReservations.Contains(line.ReservationId)
                    ? ReservationConflict($"lines[{i}].reservationId", "The reservation belongs to a different job.")
                    : BusinessFailure.NotFound with { Field = $"lines[{i}].reservationId" });
            }
            if (reservation.RequirementId != line.RequirementId)
                return Reject<JobReservationOperationView>(RequirementConflict($"lines[{i}].requirementId",
                    "The submitted requirement does not match the reservation."));
            if (reservation.MaterialId != line.MaterialId)
                return Reject<JobReservationOperationView>(RequirementConflict($"lines[{i}].materialId",
                    "The submitted material does not match the reservation."));
            if (reservation.Version != line.ExpectedReservationVersion)
                return Reject<JobReservationOperationView>(BusinessFailure.StaleVersion with { Field = $"lines[{i}].expectedReservationVersion" });

            var requirement = requirements[reservation.RequirementId];
            var material = eligibility[reservation.MaterialId];
            if (!material.HasVerifiedOpening)
                return Reject<JobReservationOperationView>(OpeningRequired($"lines[{i}].materialId"));
            if (PositiveQuantityError(line.Quantity, requirement.QuantityPrecision, $"lines[{i}].quantity") is { } quantityFailure)
                return Reject<JobReservationOperationView>(quantityFailure);
            if (!reservation.CanRelease(line.Quantity, requirement.QuantityPrecision))
                return Reject<JobReservationOperationView>(ReservationConflict($"lines[{i}].quantity",
                    "Requested release exceeds the remaining reservation."));

            validated.Add((line, reservation, requirement, material, reservation.RemainingQuantity));
        }

        var effects = validated.Select(item => new ReservationStockEffect(item.Reservation.MaterialId, -item.Line.Quantity)).ToArray();
        var stage = stock.StageReservations(transaction, effects);
        if (stage.RecomputeResources) return BusinessResult<JobReservationOperationView>.ResourcesChanged();
        if (stage.Failure is { } stageFailure) return Reject<JobReservationOperationView>(stageFailure);

        var stagedPositions = stage.Staged!;
        var afterByMaterial = stagedPositions.Positions.ToDictionary(item => item.MaterialId);
        List<ReservationEvent> events = new(validated.Count);
        List<CommittedReservationLineView> committedLines = new(validated.Count);

        for (var i = 0; i < validated.Count; i++)
        {
            var (line, reservation, requirement, material, previousRemaining) = validated[i];
            reservation.Release(line.Quantity, requirement.QuantityPrecision);
            outstandingByRequirement[requirement.Id] -= line.Quantity;
            var approvedQty = approvedLines.TryGetValue(requirement.Id, out var approvedLine) ? approvedLine.RequiredQuantity : 0m;
            var unallocatedAfter = Reservation.UnallocatedDemand(approvedQty, netIssuedByRequirement.GetValueOrDefault(requirement.Id),
                outstandingByRequirement[requirement.Id]);
            var after = afterByMaterial[reservation.MaterialId].After;
            var releaseEvent = ReservationEvent.Released(Guid.NewGuid(), reservation, transaction.ReceiptId,
                i + 1, line.Quantity, requirement.QuantityPrecision, after.Version,
                transaction.Actor.UserId, transaction.RecordedAt, stagedPositions.EffectiveDate, input.Reason);
            events.Add(releaseEvent);
            committedLines.Add(new CommittedReservationLineView(
                reservation.Id, requirement.Id, reservation.MaterialId, requirement.BaseUnitId, material.UnitSymbol,
                requirement.QuantityPrecision, reservation.AllocatedQuantity, previousRemaining,
                reservation.RemainingQuantity, -line.Quantity, reservation.Version,
                releaseEvent.Id, releaseEvent.EventNo, releaseEvent.Kind, after.Version, after.PhysicalVersion, unallocatedAfter));
        }

        store.StageReservations([], events);
        var related = BuildReferences(validated.Select(item => item.Requirement.Id),
            validated.Select(item => item.Reservation.Id), events.Select(row => row.Id));
        OperationReference[] allReferences = [new(JobCommands.Target, job.Id), .. related];

        var audit = new BusinessAudit(JobCommands.Target, job.Id,
            new
            {
                job.Version,
                approvedRevision,
                reservations = validated.Select(item => new
                {
                    reservationId = item.Reservation.Id,
                    requirementId = item.Requirement.Id,
                    materialId = item.Reservation.MaterialId,
                    remainingQuantity = item.PreviousRemaining,
                    version = item.Reservation.Version - 1
                }).ToArray(),
                positions = stagedPositions.Positions.Select(AuditPositionBefore).ToArray()
            },
            new
            {
                job.Version,
                approvedRevision,
                effectiveDate = stagedPositions.EffectiveDate,
                reservations = committedLines.Select(AuditReservationLine).ToArray(),
                positions = stagedPositions.Positions.Select(AuditPositionAfter).ToArray()
            },
            input.Reason, related);

        var view = new JobReservationOperationView(Release, stagedPositions.EffectiveDate, job.Id, job.Version,
            approvedRevision, input.Reason, committedLines, allReferences);
        return BusinessResult<JobReservationOperationView>.Change(view, audit);
    }

    private async Task<BusinessResult<JobReallocationOperationView>> StageReallocateAsync(BusinessTransaction transaction,
        ReallocateJobStockInput input, CancellationToken ct)
    {
        Guid[] jobIds = [input.SourceJobId, input.DestinationJobId];
        var sourceReservationIds = input.Lines.Select(line => line.SourceReservationId).Distinct().ToArray();
        var submittedMaterials = input.Lines.Select(line => line.MaterialId);
        var discovered = await store.DiscoverJobMaterialsAsync(jobIds, ct);
        var plan = new StockLockPlan(discovered.Concat(submittedMaterials), jobIds);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } lockFailure) return Reject<JobReallocationOperationView>(lockFailure);

        var latest = await store.DiscoverJobMaterialsAsync(jobIds, ct);
        if (!plan.Matches(new StockLockPlan(latest.Concat(submittedMaterials), jobIds)))
            return BusinessResult<JobReallocationOperationView>.ResourcesChanged();

        var jobsById = locked.Jobs.ToDictionary(job => job.Id);
        var sourceJob = jobsById[input.SourceJobId];
        var destinationJob = jobsById[input.DestinationJobId];
        var eligibility = await store.LockMaterialContextAsync(locked.Positions, ct);
        var sortedJobIds = plan.JobIds.ToArray();
        var requirements = (await store.LockRequirementsAsync(sortedJobIds, ct)).ToDictionary(row => row.Id);
        var reservations = (await store.LockReservationsAsync(sortedJobIds, ct)).ToDictionary(row => row.Id);

        if (sourceJob.Status != JobStatus.Active || sourceJob.CurrentApprovedRevision is not long sourceApprovedRevision)
            return Reject<JobReallocationOperationView>(new BusinessFailure(409, "job.invalidState",
                "Only an active job with approved requirements can release reservations.", "sourceJobId"));
        if (destinationJob.Status != JobStatus.Active || destinationJob.CurrentApprovedRevision is not long destApprovedRevision)
            return Reject<JobReallocationOperationView>(new BusinessFailure(409, "job.invalidState",
                "Only an active job with approved requirements can receive reallocated reservations.", "destinationJobId"));
        if (sourceJob.Version != input.ExpectedSourceJobVersion)
            return Reject<JobReallocationOperationView>(BusinessFailure.StaleVersion with { Field = "expectedSourceJobVersion" });
        if (destinationJob.Version != input.ExpectedDestinationJobVersion)
            return Reject<JobReallocationOperationView>(BusinessFailure.StaleVersion with { Field = "expectedDestinationJobVersion" });
        if (destApprovedRevision != input.ExpectedDestinationApprovedRevision)
            return Reject<JobReallocationOperationView>(BusinessFailure.StaleVersion with { Field = "expectedDestinationApprovedRevision" });

        var missingSources = sourceReservationIds
            .Where(id => !reservations.TryGetValue(id, out var row) || row.JobId != sourceJob.Id).ToArray();
        var foreignSources = missingSources.Length == 0
            ? []
            : await store.FindForeignReservationIdsAsync(missingSources, sourceJob.Id, ct);

        var missingDestReqs = input.Lines.Select(line => line.DestinationRequirementId).Distinct()
            .Where(id => !requirements.TryGetValue(id, out var row) || row.JobId != destinationJob.Id).ToArray();
        var foreignDestReqs = missingDestReqs.Length == 0
            ? []
            : await store.FindForeignRequirementIdsAsync(missingDestReqs, destinationJob.Id, ct);

        var sourceApprovedLines = (await store.ReadRevisionLinesAsync(sourceJob.Id, sourceApprovedRevision, ct))
            .ToDictionary(line => line.RequirementId);
        var destApprovedLines = (await store.ReadRevisionLinesAsync(destinationJob.Id, destApprovedRevision, ct))
            .ToDictionary(line => line.RequirementId);
        var netIssuedByRequirement = await store.ReadEffectiveNetIssuedByRequirementAsync(sortedJobIds, ct);

        var outstandingByRequirement = reservations.Values
            .GroupBy(row => row.RequirementId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.RemainingQuantity));
        var addedByDestRequirement = new Dictionary<Guid, decimal>();

        var validated = new List<(ReallocateJobStockLineInput Line, Reservation Source, JobRequirement SourceReq,
            JobRequirement DestReq, LockedMaterialEligibility Material, decimal PreviousSourceRemaining)>(input.Lines.Count);

        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            if (!reservations.TryGetValue(line.SourceReservationId, out var source) || source.JobId != sourceJob.Id)
            {
                return Reject<JobReallocationOperationView>(foreignSources.Contains(line.SourceReservationId)
                    ? ReservationConflict($"lines[{i}].sourceReservationId", "The source reservation belongs to a different job.")
                    : BusinessFailure.NotFound with { Field = $"lines[{i}].sourceReservationId" });
            }
            if (source.RequirementId != line.SourceRequirementId)
                return Reject<JobReallocationOperationView>(RequirementConflict($"lines[{i}].sourceRequirementId",
                    "The submitted source requirement does not match the source reservation."));
            if (source.MaterialId != line.MaterialId)
                return Reject<JobReallocationOperationView>(RequirementConflict($"lines[{i}].materialId",
                    "The submitted material does not match the source reservation."));
            if (source.Version != line.ExpectedSourceReservationVersion)
                return Reject<JobReallocationOperationView>(BusinessFailure.StaleVersion with { Field = $"lines[{i}].expectedSourceReservationVersion" });

            if (!requirements.TryGetValue(line.DestinationRequirementId, out var destReq) || destReq.JobId != destinationJob.Id)
            {
                return Reject<JobReallocationOperationView>(foreignDestReqs.Contains(line.DestinationRequirementId)
                    ? RequirementConflict($"lines[{i}].destinationRequirementId", "The destination requirement belongs to a different job.")
                    : BusinessFailure.NotFound with { Field = $"lines[{i}].destinationRequirementId" });
            }
            if (destReq.MaterialId != line.MaterialId)
                return Reject<JobReallocationOperationView>(RequirementConflict($"lines[{i}].destinationRequirementId",
                    "Reallocation requires matching materials on source and destination requirements."));
            if (!destApprovedLines.TryGetValue(destReq.Id, out var destApprovedLine))
                return Reject<JobReallocationOperationView>(RequirementConflict($"lines[{i}].destinationRequirementId",
                    "The destination requirement is not part of the destination job's current approved BOM."));

            var sourceReq = requirements[source.RequirementId];
            var material = eligibility[line.MaterialId];
            if (!material.IsCatalogueActive || !material.MatchesRequirement(destReq) || !material.MatchesRequirement(sourceReq))
                return Reject<JobReallocationOperationView>(InactiveMaterial($"lines[{i}].materialId"));
            if (!material.HasVerifiedOpening)
                return Reject<JobReallocationOperationView>(OpeningRequired($"lines[{i}].materialId"));
            if (PositiveQuantityError(line.Quantity, destReq.QuantityPrecision, $"lines[{i}].quantity") is { } quantityFailure)
                return Reject<JobReallocationOperationView>(quantityFailure);
            if (!source.CanRelease(line.Quantity, sourceReq.QuantityPrecision))
                return Reject<JobReallocationOperationView>(ReservationConflict($"lines[{i}].quantity",
                    "Requested reallocation exceeds the source reservation's remaining quantity."));

            var existingDestNetIssued = netIssuedByRequirement.GetValueOrDefault(destReq.Id);
            var existingDestOutstanding = outstandingByRequirement.GetValueOrDefault(destReq.Id);
            var cumulativeDest = addedByDestRequirement.GetValueOrDefault(destReq.Id) + line.Quantity;
            var destUnallocated = Reservation.UnallocatedDemand(destApprovedLine.RequiredQuantity, existingDestNetIssued, existingDestOutstanding);
            if (cumulativeDest > destUnallocated)
                return Reject<JobReallocationOperationView>(RequirementConflict($"lines[{i}].quantity",
                    "Requested reallocation exceeds the destination requirement's remaining unallocated approved demand."));

            addedByDestRequirement[destReq.Id] = cumulativeDest;
            validated.Add((line, source, sourceReq, destReq, material, source.RemainingQuantity));
        }

        // Net reservation delta per material is zero (-q then +q); StockState.Plan still advances projection version once
        // while keeping on_hand, reserved and physical_version unchanged.
        var effects = new List<ReservationStockEffect>(validated.Count * 2);
        foreach (var item in validated)
        {
            effects.Add(new ReservationStockEffect(item.Line.MaterialId, -item.Line.Quantity));
            effects.Add(new ReservationStockEffect(item.Line.MaterialId, item.Line.Quantity));
        }

        var stage = stock.StageReservations(transaction, effects);
        if (stage.RecomputeResources) return BusinessResult<JobReallocationOperationView>.ResourcesChanged();
        if (stage.Failure is { } stageFailure) return Reject<JobReallocationOperationView>(stageFailure);

        var stagedPositions = stage.Staged!;
        var afterByMaterial = stagedPositions.Positions.ToDictionary(item => item.MaterialId);
        List<Reservation> created = new(validated.Count);
        List<ReservationEvent> events = new(validated.Count * 2);
        List<CommittedReservationLineView> releasedViews = new(validated.Count);
        List<CommittedReservationLineView> allocatedViews = new(validated.Count);
        var eventNo = 1;

        foreach (var (line, source, sourceReq, destReq, material, previousSourceRemaining) in validated)
        {
            var after = afterByMaterial[line.MaterialId].After;
            source.Release(line.Quantity, sourceReq.QuantityPrecision);
            outstandingByRequirement[sourceReq.Id] -= line.Quantity;
            var sourceApprovedQty = sourceApprovedLines.TryGetValue(sourceReq.Id, out var srcLine) ? srcLine.RequiredQuantity : 0m;
            var sourceUnallocatedAfter = Reservation.UnallocatedDemand(sourceApprovedQty,
                netIssuedByRequirement.GetValueOrDefault(sourceReq.Id), outstandingByRequirement[sourceReq.Id]);

            var releaseEvent = ReservationEvent.Released(Guid.NewGuid(), source, transaction.ReceiptId,
                eventNo++, line.Quantity, sourceReq.QuantityPrecision, after.Version,
                transaction.Actor.UserId, transaction.RecordedAt, stagedPositions.EffectiveDate, input.Reason);
            events.Add(releaseEvent);
            releasedViews.Add(new CommittedReservationLineView(
                source.Id, sourceReq.Id, source.MaterialId, sourceReq.BaseUnitId, material.UnitSymbol,
                sourceReq.QuantityPrecision, source.AllocatedQuantity, previousSourceRemaining,
                source.RemainingQuantity, -line.Quantity, source.Version,
                releaseEvent.Id, releaseEvent.EventNo, releaseEvent.Kind, after.Version, after.PhysicalVersion, sourceUnallocatedAfter));

            var destination = new Reservation(Guid.NewGuid(), destReq.Id, destinationJob.Id, destReq.MaterialId,
                line.Quantity, destReq.QuantityPrecision, transaction.Actor.UserId, transaction.RecordedAt);
            created.Add(destination);
            outstandingByRequirement[destReq.Id] = outstandingByRequirement.GetValueOrDefault(destReq.Id) + line.Quantity;
            var destUnallocatedAfter = Reservation.UnallocatedDemand(destApprovedLines[destReq.Id].RequiredQuantity,
                netIssuedByRequirement.GetValueOrDefault(destReq.Id), outstandingByRequirement[destReq.Id]);

            var allocateEvent = ReservationEvent.Allocated(Guid.NewGuid(), destination, transaction.ReceiptId,
                eventNo++, destReq.QuantityPrecision, after.Version, stagedPositions.EffectiveDate, input.Reason);
            events.Add(allocateEvent);
            allocatedViews.Add(new CommittedReservationLineView(
                destination.Id, destReq.Id, destination.MaterialId, destReq.BaseUnitId, material.UnitSymbol,
                destReq.QuantityPrecision, destination.AllocatedQuantity, 0m, destination.RemainingQuantity,
                line.Quantity, destination.Version,
                allocateEvent.Id, allocateEvent.EventNo, allocateEvent.Kind, after.Version, after.PhysicalVersion, destUnallocatedAfter));
        }

        store.StageReservations(created, events);
        List<OperationReference> related = [new(JobCommands.Target, destinationJob.Id)];
        related.AddRange(BuildReferences(
            validated.SelectMany(item => new[] { item.SourceReq.Id, item.DestReq.Id }),
            validated.Select(item => item.Source.Id).Concat(created.Select(row => row.Id)),
            events.Select(row => row.Id)));
        OperationReference[] allReferences = [new(JobCommands.Target, sourceJob.Id), .. related];

        var audit = new BusinessAudit(JobCommands.Target, sourceJob.Id,
            new
            {
                sourceJobId = sourceJob.Id,
                sourceJobVersion = sourceJob.Version,
                destinationJobId = destinationJob.Id,
                destinationJobVersion = destinationJob.Version,
                destinationApprovedRevision = destApprovedRevision,
                sourceReservations = validated.Select(item => new
                {
                    reservationId = item.Source.Id,
                    requirementId = item.SourceReq.Id,
                    materialId = item.Source.MaterialId,
                    remainingQuantity = item.PreviousSourceRemaining,
                    version = item.Source.Version - 1
                }).ToArray(),
                positions = stagedPositions.Positions.Select(AuditPositionBefore).ToArray()
            },
            new
            {
                sourceJobId = sourceJob.Id,
                sourceJobVersion = sourceJob.Version,
                destinationJobId = destinationJob.Id,
                destinationJobVersion = destinationJob.Version,
                destinationApprovedRevision = destApprovedRevision,
                effectiveDate = stagedPositions.EffectiveDate,
                released = releasedViews.Select(AuditReservationLine).ToArray(),
                allocated = allocatedViews.Select(AuditReservationLine).ToArray(),
                positions = stagedPositions.Positions.Select(AuditPositionAfter).ToArray()
            },
            input.Reason, related);

        var view = new JobReallocationOperationView(Reallocate, stagedPositions.EffectiveDate,
            sourceJob.Id, sourceJob.Version, destinationJob.Id, destinationJob.Version, destApprovedRevision,
            input.Reason, releasedViews, allocatedViews, allReferences);
        return BusinessResult<JobReallocationOperationView>.Change(view, audit);
    }

    internal static OperationReference[] BuildReferences(IEnumerable<Guid> requirementIds,
        IEnumerable<Guid> reservationIds, IEnumerable<Guid> eventIds) =>
    [
        .. requirementIds.Distinct().Select(id => new OperationReference("job_requirement", id)),
        .. reservationIds.Distinct().Select(id => new OperationReference("reservation", id)),
        .. eventIds.Distinct().Select(id => new OperationReference("reservation_event", id))
    ];

    internal static object AuditPositionBefore(PostedPosition position) => new
    {
        materialId = position.MaterialId,
        onHand = position.Before.OnHand,
        reserved = position.Before.Reserved,
        available = position.Before.Available,
        physicalVersion = position.Before.PhysicalVersion,
        version = position.Before.Version
    };

    internal static object AuditPositionAfter(PostedPosition position) => new
    {
        materialId = position.MaterialId,
        onHand = position.After.OnHand,
        reserved = position.After.Reserved,
        available = position.After.Available,
        physicalVersion = position.After.PhysicalVersion,
        version = position.After.Version
    };

    internal static object AuditReservationLine(CommittedReservationLineView line) => new
    {
        line.ReservationId,
        line.RequirementId,
        line.MaterialId,
        line.AllocatedQuantity,
        line.PreviousRemainingQuantity,
        line.RemainingQuantity,
        line.DeltaQuantity,
        line.ReservationVersion,
        line.EventId,
        line.EventNo,
        eventKind = ReservationEventKinds.ToDatabaseValue(line.EventKind),
        line.PositionVersion,
        line.PositionPhysicalVersion
    };

    internal static BusinessFailure? PositiveQuantityError(decimal quantity, short precision, string field) =>
        !JobRequirement.IsPositiveQuantity(quantity)
            ? BusinessFailure.Invalid(field, "Supply an exact positive quantity within the supported range.", "quantity.invalid")
            : !QuantityLimits.FitsPrecision(quantity, precision) ? InvalidPrecision(field) : null;

    internal static BusinessFailure InvalidPrecision(string field) =>
        BusinessFailure.Invalid(field, "Use the material's configured quantity precision.", "quantity.precision");

    internal static BusinessFailure InactiveMaterial(string field) =>
        new(409, "job.materialInactive", "Choose an active material with an active category and base unit.", field);

    internal static BusinessFailure OpeningRequired(string field) =>
        new(409, "stock.openingRequired", "Establish approved opening stock before reserving or releasing material.", field);

    internal static BusinessFailure InsufficientAvailable(string field) =>
        new(409, "stock.insufficientAvailable", "Requested allocation exceeds currently available stock.", field);

    internal static BusinessFailure RequirementConflict(string field, string title) =>
        new(409, "job.requirementConflict", title, field);

    internal static BusinessFailure ReservationConflict(string field, string title) =>
        new(409, "stock.reservationConflict", title, field);

    internal static BusinessFailure ActiveJobRequired() =>
        new(409, "job.invalidState", "Only an active job with approved requirements accepts ordinary reservation operations.");

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static BusinessResult<T> Reject<T>(BusinessFailure failure) => BusinessResult<T>.Reject(failure);
}
