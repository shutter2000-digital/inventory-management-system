using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Application.Jobs;

public sealed record WasteReplacementBasis(Guid WasteId, Guid JobId, Guid RequirementId, Guid MaterialId, Guid BaseUnitId,
    short Precision, long JobVersion, long OriginalRevision, long ApprovedRevision, long RequirementVersion,
    decimal Approved, decimal OrdinaryIssued, decimal ReservedForRequirement, decimal WasteQuantity, decimal WasteUsed,
    decimal TotalWaste, decimal EffectiveReplacements, long StockVersion, long PhysicalVersion, decimal OnHand, decimal Reserved,
    bool Eligible)
{
    public decimal Available => OnHand - Reserved;
    public decimal SourceRemaining => WasteQuantity - WasteUsed;
    public decimal Shortfall => Math.Max(0, Approved - (OrdinaryIssued + EffectiveReplacements - TotalWaste));
    public string Token => OperationFingerprint.Compute("ReviewWasteReplacementBasis", WasteId, new
    {
        JobId, RequirementId, MaterialId, BaseUnitId, Precision, JobVersion, OriginalRevision, ApprovedRevision,
        RequirementVersion, Approved, OrdinaryIssued, ReservedForRequirement, WasteQuantity, WasteUsed, TotalWaste,
        EffectiveReplacements, StockVersion, PhysicalVersion, OnHand, Reserved, Eligible
    });
}

public sealed record WasteReplacementRequest(Guid Id, Guid WasteId, Guid JobId, Guid RequirementId,
    Guid MaterialId, Guid BaseUnitId, decimal Quantity, long ApprovedRevision, string BasisToken,
    long StockVersion, long PhysicalVersion, decimal ReviewedOnHand, decimal ReviewedReserved,
    Guid RequestedBy, DateTimeOffset RequestedAt, string Reason);

public sealed record WasteReplacementDecision(Guid ActorId, DateTimeOffset RecordedAt, string Reason,
    Guid? PostingId, Guid? MovementId);

public sealed record WasteReplacementView(WasteReplacementRequest Request, WasteReplacementDecision? Decision,
    string? ReviewToken = null, string? ApprovalBlocker = null);

public interface IJobWasteReplacementStore
{
    Task<WasteReplacementBasis?> ReadBasisAsync(Guid jobId, Guid wasteId, CancellationToken ct);
    Task<WasteReplacementRequest?> ReadRequestAsync(Guid jobId, Guid id, Guid? requester, CancellationToken ct);
    Task<WasteReplacementDecision?> ReadDecisionAsync(Guid id, CancellationToken ct);
    Task InsertRequestAsync(WasteReplacementRequest row, Guid receiptId, CancellationToken ct);
    Task InsertDecisionAsync(Guid id, WasteReplacementDecision decision, Guid receiptId, CancellationToken ct);
}

