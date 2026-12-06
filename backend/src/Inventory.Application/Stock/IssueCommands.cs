using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Stock;

public sealed record StockIssueAllocationInput(Guid ReservationId, decimal Quantity, long ExpectedReservationVersion);

public sealed record StockIssueLineInput(
    IssueSourceMode Kind,
    Guid MaterialId,
    decimal Quantity,
    Guid? JobId = null,
    long? ExpectedJobVersion = null,
    long? ExpectedApprovedRevision = null,
    Guid? RequirementId = null,
    IReadOnlyList<StockIssueAllocationInput>? Allocations = null,
    string? Purpose = null,
    long? ExpectedStockVersion = null);

public sealed record StockIssueInput(
    DateOnly? EffectiveDate,
    string? Reference,
    string? Notes,
    IReadOnlyList<StockIssueLineInput> Lines);

public sealed record CommittedIssueLineView(
    Guid MovementId,
    int LineNo,
    IssueSourceMode Kind,
    Guid MaterialId,
    Guid BaseUnitId,
    string UnitSymbol,
    short QuantityPrecision,
    decimal IssuedQuantity,
    decimal QuantityDelta,
    long PositionPhysicalVersion,
    long PositionVersion,
    Guid? JobId,
    Guid? RequirementId,
    string? Purpose,
    decimal? RequirementEffectiveNetIssued,
    decimal? RequirementOutstandingReserved,
    decimal? RequirementRemainingUnallocated);

public sealed record CommittedIssueConsumptionView(
    Guid EventId,
    int EventNo,
    Guid ReservationId,
    Guid MovementId,
    Guid JobId,
    Guid RequirementId,
    Guid MaterialId,
    decimal ConsumedQuantity,
    decimal PreviousRemainingQuantity,
    decimal RemainingQuantity,
    long ReservationVersion,
    long PositionVersion);

public sealed record StockIssueResultView(
    Guid PostingId,
    DateOnly EffectiveDate,
    string? Reference,
    string? Notes,
    IReadOnlyList<Guid> MovementIds,
    IReadOnlyList<Guid> ReservationEventIds,
    IReadOnlyList<Guid> AffectedJobs,
    IReadOnlyList<CommittedIssueLineView> Lines,
    IReadOnlyList<CommittedIssueConsumptionView> ConsumedReservations,
    IReadOnlyList<StockBalanceView> Balances,
    IReadOnlyList<OperationReference> ResultReferences);

