using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed record CloseJobInput(long ExpectedJobVersion, long? ExpectedApprovedRevision, string ReviewToken,
    string Reason, JobHandoverConfirmation? Confirmation = null);

public sealed record ClosureReleaseView(Guid ReservationId, Guid RequirementId, Guid MaterialId, Guid BaseUnitId,
    string UnitSymbol, short QuantityPrecision, decimal ReleasedQuantity, long ReservationVersion, Guid EventId, int EventNo);

public sealed record JobClosureResultView(JobClosureEvidenceView Closure, IReadOnlyList<ClosureReleaseView> ReleasedReservations,
    IReadOnlyList<OperationReference> ResultReferences);

public sealed class JobClosureCommands(IBusinessOperations operations, IStockWriter stock, IJobReservationStore reservations,
    IJobReadinessStore readiness, StaffAuthorization authorization)
{
    public const string Complete = "CompleteJob";
    public const string Cancel = "CancelJob";
    public const string ReviewTokenPattern = "^[0-9a-f]{64}$";
    public const int HandoverReferenceLength = 128;

    public static BusinessAction CompleteAction { get; } =
        new(Complete, PermissionKeys.JobsClose, JobCommands.Target, BusinessResponseScope.StandardJob);
    public static BusinessAction CancelAction { get; } =
        new(Cancel, PermissionKeys.JobsClose, JobCommands.Target, BusinessResponseScope.StandardJob);

    public Task<BusinessResult<JobClosureResultView>> CompleteAsync(Guid id, Guid key, CloseJobInput input, CancellationToken ct) =>
        CloseAsync(id, key, input, JobStatus.Completed, CompleteAction, ct);

    public Task<BusinessResult<JobClosureResultView>> CancelAsync(Guid id, Guid key, CloseJobInput input, CancellationToken ct) =>
        CloseAsync(id, key, input, JobStatus.Cancelled, CancelAction, ct);

    private async Task<BusinessResult<JobClosureResultView>> CloseAsync(Guid id, Guid key, CloseJobInput input,
        JobStatus outcome, BusinessAction action, CancellationToken ct)
    {
        var access = action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(access));
        if (input.ExpectedJobVersion < 0)
            return Reject(BusinessFailure.Invalid("expectedJobVersion", "Use a nonnegative job version."));
        if (input.ExpectedApprovedRevision is <= 0)
            return Reject(BusinessFailure.Invalid("expectedApprovedRevision", "Use a positive approved revision when one exists."));
        if (input.ReviewToken is not { Length: 64 } || input.ReviewToken.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            return Reject(BusinessFailure.Invalid("reviewToken", "Send the review token from the current job readiness."));
        if (!Meaningful(input.Reason))
            return Reject(BusinessFailure.Invalid("reason", "Enter a meaningful closure reason of up to 1000 characters."));

        JobHandoverConfirmation? confirmation = null;
        if (outcome == JobStatus.Completed)
        {
            if (input.Confirmation is not { } submitted)
                return Reject(BusinessFailure.Invalid("installationConfirmed", "Confirm installation, handover and material reconciliation."));
            if (!submitted.InstallationConfirmed)
                return Reject(BusinessFailure.Invalid("installationConfirmed", "Confirm installation is complete."));
            if (!submitted.CustomerHandoverConfirmed)
                return Reject(BusinessFailure.Invalid("customerHandoverConfirmed", "Confirm the customer handover occurred."));
            if (!submitted.MaterialReconciliationConfirmed)
                return Reject(BusinessFailure.Invalid("materialReconciliationConfirmed", "Confirm review of material usage and dispositions."));
            if (!Meaningful(submitted.SupervisorConfirmation))
                return Reject(BusinessFailure.Invalid("supervisorConfirmation",
                    "Record the supervisor's actual confirmation in up to 1000 characters."));

            string? externalReference = null;
            if (!string.IsNullOrWhiteSpace(submitted.ExternalHandoverReference))
            {
                if (!CatalogueText.TryCreate(submitted.ExternalHandoverReference, HandoverReferenceLength, out var parsed)
                    || parsed.Display.Any(char.IsControl))
                {
                    return Reject(BusinessFailure.Invalid("externalHandoverReference",
                        "Use a single-line external reference of up to 128 characters when one exists."));
                }
                externalReference = parsed.Display;
            }
            confirmation = submitted with { SupervisorConfirmation = submitted.SupervisorConfirmation.Trim(),
                ExternalHandoverReference = externalReference };
        }
        else if (input.Confirmation is not null)
        {
            return Reject(BusinessFailure.Invalid("confirmation", "Submit handover confirmation only for completion."));
        }

        var normalized = input with { Reason = input.Reason.Trim(), Confirmation = confirmation };
        return await operations.ExecuteAsync(new BusinessOperation(key, action.Name, id), normalized,
            (transaction, token) => StageAsync(id, normalized, outcome, transaction, token), ct);
    }

    internal Task<BusinessResult<JobClosureResultView>> StageExceptionalAsync(Guid id, CloseJobInput input, JobStatus outcome,
        BusinessTransaction transaction, Guid requestId,
        Func<Job, IReadOnlyList<JobMaterialFacts>, IReadOnlyList<Reservation>, CancellationToken, Task<BusinessFailure?>> verify, CancellationToken ct) =>
        StageAsync(id, input, outcome, transaction, ct, requestId, verify);

    private async Task<BusinessResult<JobClosureResultView>> StageAsync(Guid id, CloseJobInput input, JobStatus outcome,
        BusinessTransaction transaction, CancellationToken ct, Guid? exceptionalRequestId = null,
        Func<Job, IReadOnlyList<JobMaterialFacts>, IReadOnlyList<Reservation>, CancellationToken, Task<BusinessFailure?>>? verify = null)
    {
        Guid[] jobIds = [id];
        var plan = new StockLockPlan(await reservations.DiscoverJobMaterialsAsync(jobIds, ct), jobIds);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } failure) return Reject(failure);
        if (!plan.Matches(new StockLockPlan(await reservations.DiscoverJobMaterialsAsync(jobIds, ct), jobIds)))
            return BusinessResult<JobClosureResultView>.ResourcesChanged();

        var job = locked.Jobs.Single();
        if (!job.CanCloseAs(outcome))
            return Reject(new BusinessFailure(409, "job.invalidClosureState", "The job lifecycle does not allow this closure."));
        if (job.Version != input.ExpectedJobVersion || job.CurrentApprovedRevision != input.ExpectedApprovedRevision)
            return Reject(StaleReview);

        var context = await reservations.LockMaterialContextAsync(locked.Positions, ct);
        var requirements = (await reservations.LockRequirementsAsync(jobIds, ct)).ToDictionary(row => row.Id);
        var owned = await reservations.LockReservationsAsync(jobIds, ct);
        var materialFacts = await readiness.ReadMaterialsAsync(job, discloseAvailability: false, ct);
        if (JobReadiness.ReviewToken(job, materialFacts) != input.ReviewToken)
            return Reject(StaleReview);
        if (verify is not null)
        {
            if (await verify(job, materialFacts, owned, ct) is { } invalid) return Reject(invalid);
        }
        else if (JobReadiness.ClosureBlocker(job, outcome, materialFacts) is { } blocker)
        {
            return Reject(new BusinessFailure(409, blocker, blocker == "job.wasteSettlementRequired"
                ? "Recorded waste or an outstanding overrun requires an authorized exceptional settlement before this job can close."
                : outcome == JobStatus.Completed
                    ? "Ordinary completion requires reconciled net issues equal to the approved BOM."
                    : "Ordinary cancellation requires all issued stock to be reconciled through verified returns."));
        }

        var outstanding = owned.Where(row => row.IsOutstanding).OrderBy(row => row.Id).ToArray();
        foreach (var row in outstanding)
        {
            if (!row.CanRelease(row.RemainingQuantity, requirements[row.RequirementId].QuantityPrecision))
                return Reject(new BusinessFailure(409, "job.closureReconciliation", "A remaining reservation cannot be released."));
        }

        var effectiveDate = StockBusinessDate.At(transaction.RecordedAt);
        var evidence = new JobClosureEvidenceView(Guid.NewGuid(), job.Id, job.Status, outcome, job.Version,
            checked(job.Version + 1), job.CurrentApprovedRevision, transaction.Actor.UserId, transaction.RecordedAt,
            effectiveDate, input.Reason, input.Confirmation, input.ReviewToken,
            materialFacts.Select(item => item.ToClosureMaterial()).ToArray());

        // Evidence is inserted while the job and reservations still reflect the reviewed state.
        await readiness.StageClosureEvidenceAsync(evidence, transaction, ct);

        IReadOnlyList<PostedPosition> positions = [];
        if (outstanding.Length > 0)
        {
            var staged = stock.StageReservations(transaction, outstanding.Select(row =>
                new ReservationStockEffect(row.MaterialId, -row.RemainingQuantity)).ToArray());
            if (staged.RecomputeResources) return BusinessResult<JobClosureResultView>.ResourcesChanged();
            if (staged.Failure is { } stageFailure) return Reject(stageFailure);
            positions = staged.Staged!.Positions;
        }

        var newPositions = positions.ToDictionary(row => row.MaterialId, row => row.After);
        var events = new ReservationEvent[outstanding.Length];
        var released = new ClosureReleaseView[outstanding.Length];
        var releaseReason = outcome == JobStatus.Completed
            ? "Unused reservation released by job completion"
            : "Unused reservation released by job cancellation";
        for (var i = 0; i < outstanding.Length; i++)
        {
            var row = outstanding[i];
            var basis = requirements[row.RequirementId];
            var quantity = row.RemainingQuantity;
            row.Release(quantity, basis.QuantityPrecision);
            var releasedEvent = ReservationEvent.Released(Guid.NewGuid(), row, transaction.ReceiptId, i + 1,
                quantity, basis.QuantityPrecision, newPositions[row.MaterialId].Version, transaction.Actor.UserId,
                transaction.RecordedAt, effectiveDate, releaseReason);
            events[i] = releasedEvent;
            released[i] = new ClosureReleaseView(row.Id, row.RequirementId, row.MaterialId, basis.BaseUnitId,
                context[row.MaterialId].UnitSymbol, basis.QuantityPrecision, quantity, row.Version, releasedEvent.Id, releasedEvent.EventNo);
        }

        reservations.StageReservations([], events);
        job.Close(outcome, transaction.Actor.UserId, transaction.RecordedAt);
        OperationReference[] related =
        [
            new("job_closure", evidence.Id),
            .. (exceptionalRequestId is { } request ? new OperationReference[] { new(ExceptionalJobClosures.Target, request) } : []),
            .. evidence.ReviewedMaterials.Select(line => new OperationReference("job_requirement", line.RequirementId)),
            .. released.Select(line => new OperationReference("reservation", line.ReservationId)),
            .. released.Select(line => new OperationReference("reservation_event", line.EventId))
        ];
        var view = new JobClosureResultView(evidence, released, [new OperationReference(JobCommands.Target, job.Id), .. related]);
        var audit = new BusinessAudit(JobCommands.Target, job.Id,
            new
            {
                Status = evidence.PreviousStatus,
                Version = evidence.PreviousJobVersion,
                job.OriginalApprovedRevision, job.CurrentApprovedRevision,
                Positions = positions.Select(row => new { row.MaterialId, State = row.Before }).ToArray()
            },
            new
            {
                Closure = evidence,
                ReleaseEvents = events.Select(row => new { row.Id, row.ReservationId, row.PositionVersion }).ToArray(),
                ReleasedReservations = released,
                Positions = positions.Select(row => new { row.MaterialId, State = row.After }).ToArray()
            }, input.Reason, RelatedReferences: related);

        return BusinessResult<JobClosureResultView>.Change(view, audit);
    }

    private static readonly BusinessFailure StaleReview = new(409, "job.staleClosureReview",
        "The reviewed job or its material commitments changed. Read readiness again before confirming.", "reviewToken");

    private static bool Meaningful(string? text) => text is not null && CatalogueText.ValidText(text, CatalogueText.NotesLength)
        && text.Any(char.IsLetterOrDigit);

    private static BusinessResult<JobClosureResultView> Reject(BusinessFailure failure) => BusinessResult<JobClosureResultView>.Reject(failure);
}
