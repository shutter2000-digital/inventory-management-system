using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Application.Jobs;

public sealed record SettlementLine(Guid RequirementId, decimal AccountedQuantity, string EvidenceReference, string? ShortfallReason, string? RetentionReason = null);
public sealed record ClosureActivity(Guid Id, Guid RequirementId, string Kind, Guid? SourceIssueId = null);
public sealed record ClosureReservation(Guid Id, Guid RequirementId, decimal Quantity, long Version);
public sealed record SettlementCommitment(Guid RequirementId, Guid MaterialId, Guid BaseUnitId, short Precision, string Unit,
    string MaterialCode, string MaterialName, decimal Approved, decimal OrdinaryGrossIssued, decimal OrdinaryIssued, decimal Returned, decimal Waste,
    decimal Replacement, decimal Overrun, decimal Reserved)
{
    public decimal Issued => OrdinaryIssued + Replacement + Overrun;
    public decimal InstallationTarget => Approved + Overrun;
}

public sealed record ExceptionalClosureBasis(Guid JobId, long JobVersion, long OriginalRevision, long ApprovedRevision,
    string ReadinessToken, IReadOnlyList<SettlementCommitment> Materials,
    IReadOnlyList<ClosureReservation> Reservations, IReadOnlyList<ClosureActivity> Activity)
{
    public string Token => OperationFingerprint.Compute("ReviewExceptionalJobClosure", JobId, new
    {
        JobVersion, OriginalRevision, ApprovedRevision, ReadinessToken, Materials, Reservations, Activity
    });
}

public sealed record ExceptionalClosureRequest(Guid Id, Guid JobId, string Variant, ExceptionalClosureBasis Basis,
    IReadOnlyList<SettlementLine> Lines, string Reason, JobHandoverConfirmation? Confirmation, Guid RequestedBy, DateTimeOffset RequestedAt);
public sealed record ExceptionalClosureDecision(Guid ActorId, DateTimeOffset RecordedAt, string Reason, bool Approved);
public sealed record ExceptionalClosureView(ExceptionalClosureRequest Request, ExceptionalClosureDecision? Decision,
    string? ReviewToken = null, string? ApprovalBlocker = null);

public interface IExceptionalClosureStore
{
    Task<IReadOnlyList<ClosureActivity>> ReadActivityAsync(Guid job, CancellationToken ct);
    Task<ExceptionalClosureRequest?> ReadRequestAsync(Guid job, Guid id, Guid? requester, CancellationToken ct);
    Task<ExceptionalClosureDecision?> ReadDecisionAsync(Guid id, CancellationToken ct);
    Task InsertRequestAsync(ExceptionalClosureRequest request, Guid receipt, CancellationToken ct);
    Task InsertDecisionAsync(Guid id, ExceptionalClosureDecision decision, Guid receipt, CancellationToken ct);
}