public sealed class IssueCommands(IBusinessOperations operations, IStockWriter stock, IStockReader stockRead,
    IJobReservationStore reservations, StaffAuthorization authorization)
{
    public const string Post = "PostStockIssue";
    public const int MaximumLines = 100;
    public const int MaximumAllocationsPerLine = 100;
    public const int ReferenceLength = 128;

    public static BusinessAction Action { get; } =
        new(Post, PermissionKeys.StockIssuePost, ReceiptCommands.PostingTarget, BusinessResponseScope.StockReceipt);

    public async Task<BusinessResult<StockIssueResultView>> PostAsync(Guid key, StockIssueInput input, CancellationToken ct)
    {
        var access = Action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(access));

        if (!CatalogueText.ValidText(input.Notes, CatalogueText.NotesLength))
            return Reject(BusinessFailure.Invalid("notes", "Use at most 1000 characters."));
        var notes = NormalizeOptional(input.Notes);

        string? reference = null;
        if (!string.IsNullOrWhiteSpace(input.Reference))
        {
            if (!CatalogueText.TryCreate(input.Reference, ReferenceLength, out var parsedRef)
                || parsedRef.Display.Any(char.IsControl))
            {
                return Reject(BusinessFailure.Invalid("reference",
                    "Supply a single-line issue reference of at most 128 characters."));
            }
            reference = parsedRef.Display;
        }

        if (input.Lines.Count is < 1 or > MaximumLines)
            return Reject(BusinessFailure.Invalid("lines", $"Supply between 1 and {MaximumLines} issue lines."));

        var hasJobLines = false;
        var normalizedLines = new StockIssueLineInput[input.Lines.Count];
        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            if (line.MaterialId == Guid.Empty)
                return Reject(BusinessFailure.Invalid($"lines[{i}].materialId", "Supply a nonempty material UUID."));
            if (line.ExpectedStockVersion is < 0)
                return Reject(BusinessFailure.Invalid($"lines[{i}].expectedStockVersion",
                    "Supply a nonnegative stock projection version or null."));
            if (JobReservationCommands.PositiveQuantityError(line.Quantity, QuantityLimits.MaximumPrecision,
                    $"lines[{i}].quantity") is { } qtyFailure)
            {
                return Reject(qtyFailure);
            }

            switch (line.Kind)
            {
                case IssueSourceMode.Reserved:
                    hasJobLines = true;
                    if (ValidateJobFields(line, i) is { } resJobFailure) return Reject(resJobFailure);
                    if (line.Purpose is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].purpose",
                            "Do not supply a non-job purpose on a reserved job issue line."));
                    if (line.Allocations is null || line.Allocations.Count is < 1 or > MaximumAllocationsPerLine)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].allocations",
                            $"Supply between 1 and {MaximumAllocationsPerLine} reservation allocations for a reserved line."));
                    HashSet<Guid> seenReservations = [];
                    var allocs = new StockIssueAllocationInput[line.Allocations.Count];
                    decimal allocationSum = 0m;
                    for (var j = 0; j < line.Allocations.Count; j++)
                    {
                        var alloc = line.Allocations[j];
                        if (alloc.ReservationId == Guid.Empty)
                            return Reject(BusinessFailure.Invalid($"lines[{i}].allocations[{j}].reservationId",
                                "Supply a nonempty reservation UUID."));
                        if (!seenReservations.Add(alloc.ReservationId))
                            return Reject(BusinessFailure.Invalid($"lines[{i}].allocations[{j}].reservationId",
                                "Include each reservation only once per reserved issue line.", "stock.duplicateReservation"));
                        if (alloc.ExpectedReservationVersion < 0)
                            return Reject(BusinessFailure.Invalid($"lines[{i}].allocations[{j}].expectedReservationVersion",
                                "Supply a nonnegative reservation version."));
                        if (JobReservationCommands.PositiveQuantityError(alloc.Quantity, QuantityLimits.MaximumPrecision,
                                $"lines[{i}].allocations[{j}].quantity") is { } allocQtyFailure)
                        {
                            return Reject(allocQtyFailure);
                        }
                        allocationSum += alloc.Quantity;
                        allocs[j] = alloc;
                    }
                    if (allocationSum != line.Quantity)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].allocations",
                            "Reservation allocation quantities must sum exactly to the line quantity.", "quantity.invalid"));
                    normalizedLines[i] = line with { Allocations = allocs, Purpose = null };
                    break;

                case IssueSourceMode.UnreservedJob:
                    hasJobLines = true;
                    if (ValidateJobFields(line, i) is { } unresJobFailure) return Reject(unresJobFailure);
                    if (line.Allocations is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].allocations",
                            "Do not supply reservation allocations on an unreserved job issue line."));
                    if (line.Purpose is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].purpose",
                            "Do not supply a non-job purpose on an unreserved job issue line."));
                    normalizedLines[i] = line with { Allocations = null, Purpose = null };
                    break;

                case IssueSourceMode.UnreservedNonJob:
                    if (line.JobId is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].jobId",
                            "Do not supply a job on a non-job issue line."));
                    if (line.ExpectedJobVersion is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].expectedJobVersion",
                            "Do not supply a job version on a non-job issue line."));
                    if (line.ExpectedApprovedRevision is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].expectedApprovedRevision",
                            "Do not supply an approved job revision on a non-job issue line."));
                    if (line.RequirementId is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].requirementId",
                            "Do not supply a job requirement on a non-job issue line."));
                    if (line.Allocations is not null)
                        return Reject(BusinessFailure.Invalid($"lines[{i}].allocations",
                            "Do not supply reservation allocations on a non-job issue line."));
                    if (string.IsNullOrWhiteSpace(line.Purpose)
                        || !CatalogueText.ValidText(line.Purpose, CatalogueText.NotesLength)
                        || !line.Purpose.Any(char.IsLetterOrDigit))
                    {
                        return Reject(BusinessFailure.Invalid($"lines[{i}].purpose",
                            "Enter an explicit non-job issue purpose of up to 1000 characters."));
                    }
                    normalizedLines[i] = line with { Purpose = line.Purpose.Trim(), Allocations = null };
                    break;

                default:
                    return Reject(BusinessFailure.Invalid($"lines[{i}].kind",
                        "Choose reserved, unreservedJob or unreservedNonJob."));
            }
        }

        if (hasJobLines && !authorization.HasPermission(PermissionKeys.JobsRead))
            return Reject(BusinessFailure.Denied(AccessDecision.Forbidden));

        // Validate submitted scale before canonical fingerprint normalization strips trailing zeroes.
        var materialIds = normalizedLines.Select(line => line.MaterialId).Distinct().ToArray();
        var precisions = await stockRead.PrecisionsAsync(materialIds, ct);
        for (var i = 0; i < normalizedLines.Length; i++)
        {
            var line = normalizedLines[i];
            if (!precisions.TryGetValue(line.MaterialId, out var precision)) continue;
            if (!QuantityLimits.FitsPrecision(line.Quantity, precision))
                return Reject(JobReservationCommands.InvalidPrecision($"lines[{i}].quantity"));
            if (line.Allocations is { } allocations)
            {
                for (var j = 0; j < allocations.Count; j++)
                {
                    if (!QuantityLimits.FitsPrecision(allocations[j].Quantity, precision))
                        return Reject(JobReservationCommands.InvalidPrecision($"lines[{i}].allocations[{j}].quantity"));
                }
            }
        }

        var normalized = new StockIssueInput(input.EffectiveDate, reference, notes, normalizedLines);
        return await operations.ExecuteAsync(new BusinessOperation(key, Post), normalized,
            (transaction, token) => StageAsync(transaction, normalized, hasJobLines, token), ct);
    }

    private async Task<BusinessResult<StockIssueResultView>> StageAsync(BusinessTransaction transaction,
        StockIssueInput input, bool hasJobLines, CancellationToken ct)
    {
        if (hasJobLines)
        {
            var jobAccess = StaffAuthorization.Check(transaction.Actor, [PermissionKeys.JobsRead]);
            if (jobAccess != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(jobAccess));
        }

        var distinctJobIds = input.Lines
            .Where(line => line.JobId.HasValue)
            .Select(line => line.JobId!.Value)
            .Distinct()
            .ToArray();
        var submittedMaterials = input.Lines.Select(line => line.MaterialId);
        var discoveredMaterials = distinctJobIds.Length == 0
            ? []
            : await reservations.DiscoverJobMaterialsAsync(distinctJobIds, ct);
        var plan = new StockLockPlan(discoveredMaterials.Concat(submittedMaterials), distinctJobIds);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } lockFailure) return Reject(lockFailure);

        if (distinctJobIds.Length > 0)
        {
            var latestMaterials = await reservations.DiscoverJobMaterialsAsync(distinctJobIds, ct);
            if (!plan.Matches(new StockLockPlan(latestMaterials.Concat(submittedMaterials), distinctJobIds)))
                return BusinessResult<StockIssueResultView>.ResourcesChanged();
        }

        var positions = locked.Positions.ToDictionary(position => position.MaterialId);
        var jobsById = locked.Jobs.ToDictionary(job => job.Id);
        var eligibility = await reservations.LockMaterialContextAsync(locked.Positions, ct);
        var sortedJobIds = plan.JobIds.ToArray();
        var requirementsById = sortedJobIds.Length == 0
            ? new Dictionary<Guid, JobRequirement>()
            : (await reservations.LockRequirementsAsync(sortedJobIds, ct)).ToDictionary(row => row.Id);
        var reservationsById = sortedJobIds.Length == 0
            ? new Dictionary<Guid, Reservation>()
            : (await reservations.LockReservationsAsync(sortedJobIds, ct)).ToDictionary(row => row.Id);
        var netIssuedByRequirement = sortedJobIds.Length == 0
            ? new Dictionary<Guid, decimal>()
            : new Dictionary<Guid, decimal>(await reservations.ReadEffectiveNetIssuedByRequirementAsync(sortedJobIds, ct));

        var approvedLinesByJob = new Dictionary<Guid, Dictionary<Guid, JobRequirementRevisionLine>>(sortedJobIds.Length);
        foreach (var jobId in sortedJobIds)
        {
            var job = jobsById[jobId];
            if (job.Status == JobStatus.Active && job.CurrentApprovedRevision is long approvedRev)
            {
                approvedLinesByJob[jobId] = (await reservations.ReadRevisionLinesAsync(jobId, approvedRev, ct))
                    .ToDictionary(row => row.RequirementId);
            }
        }

        var outstandingByRequirement = reservationsById.Values
            .GroupBy(row => row.RequirementId)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.RemainingQuantity));

        var foreignReqCache = new Dictionary<Guid, HashSet<Guid>>();
        var foreignResCache = new Dictionary<Guid, HashSet<Guid>>();
        var consumedByReservation = new Dictionary<Guid, decimal>();
        var unreservedByRequirement = new Dictionary<Guid, decimal>();
        var totalIssuedByRequirement = new Dictionary<Guid, decimal>();
        var freeStockByMaterial = new Dictionary<Guid, decimal>();
        var totalPhysicalByMaterial = new Dictionary<Guid, decimal>();
        var touchedRequirementIds = new HashSet<Guid>();
        var lineDrafts = new StockIssueLineDraft[input.Lines.Count];
        var validatedLines = new List<ValidatedLine>(input.Lines.Count);

        for (var i = 0; i < input.Lines.Count; i++)
        {
            var line = input.Lines[i];
            if (line.Kind != IssueSourceMode.UnreservedNonJob)
            {
                var checkJobId = line.JobId!.Value;
                var checkJob = jobsById[checkJobId];
                if (checkJob.Status != JobStatus.Active || checkJob.CurrentApprovedRevision is not long checkApprovedRev)
                    return Reject(new BusinessFailure(409, "job.invalidState",
                        "Only an active job with approved requirements accepts ordinary stock issues.", $"lines[{i}].jobId"));
                if (checkJob.Version != line.ExpectedJobVersion!.Value)
                    return Reject(BusinessFailure.StaleVersion with { Field = $"lines[{i}].expectedJobVersion" });
                if (checkApprovedRev != line.ExpectedApprovedRevision!.Value)
                    return Reject(BusinessFailure.StaleVersion with { Field = $"lines[{i}].expectedApprovedRevision" });
            }

            var position = positions[line.MaterialId];
            var material = eligibility[line.MaterialId];

            if (!material.IsCatalogueActive)
                return Reject(InactiveMaterial($"lines[{i}].materialId"));
            if (!material.HasVerifiedOpening)
                return Reject(new BusinessFailure(409, "stock.openingRequired",
                    "Establish approved opening stock before posting an issue.", $"lines[{i}].materialId"));
            if (JobReservationCommands.PositiveQuantityError(line.Quantity, material.QuantityPrecision,
                    $"lines[{i}].quantity") is { } qtyFailure)
            {
                return Reject(qtyFailure);
            }
            if (line.ExpectedStockVersion is long expectedStock && position.State.Version != expectedStock)
                return Reject(BusinessFailure.StaleVersion with { Field = $"lines[{i}].expectedStockVersion" });

            var nextTotalPhysical = totalPhysicalByMaterial.GetValueOrDefault(line.MaterialId) + line.Quantity;
            if (nextTotalPhysical > position.State.OnHand)
                return Reject(InsufficientAvailable($"lines[{i}].quantity"));

            if (line.Kind == IssueSourceMode.UnreservedNonJob)
            {
                var nextFree = freeStockByMaterial.GetValueOrDefault(line.MaterialId) + line.Quantity;
                if (nextFree > position.State.Available)
                    return Reject(InsufficientAvailable($"lines[{i}].quantity"));

                freeStockByMaterial[line.MaterialId] = nextFree;
                totalPhysicalByMaterial[line.MaterialId] = nextTotalPhysical;
                lineDrafts[i] = new StockIssueLineDraft(IssueSourceMode.UnreservedNonJob, line.MaterialId,
                    material.BaseUnitId, line.Quantity, NonJobPurpose: line.Purpose);
                validatedLines.Add(new ValidatedLine(line, material, null, null, []));
                continue;
            }

            var jobId = line.JobId!.Value;
            var reqId = line.RequirementId!.Value;
            if (!requirementsById.TryGetValue(reqId, out var requirement) || requirement.JobId != jobId)
            {
                var foreignReqs = await GetForeignRequirementsAsync(jobId, input.Lines, requirementsById, foreignReqCache, ct);
                return Reject(foreignReqs.Contains(reqId)
                    ? JobReservationCommands.RequirementConflict($"lines[{i}].requirementId",
                        "The requirement belongs to a different job.")
                    : BusinessFailure.NotFound with { Field = $"lines[{i}].requirementId" });
            }
            if (requirement.MaterialId != line.MaterialId)
                return Reject(JobReservationCommands.RequirementConflict($"lines[{i}].materialId",
                    "The submitted material does not match the job requirement."));
            if (!material.MatchesRequirement(requirement))
                return Reject(InactiveMaterial($"lines[{i}].materialId"));
            if (!approvedLinesByJob[jobId].TryGetValue(reqId, out var approvedLine))
                return Reject(JobReservationCommands.RequirementConflict($"lines[{i}].requirementId",
                    "The requirement is not part of the job's current approved BOM."));
            if (!QuantityLimits.FitsPrecision(line.Quantity, requirement.QuantityPrecision))
                return Reject(JobReservationCommands.InvalidPrecision($"lines[{i}].quantity"));

            if (line.Kind == IssueSourceMode.Reserved)
            {
                var allocs = line.Allocations!;
                var allocDrafts = new StockIssueAllocationDraft[allocs.Count];
                var validatedAllocs = new List<(Reservation Reservation, decimal Quantity)>(allocs.Count);
                for (var j = 0; j < allocs.Count; j++)
                {
                    var alloc = allocs[j];
                    if (!reservationsById.TryGetValue(alloc.ReservationId, out var reservation) || reservation.JobId != jobId)
                    {
                        var foreignRes = await GetForeignReservationsAsync(jobId, input.Lines, reservationsById, foreignResCache, ct);
                        return Reject(foreignRes.Contains(alloc.ReservationId)
                            ? JobReservationCommands.ReservationConflict($"lines[{i}].allocations[{j}].reservationId",
                                "The reservation belongs to a different job.")
                            : BusinessFailure.NotFound with { Field = $"lines[{i}].allocations[{j}].reservationId" });
                    }
                    if (reservation.RequirementId != reqId)
                        return Reject(JobReservationCommands.RequirementConflict($"lines[{i}].allocations[{j}].reservationId",
                            "The reservation does not belong to the submitted job requirement."));
                    if (reservation.MaterialId != line.MaterialId)
                        return Reject(JobReservationCommands.RequirementConflict($"lines[{i}].allocations[{j}].reservationId",
                            "The reservation material does not match the submitted material."));
                    if (reservation.Version != alloc.ExpectedReservationVersion)
                        return Reject(BusinessFailure.StaleVersion with
                        {
                            Field = $"lines[{i}].allocations[{j}].expectedReservationVersion"
                        });
                    if (!QuantityLimits.FitsPrecision(alloc.Quantity, requirement.QuantityPrecision))
                        return Reject(JobReservationCommands.InvalidPrecision($"lines[{i}].allocations[{j}].quantity"));

                    var cumulativeConsumed = consumedByReservation.GetValueOrDefault(reservation.Id) + alloc.Quantity;
                    if (!reservation.CanConsume(cumulativeConsumed, requirement.QuantityPrecision))
                        return Reject(JobReservationCommands.ReservationConflict($"lines[{i}].allocations[{j}].quantity",
                            "Requested issue exceeds the reservation's remaining quantity."));

                    consumedByReservation[reservation.Id] = cumulativeConsumed;
                    allocDrafts[j] = new StockIssueAllocationDraft(reservation.Id, alloc.Quantity);
                    validatedAllocs.Add((reservation, alloc.Quantity));
                }

                totalPhysicalByMaterial[line.MaterialId] = nextTotalPhysical;
                totalIssuedByRequirement[reqId] = totalIssuedByRequirement.GetValueOrDefault(reqId) + line.Quantity;
                touchedRequirementIds.Add(reqId);
                lineDrafts[i] = new StockIssueLineDraft(IssueSourceMode.Reserved, line.MaterialId,
                    requirement.BaseUnitId, line.Quantity, jobId, reqId, Allocations: allocDrafts);
                validatedLines.Add(new ValidatedLine(line, material, requirement, approvedLine, validatedAllocs));
            }
            else
            {
                var nextFree = freeStockByMaterial.GetValueOrDefault(line.MaterialId) + line.Quantity;
                if (nextFree > position.State.Available)
                    return Reject(InsufficientAvailable($"lines[{i}].quantity"));

                // Reserved issues increase net issued and decrease outstanding reservation equally, leaving U invariant.
                var initialUnallocated = Reservation.UnallocatedDemand(approvedLine.RequiredQuantity,
                    netIssuedByRequirement.GetValueOrDefault(reqId), outstandingByRequirement.GetValueOrDefault(reqId));
                var nextUnreservedForReq = unreservedByRequirement.GetValueOrDefault(reqId) + line.Quantity;
                if (nextUnreservedForReq > initialUnallocated)
                    return Reject(JobReservationCommands.RequirementConflict($"lines[{i}].quantity",
                        "Requested unreserved issue exceeds the requirement's remaining unallocated approved demand."));

                freeStockByMaterial[line.MaterialId] = nextFree;
                totalPhysicalByMaterial[line.MaterialId] = nextTotalPhysical;
                unreservedByRequirement[reqId] = nextUnreservedForReq;
                totalIssuedByRequirement[reqId] = totalIssuedByRequirement.GetValueOrDefault(reqId) + line.Quantity;
                touchedRequirementIds.Add(reqId);
                lineDrafts[i] = new StockIssueLineDraft(IssueSourceMode.UnreservedJob, line.MaterialId,
                    requirement.BaseUnitId, line.Quantity, jobId, reqId);
                validatedLines.Add(new ValidatedLine(line, material, requirement, approvedLine, []));
            }
        }

        // Snapshot before-state for audit before mutating tracked Reservation entities.
        var orderedConsumedIds = consumedByReservation.Keys.Order().ToArray();
        var reservationAuditBefore = orderedConsumedIds.Select(id =>
        {
            var row = reservationsById[id];
            return new
            {
                reservationId = row.Id,
                jobId = row.JobId,
                requirementId = row.RequirementId,
                materialId = row.MaterialId,
                remainingQuantity = row.RemainingQuantity,
                version = row.Version
            };
        }).ToArray();

        var orderedTouchedReqIds = touchedRequirementIds.Order().ToArray();
        var requirementAuditBefore = orderedTouchedReqIds.Select(reqId =>
        {
            var req = requirementsById[reqId];
            var approvedQty = approvedLinesByJob[req.JobId][reqId].RequiredQuantity;
            var issued = netIssuedByRequirement.GetValueOrDefault(reqId);
            var reserved = outstandingByRequirement.GetValueOrDefault(reqId);
            return new
            {
                jobId = req.JobId,
                requirementId = reqId,
                materialId = req.MaterialId,
                approvedQuantity = approvedQty,
                effectiveNetIssued = issued,
                outstandingReserved = reserved,
                unallocatedDemand = Reservation.UnallocatedDemand(approvedQty, issued, reserved)
            };
        }).ToArray();

        var stagedResult = stock.StageIssue(transaction, new StockIssueDraft(lineDrafts, input.EffectiveDate,
            input.Reference, input.Notes));
        if (stagedResult.RecomputeResources) return BusinessResult<StockIssueResultView>.ResourcesChanged();
        if (stagedResult.Failure is { } stageFailure) return Reject(stageFailure);
        var staged = stagedResult.Issue!;

        var runningRemaining = orderedConsumedIds.ToDictionary(id => id, id => reservationsById[id].RemainingQuantity);
        // Apply cumulative consumption once per distinct reservation so version advances by +1 once per operation.
        foreach (var resId in orderedConsumedIds)
        {
            var row = reservationsById[resId];
            var req = requirementsById[row.RequirementId];
            var consumed = consumedByReservation[resId];
            row.Consume(consumed, req.QuantityPrecision);
            outstandingByRequirement[req.Id] = outstandingByRequirement.GetValueOrDefault(req.Id) - consumed;
        }
        foreach (var (reqId, issued) in totalIssuedByRequirement)
        {
            netIssuedByRequirement[reqId] = netIssuedByRequirement.GetValueOrDefault(reqId) + issued;
        }

        List<ReservationEvent> createdEvents = [];
        List<CommittedIssueConsumptionView> consumptionViews = [];
        var committedLines = new CommittedIssueLineView[validatedLines.Count];
        var eventNo = 1;

        for (var i = 0; i < validatedLines.Count; i++)
        {
            var item = validatedLines[i];
            var movement = staged.Movements[i];
            foreach (var (reservation, qty) in item.Allocations)
            {
                var before = runningRemaining[reservation.Id];
                var after = before - qty;
                runningRemaining[reservation.Id] = after;
                var ev = ReservationEvent.Consumed(Guid.NewGuid(), reservation, transaction.ReceiptId, eventNo++,
                    movement.MovementId, qty, item.Requirement!.QuantityPrecision, movement.PositionVersion,
                    transaction.Actor.UserId, transaction.RecordedAt, staged.EffectiveDate, input.Notes);
                createdEvents.Add(ev);
                consumptionViews.Add(new CommittedIssueConsumptionView(ev.Id, ev.EventNo, reservation.Id,
                    movement.MovementId, reservation.JobId, reservation.RequirementId, reservation.MaterialId,
                    qty, before, after, reservation.Version, movement.PositionVersion));
            }

            decimal? netAfter = null;
            decimal? reservedAfter = null;
            decimal? unallocatedAfter = null;
            if (item.Requirement is { } req && item.ApprovedLine is { } approved)
            {
                netAfter = netIssuedByRequirement.GetValueOrDefault(req.Id);
                reservedAfter = outstandingByRequirement.GetValueOrDefault(req.Id);
                unallocatedAfter = Reservation.UnallocatedDemand(approved.RequiredQuantity, netAfter.Value, reservedAfter.Value);
            }

            committedLines[i] = new CommittedIssueLineView(
                movement.MovementId, movement.LineNo, item.Line.Kind, item.Material.MaterialId,
                item.Requirement?.BaseUnitId ?? item.Material.BaseUnitId, item.Material.UnitSymbol,
                item.Requirement?.QuantityPrecision ?? item.Material.QuantityPrecision,
                item.Line.Quantity, -item.Line.Quantity, movement.PhysicalVersion, movement.PositionVersion,
                item.Requirement?.JobId, item.Requirement?.Id, item.Line.Purpose,
                netAfter, reservedAfter, unallocatedAfter);
        }

        if (createdEvents.Count > 0)
        {
            reservations.StageReservations([], createdEvents);
        }

        var movementIds = staged.Movements.Select(item => item.MovementId).ToArray();
        var eventIds = createdEvents.Select(ev => ev.Id).ToArray();
        var balances = staged.Positions.Select(pos =>
            new StockBalanceView(eligibility[pos.MaterialId].ToBalanceLabels(), pos.After, transaction.RecordedAt)).ToArray();

        List<OperationReference> related = [.. movementIds.Select(id => new OperationReference("stock_movement", id))];
        related.AddRange(sortedJobIds.Select(id => new OperationReference(JobCommands.Target, id)));
        related.AddRange(orderedTouchedReqIds.Select(id => new OperationReference("job_requirement", id)));
        related.AddRange(orderedConsumedIds.Select(id => new OperationReference("reservation", id)));
        related.AddRange(eventIds.Select(id => new OperationReference("reservation_event", id)));
        OperationReference[] allReferences = [new(ReceiptCommands.PostingTarget, staged.PostingId), .. related];

        var requirementAuditAfter = orderedTouchedReqIds.Select(reqId =>
        {
            var req = requirementsById[reqId];
            var approvedQty = approvedLinesByJob[req.JobId][reqId].RequiredQuantity;
            var issued = netIssuedByRequirement.GetValueOrDefault(reqId);
            var reserved = outstandingByRequirement.GetValueOrDefault(reqId);
            return new
            {
                jobId = req.JobId,
                requirementId = reqId,
                materialId = req.MaterialId,
                approvedQuantity = approvedQty,
                effectiveNetIssued = issued,
                outstandingReserved = reserved,
                unallocatedDemand = Reservation.UnallocatedDemand(approvedQty, issued, reserved)
            };
        }).ToArray();

        var audit = new BusinessAudit(ReceiptCommands.PostingTarget, staged.PostingId,
            new
            {
                positions = staged.Positions.Select(JobReservationCommands.AuditPositionBefore).ToArray(),
                reservations = reservationAuditBefore,
                requirements = requirementAuditBefore
            },
            new
            {
                postingId = staged.PostingId,
                effectiveDate = staged.EffectiveDate,
                reference = input.Reference,
                notes = input.Notes,
                affectedJobs = sortedJobIds,
                lines = committedLines.Select(line => new
                {
                    line.MovementId,
                    line.LineNo,
                    kind = IssueSourceModes.ToApiValue(line.Kind),
                    issueSource = IssueSourceModes.ToDatabaseValue(line.Kind),
                    line.MaterialId,
                    line.BaseUnitId,
                    line.IssuedQuantity,
                    line.QuantityDelta,
                    line.PositionPhysicalVersion,
                    line.PositionVersion,
                    line.JobId,
                    line.RequirementId,
                    line.Purpose
                }).ToArray(),
                consumedReservations = consumptionViews.Select(ev => new
                {
                    ev.EventId,
                    ev.EventNo,
                    ev.ReservationId,
                    ev.MovementId,
                    ev.JobId,
                    ev.RequirementId,
                    ev.MaterialId,
                    ev.ConsumedQuantity,
                    ev.PreviousRemainingQuantity,
                    ev.RemainingQuantity,
                    ev.ReservationVersion,
                    ev.PositionVersion
                }).ToArray(),
                positions = staged.Positions.Select(JobReservationCommands.AuditPositionAfter).ToArray(),
                requirements = requirementAuditAfter
            },
            input.Notes ?? (committedLines.Length == 1 ? committedLines[0].Purpose : null),
            related);

        var view = new StockIssueResultView(staged.PostingId, staged.EffectiveDate, input.Reference, input.Notes,
            movementIds, eventIds, sortedJobIds, committedLines, consumptionViews, balances, allReferences);
        return BusinessResult<StockIssueResultView>.Change(view, audit, $"/api/v1/stock/postings/{staged.PostingId}");
    }

    private async Task<HashSet<Guid>> GetForeignRequirementsAsync(Guid jobId, IReadOnlyList<StockIssueLineInput> lines,
        Dictionary<Guid, JobRequirement> lockedRequirements, Dictionary<Guid, HashSet<Guid>> cache, CancellationToken ct)
    {
        if (cache.TryGetValue(jobId, out var cached)) return cached;
        var missing = lines
            .Where(line => line.JobId == jobId && line.RequirementId.HasValue
                && (!lockedRequirements.TryGetValue(line.RequirementId.Value, out var row) || row.JobId != jobId))
            .Select(line => line.RequirementId!.Value)
            .Distinct()
            .ToArray();
        var foreign = missing.Length == 0 ? [] : await reservations.FindForeignRequirementIdsAsync(missing, jobId, ct);
        cache[jobId] = foreign;
        return foreign;
    }

    private async Task<HashSet<Guid>> GetForeignReservationsAsync(Guid jobId, IReadOnlyList<StockIssueLineInput> lines,
        Dictionary<Guid, Reservation> lockedReservations, Dictionary<Guid, HashSet<Guid>> cache, CancellationToken ct)
    {
        if (cache.TryGetValue(jobId, out var cached)) return cached;
        var missing = lines
            .Where(line => line.JobId == jobId && line.Allocations is not null)
            .SelectMany(line => line.Allocations!)
            .Select(alloc => alloc.ReservationId)
            .Where(id => !lockedReservations.TryGetValue(id, out var row) || row.JobId != jobId)
            .Distinct()
            .ToArray();
        var foreign = missing.Length == 0 ? [] : await reservations.FindForeignReservationIdsAsync(missing, jobId, ct);
        cache[jobId] = foreign;
        return foreign;
    }

    private static BusinessFailure? ValidateJobFields(StockIssueLineInput line, int index)
    {
        if (line.JobId is not Guid jobId || jobId == Guid.Empty)
            return BusinessFailure.Invalid($"lines[{index}].jobId", "Supply a nonempty active job UUID.");
        if (line.ExpectedJobVersion is not long jobVersion || jobVersion < 0)
            return BusinessFailure.Invalid($"lines[{index}].expectedJobVersion", "Supply a nonnegative expected job version.");
        if (line.ExpectedApprovedRevision is not long approvedRev || approvedRev <= 0)
            return BusinessFailure.Invalid($"lines[{index}].expectedApprovedRevision",
                "Supply a positive expected approved requirement revision.");
        if (line.RequirementId is not Guid reqId || reqId == Guid.Empty)
            return BusinessFailure.Invalid($"lines[{index}].requirementId", "Supply a nonempty requirement UUID.");
        return null;
    }

    private static BusinessFailure InactiveMaterial(string field) =>
        new(409, "stock.materialInactive", "Choose an active material with an active category and base unit.", field);

    private static BusinessFailure InsufficientAvailable(string field) =>
        new(409, "stock.insufficientAvailable", "Requested issue exceeds available usable stock.", field);

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static BusinessResult<StockIssueResultView> Reject(BusinessFailure failure) =>
        BusinessResult<StockIssueResultView>.Reject(failure);

    private sealed record ValidatedLine(
        StockIssueLineInput Line,
        LockedMaterialEligibility Material,
        JobRequirement? Requirement,
        JobRequirementRevisionLine? ApprovedLine,
        List<(Reservation Reservation, decimal Quantity)> Allocations);
}