public sealed class JobWasteReplacements(IBusinessOperations operations, IStockWriter stock,
    IJobWasteReplacementStore store, StaffAuthorization authorization)
{
    public const string Target = "job_waste_replacement";
    public static readonly BusinessAction CreateAction = new("CreateJobWasteReplacement", PermissionKeys.JobsExceptionRequest,
        Target, BusinessResponseScope.StockReceipt, [PermissionKeys.JobsRead]);
    public static readonly BusinessAction ApproveAction = new("ApproveJobWasteReplacement", PermissionKeys.JobsExceptionApprove,
        Target, BusinessResponseScope.StockReceipt, [PermissionKeys.JobsRead, PermissionKeys.DirectorDecide]);
    public static readonly BusinessAction RejectAction = ApproveAction with { Name = "RejectJobWasteReplacement" };

    public AccessDecision ReadAccess => ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed
        ? AccessDecision.Allowed : CreateAction.Check(authorization.Actor);

    public Task<WasteReplacementBasis?> ReadBasisAsync(Guid jobId, Guid wasteId, CancellationToken ct) =>
        store.ReadBasisAsync(jobId, wasteId, ct);

    public async Task<WasteReplacementView?> ReadAsync(Guid jobId, Guid id, CancellationToken ct)
    {
        var reviewer = ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed;
        var actor = authorization.Actor!;
        var request = await store.ReadRequestAsync(jobId, id, reviewer ? null : actor.UserId, ct);
        if (request is null) return null;
        var decision = await store.ReadDecisionAsync(id, ct);
        if (!reviewer || decision is not null || request.RequestedBy == actor.UserId) return new(request, decision);
        var basis = await store.ReadBasisAsync(jobId, request.WasteId, ct);
        var blocker = basis?.Token == request.BasisToken ? CheckBasis(basis, request.Quantity) : Stale;
        return new(request, null, blocker is null ? ReviewToken(request, actor.UserId) : null, blocker?.Code);
    }

    public Task<BusinessResult<WasteReplacementView>> CreateAsync(Guid jobId, Guid wasteId, Guid key,
        decimal quantity, string? basisToken, string? reason, CancellationToken ct)
    {
        var access = CreateAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (wasteId == Guid.Empty || !ValidToken(basisToken) || !Meaningful(reason))
            return Task.FromResult(Reject(BusinessFailure.Invalid("body", "Supply the approved waste source, current basis token and reason.")));
        if (quantity is <= 0 or > QuantityLimits.Maximum || !QuantityLimits.FitsPrecision(quantity, QuantityLimits.MaximumPrecision))
            return Task.FromResult(Reject(BusinessFailure.Invalid("quantity", "Enter a positive exact quantity.")));

        var normalized = reason!.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, CreateAction.Name, jobId),
            new { wasteId, quantity, basisToken, reason = normalized }, async (tx, token) =>
            {
                var source = await store.ReadBasisAsync(jobId, wasteId, token);
                if (source is null) return Reject(BusinessFailure.NotFound);
                var locked = await stock.LockAsync(new StockLockPlan([source.MaterialId], [jobId]), token);
                if (locked.Failure is { } failure) return Reject(failure);
                var basis = await store.ReadBasisAsync(jobId, wasteId, token);
                if (basis is null || basis.Token != basisToken) return Reject(Stale);
                if (CheckBasis(basis, quantity) is { } blocked) return Reject(blocked);

                var request = new WasteReplacementRequest(Guid.NewGuid(), wasteId, jobId, basis.RequirementId,
                    basis.MaterialId, basis.BaseUnitId, quantity, basis.ApprovedRevision, basis.Token,
                    basis.StockVersion, basis.PhysicalVersion, basis.OnHand, basis.Reserved,
                    tx.Actor.UserId, tx.RecordedAt, normalized);
                await store.InsertRequestAsync(request, tx.ReceiptId, token);
                return Changed(request, null, $"/api/v1/jobs/{jobId}/waste-replacement-requests/{request.Id}");
            }, ct);
    }

    public Task<BusinessResult<WasteReplacementView>> DecideAsync(Guid jobId, Guid id, Guid key, bool approve,
        string? proof, string? reason, CancellationToken ct)
    {
        var action = approve ? ApproveAction : RejectAction;
        var access = action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (!Meaningful(reason) || (approve && !ValidToken(proof)))
            return Task.FromResult(Reject(BusinessFailure.Invalid("body", "Supply a decision reason and the current review token for approval.")));

        var normalized = reason!.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, action.Name, id),
            new { jobId, proof, reason = normalized }, async (tx, token) =>
            {
                var request = await store.ReadRequestAsync(jobId, id, null, token);
                if (request is null) return Reject(BusinessFailure.NotFound);
                var locked = await stock.LockAsync(new StockLockPlan(approve ? [request.MaterialId] : [], [jobId]), token);
                if (locked.Failure is { } failure) return Reject(failure);
                var independent = IndependentApproval.Check(tx.Actor, ApprovalKind.JobException, request.RequestedBy);
                if (independent != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(independent));
                if (await store.ReadDecisionAsync(id, token) is not null)
                    return Reject(new(409, "job.replacementAlreadyDecided", "The replacement request already has a decision."));

                StagedIssue? issue = null;
                if (approve)
                {
                    var basis = await store.ReadBasisAsync(jobId, request.WasteId, token);
                    if (basis is null || basis.Token != request.BasisToken || proof != ReviewToken(request, tx.Actor.UserId))
                        return Reject(Stale);
                    if (CheckBasis(basis, request.Quantity) is { } blocked) return Reject(blocked);
                    var result = stock.StageIssue(tx, new StockIssueDraft([
                        new(IssueSourceMode.UnreservedJob, request.MaterialId, request.BaseUnitId, request.Quantity, jobId, request.RequirementId)
                    ], Notes: "Approved waste replacement", WasteReplacementRequestId: request.Id));
                    if (result.RecomputeResources) return BusinessResult<WasteReplacementView>.ResourcesChanged();
                    if (result.Failure is { } problem) return Reject(problem);
                    issue = result.Issue!;
                }

                var decision = new WasteReplacementDecision(tx.Actor.UserId, tx.RecordedAt, normalized,
                    issue?.PostingId, issue?.Movements.Single().MovementId);
                await store.InsertDecisionAsync(id, decision, tx.ReceiptId, token);
                return Changed(request, decision);
            }, ct);
    }

    private static BusinessFailure? CheckBasis(WasteReplacementBasis basis, decimal quantity)
    {
        if (!basis.Eligible || basis.OrdinaryIssued != basis.Approved || basis.ReservedForRequirement != 0)
            return new(409, "job.replacementUnavailable", "Replacement requires an active job with ordinary demand already issued and no outstanding reservation for this requirement.");
        if (!QuantityLimits.FitsPrecision(quantity, basis.Precision))
            return BusinessFailure.Invalid("quantity", "Use the approved material precision.", "quantity.precision");
        if (quantity > basis.SourceRemaining || quantity > basis.Shortfall)
            return new(409, "job.replacementCapacity", "The quantity exceeds unused waste capacity or remaining usable demand.");
        return quantity > basis.Available
            ? new(409, "stock.insufficientAvailable", "The replacement exceeds available stock.") : null;
    }

    private static BusinessResult<WasteReplacementView> Changed(WasteReplacementRequest request, WasteReplacementDecision? decision,
        string? location = null)
    {
        List<OperationReference> links = [new("job", request.JobId), new("issue_disposition", request.WasteId)];
        if (decision?.PostingId is Guid posting) links.Add(new("stock_posting", posting));
        if (decision?.MovementId is Guid movement) links.Add(new("stock_movement", movement));
        var status = decision is null ? "pending" : decision.PostingId is null ? "rejected" : "posted";
        return BusinessResult<WasteReplacementView>.Change(new(request, decision),
            new BusinessAudit(Target, request.Id, null, new { status, request.Quantity, request.ApprovedRevision },
                $"Waste replacement {status}", links), location);
    }

    private static readonly BusinessFailure Stale = new(409, "control.staleReview", "The job, waste source or stock changed. Review the current basis.");
    private static BusinessResult<WasteReplacementView> Reject(BusinessFailure failure) => BusinessResult<WasteReplacementView>.Reject(failure);
    private static string ReviewToken(WasteReplacementRequest request, Guid actor) =>
        OperationFingerprint.Compute("ReviewJobWasteReplacement", request.Id, new { actor, request.BasisToken, request.Quantity });
    private static bool ValidToken(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Meaningful(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) && CatalogueText.ValidText(reason, CatalogueText.NotesLength) && reason.Any(char.IsLetterOrDigit);
}