public sealed class ExceptionalJobClosures(IBusinessOperations operations, IStockWriter stock, IJobReadinessStore readiness,
    IJobReservationStore reservations, IExceptionalClosureStore store, JobClosureCommands closure, StaffAuthorization authorization)
{
    public const string Settlement = "completeWithSettlement";
    public const string UnderConsumption = "completeUnderConsumption";
    public const string CancelWithIssued = "cancelWithIssuedMaterial";
    public const string Target = "job_exceptional_closure";
    public const string Approve = "ApproveExceptionalJobClosure";
    public static readonly BusinessAction CreateAction = new("CreateExceptionalJobClosure", PermissionKeys.JobsExceptionRequest,
        Target, BusinessResponseScope.FactoryManagerJob, [PermissionKeys.JobsClose, PermissionKeys.JobsRead]);
    public static readonly BusinessAction ApproveAction = new(Approve, PermissionKeys.JobsExceptionApprove,
        JobCommands.Target, BusinessResponseScope.StandardJob, [PermissionKeys.DirectorDecide, PermissionKeys.JobsRead]);
    public static readonly BusinessAction RejectAction = new("RejectExceptionalJobClosure", PermissionKeys.JobsExceptionApprove,
        Target, BusinessResponseScope.StandardJob, [PermissionKeys.DirectorDecide, PermissionKeys.JobsRead]);

    public AccessDecision ReadAccess => ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed
        ? AccessDecision.Allowed : CreateAction.Check(authorization.Actor);

    public async Task<ExceptionalClosureBasis?> ReadBasisAsync(Guid id, CancellationToken ct)
    {
        // A preview can be retried. Submission and approval compute the complete basis under the shared job lock.
        var snapshot = await readiness.ReadAsync(id, discloseAvailability: false, ct);
        if (snapshot?.Job.Status != JobStatus.Active || snapshot.Job.CurrentApprovedRevision is null) return null;
        var active = new List<ClosureReservation>();
        for (var offset = 0;; offset += 100)
        {
            var page = await reservations.ReadJobReservationsAsync(id, new JobReservationsQuery(offset, 100, null, null, true, false), false, ct);
            if (page is null) return null;
            active.AddRange(page.Items.Where(row => row.RemainingQuantity > 0)
                .Select(row => new ClosureReservation(row.Id, row.RequirementId, row.RemainingQuantity, row.Version)));
            if (offset + 100 >= page.TotalCount) break;
        }
        return await BasisAsync(snapshot.Job, snapshot.Materials, active, ct);
    }

    public async Task<ExceptionalClosureView?> ReadAsync(Guid job, Guid id, CancellationToken ct)
    {
        var reviewer = ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed;
        var actor = authorization.Actor!;
        var request = await store.ReadRequestAsync(job, id, reviewer ? null : actor.UserId, ct);
        if (request is null) return null;
        var decision = await store.ReadDecisionAsync(id, ct);
        if (!reviewer || decision is not null || actor.UserId == request.RequestedBy) return new(request, decision);
        var basis = await ReadBasisAsync(job, ct);
        return basis?.Token == request.Basis.Token
            ? new(request, null, ReviewToken(request, actor.UserId))
            : new(request, null, ApprovalBlocker: Stale.Code);
    }

    public Task<BusinessResult<ExceptionalClosureView>> CreateAsync(Guid job, Guid key, string variant, string? token,
        IReadOnlyList<SettlementLine>? lines, string? reason, JobHandoverConfirmation? confirmation, CancellationToken ct)
    {
        var access = CreateAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (!ValidToken(token) || !Meaningful(reason) || variant is not (Settlement or UnderConsumption or CancelWithIssued)
            || lines is not { Count: > 0 and <= Job.MaximumRequirements } || lines.Any(line => line is null
                || line.RequirementId == Guid.Empty || line.AccountedQuantity < 0
                || !Meaningful(line.EvidenceReference, 128) || line.EvidenceReference.Any(char.IsControl)
                || (line.ShortfallReason is not null && !Meaningful(line.ShortfallReason)) || (line.RetentionReason is not null && !Meaningful(line.RetentionReason))))
            return Task.FromResult(Reject(BusinessFailure.Invalid("body", "Supply current review evidence and exact quantities and references for every requirement.")));
        if (lines.Select(line => line.RequirementId).Distinct().Count() != lines.Count)
            return Task.FromResult(Reject(BusinessFailure.Invalid("lines", "Review each requirement once.")));
        if (variant == CancelWithIssued ? confirmation is not null :
            confirmation is not { InstallationConfirmed: true, CustomerHandoverConfirmed: true, MaterialReconciliationConfirmed: true }
                || !Meaningful(confirmation.SupervisorConfirmation) || (confirmation.ExternalHandoverReference is { } reference
                    && (!Meaningful(reference, 128) || reference.Any(char.IsControl))))
            return Task.FromResult(Reject(BusinessFailure.Invalid("confirmation", "Record the required installation, handover and supervisor evidence for completion.")));

        var normalized = lines.Select(line => line with { EvidenceReference = line.EvidenceReference.Trim(),
            ShortfallReason = line.ShortfallReason?.Trim(), RetentionReason = line.RetentionReason?.Trim() }).OrderBy(line => line.RequirementId).ToArray();
        var note = reason!.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, CreateAction.Name, job),
            new { variant, token, normalized, note, confirmation }, async (tx, cancellation) =>
            {
                var locked = await stock.LockAsync(new StockLockPlan([], [job]), cancellation);
                if (locked.Failure is { } error) return Reject(error);
                var record = locked.Jobs.Single();
                if (record.Status != JobStatus.Active || record.CurrentApprovedRevision is null) return Reject(Stale);
                var facts = await readiness.ReadMaterialsAsync(record, false, cancellation);
                var held = await reservations.LockReservationsAsync([job], cancellation);
                var basis = await BasisAsync(record, facts, ReviewReservations(held), cancellation);
                if (basis.Token != token) return Reject(Stale);
                if (CheckSettlement(variant, basis.Materials, normalized) is { } invalid) return Reject(invalid);
                var request = new ExceptionalClosureRequest(Guid.NewGuid(), job, variant, basis, normalized,
                    note, confirmation, tx.Actor.UserId, tx.RecordedAt);
                await store.InsertRequestAsync(request, tx.ReceiptId, cancellation);
                return Changed(request, null, $"/api/v1/jobs/{job}/exceptional-closure-requests/{request.Id}");
            }, ct);
    }

    public Task<BusinessResult<JobClosureResultView>> ApproveAsync(Guid job, Guid id, Guid key, string? proof, string? reason,
        CancellationToken ct)
    {
        var access = ApproveAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed)
            return Task.FromResult(BusinessResult<JobClosureResultView>.Reject(BusinessFailure.Denied(access)));
        if (!ValidToken(proof) || !Meaningful(reason))
            return Task.FromResult(BusinessResult<JobClosureResultView>.Reject(BusinessFailure.Invalid("body", "Supply the review token and decision reason.")));

        var note = reason!.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, Approve, job), new { id, proof, note }, async (tx, token) =>
        {
            var request = await store.ReadRequestAsync(job, id, null, token);
            if (request is null) return BusinessResult<JobClosureResultView>.Reject(BusinessFailure.NotFound);
            var independent = IndependentApproval.Check(tx.Actor, ApprovalKind.JobException, request.RequestedBy);
            if (independent != AccessDecision.Allowed) return BusinessResult<JobClosureResultView>.Reject(BusinessFailure.Denied(independent));
            if (proof != ReviewToken(request, tx.Actor.UserId)) return BusinessResult<JobClosureResultView>.Reject(Stale);
            if (await store.ReadDecisionAsync(id, token) is not null) return BusinessResult<JobClosureResultView>.Reject(Decided);
            var outcome = request.Variant == CancelWithIssued ? JobStatus.Cancelled : JobStatus.Completed;
            var input = new CloseJobInput(request.Basis.JobVersion, request.Basis.ApprovedRevision,
                request.Basis.ReadinessToken, request.Reason, request.Confirmation);
            return await closure.StageExceptionalAsync(job, input, outcome, tx, id, async (record, facts, held, cancellation) =>
            {
                if (await store.ReadDecisionAsync(id, cancellation) is not null) return Decided;
                var current = await BasisAsync(record, facts, ReviewReservations(held), cancellation);
                if (current.Token != request.Basis.Token) return Stale;
                if (CheckSettlement(request.Variant, current.Materials, request.Lines) is { } invalid) return invalid;
                await store.InsertDecisionAsync(id, new(tx.Actor.UserId, tx.RecordedAt, note, true), tx.ReceiptId, cancellation);
                return null;
            }, token);
        }, ct);
    }

    public Task<BusinessResult<ExceptionalClosureView>> RejectAsync(Guid job, Guid id, Guid key, string? reason, CancellationToken ct)
    {
        var access = RejectAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (!Meaningful(reason)) return Task.FromResult(Reject(BusinessFailure.Invalid("reason", "Supply a meaningful decision reason.")));
        var note = reason!.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, RejectAction.Name, id), new { job, note }, async (tx, token) =>
        {
            var locked = await stock.LockAsync(new StockLockPlan([], [job]), token);
            if (locked.Failure is { } failure) return Reject(failure);
            var request = await store.ReadRequestAsync(job, id, null, token);
            if (request is null) return Reject(BusinessFailure.NotFound);
            var independent = IndependentApproval.Check(tx.Actor, ApprovalKind.JobException, request.RequestedBy);
            if (independent != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(independent));
            if (await store.ReadDecisionAsync(id, token) is not null) return Reject(Decided);
            var decision = new ExceptionalClosureDecision(tx.Actor.UserId, tx.RecordedAt, note, false);
            await store.InsertDecisionAsync(id, decision, tx.ReceiptId, token);
            return Changed(request, decision);
        }, ct);
    }

    private async Task<ExceptionalClosureBasis> BasisAsync(Job job, IReadOnlyList<JobMaterialFacts> facts,
        IReadOnlyList<ClosureReservation> held, CancellationToken ct) =>
        new(job.Id, job.Version, job.OriginalApprovedRevision!.Value, job.CurrentApprovedRevision!.Value,
            JobReadiness.ReviewToken(job, facts), facts.Where(row => row.ApprovedQuantity.HasValue).OrderBy(row => row.RequirementId)
                .Select(row => new SettlementCommitment(row.RequirementId, row.Material.MaterialId, row.Material.BaseUnitId,
                    row.Material.QuantityPrecision, row.Material.UnitSymbol, row.Material.Code, row.Material.Name,
                    row.ApprovedQuantity!.Value, row.GrossIssued, row.EffectiveNetIssued, row.Commitment.ReusableReturned,
                    row.EffectivePostIssueWaste, row.EffectiveWasteReplacement, row.EffectiveOverrun, row.OutstandingReserved)).ToArray(),
            held.OrderBy(row => row.Id).ToArray(), await store.ReadActivityAsync(job.Id, ct));

    private static ClosureReservation[] ReviewReservations(IEnumerable<Reservation> values) =>
        values.Where(row => row.IsOutstanding).Select(row => new ClosureReservation(row.Id, row.RequirementId,
            row.RemainingQuantity, row.Version)).ToArray();

    private static BusinessFailure? CheckSettlement(string variant, IReadOnlyList<SettlementCommitment> materials,
        IReadOnlyList<SettlementLine> lines)
    {
        var reported = lines.ToDictionary(line => line.RequirementId);
        if (reported.Count != materials.Count || materials.Count == 0) return SettlementFailure;
        var applies = false;
        foreach (var row in materials)
        {
            if (!reported.TryGetValue(row.RequirementId, out var line)
                || !QuantityLimits.FitsPrecision(line.AccountedQuantity, row.Precision)
                || line.AccountedQuantity + row.Waste != row.Issued) return SettlementFailure;
            var shortfall = row.InstallationTarget - line.AccountedQuantity;
            if (variant == Settlement && (shortfall != 0 || line.ShortfallReason is not null)) return SettlementFailure;
            if (variant == UnderConsumption && (shortfall < 0 || (shortfall > 0) != (line.ShortfallReason is not null)))
                return SettlementFailure;
            if (variant == CancelWithIssued && (line.ShortfallReason is not null
                || (line.AccountedQuantity > 0) != (line.RetentionReason is not null))) return SettlementFailure;
            if (variant != CancelWithIssued && line.RetentionReason is not null) return SettlementFailure;
            applies |= variant switch
            {
                Settlement => row.Waste > 0 || row.Replacement > 0 || row.Overrun > 0,
                UnderConsumption => shortfall > 0,
                _ => row.Issued > 0
            };
        }
        return applies ? null : SettlementFailure;
    }

    private static BusinessResult<ExceptionalClosureView> Changed(ExceptionalClosureRequest request, ExceptionalClosureDecision? decision,
        string? location = null) => BusinessResult<ExceptionalClosureView>.Change(new(request, decision),
        new BusinessAudit(Target, request.Id, null, new { request.Variant, status = decision is null ? "pending" : "rejected" },
            decision is null ? "Exceptional closure requested" : "Exceptional closure rejected", [new("job", request.JobId)]), location);
    private static string ReviewToken(ExceptionalClosureRequest request, Guid reviewer) =>
        OperationFingerprint.Compute("DecideExceptionalClosure", request.Id, new { reviewer, request.Basis.Token, request.Variant });
    private static bool ValidToken(string? token) => token is { Length: 64 } && token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Meaningful(string? text, int maximum = 1000) => !string.IsNullOrWhiteSpace(text)
        && CatalogueText.ValidText(text, maximum) && text.Any(char.IsLetterOrDigit);
    private static BusinessResult<ExceptionalClosureView> Reject(BusinessFailure error) => BusinessResult<ExceptionalClosureView>.Reject(error);
    private static readonly BusinessFailure Stale = new(409, "control.staleReview", "The job, commitments or disposition evidence changed.");
    private static readonly BusinessFailure Decided = new(409, "job.exceptionalClosureAlreadyDecided", "The request already has a decision.");
    private static readonly BusinessFailure SettlementFailure = new(422, "job.invalidMaterialSettlement",
        "Account for every issued quantity and include the evidence required by this closure variant.", "lines");
}