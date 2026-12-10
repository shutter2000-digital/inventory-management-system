using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Application.Jobs;

public sealed record WasteReplacementBasis(Guid? WasteId, Guid JobId, Guid RequirementId, Guid MaterialId, Guid BaseUnitId,
    short Precision, long JobVersion, long OriginalRevision, long ApprovedRevision, long RequirementVersion,
    decimal Approved, decimal OrdinaryIssued, decimal ReservedForRequirement, decimal WasteQuantity, decimal WasteUsed,
    decimal TotalWaste, decimal EffectiveReplacements, long StockVersion, long PhysicalVersion, decimal OnHand, decimal Reserved,
    bool Eligible, decimal EffectiveOverrun, decimal OverrunExecuted)
{
    public decimal Available => OnHand - Reserved;
    public decimal SourceRemaining => WasteQuantity - WasteUsed;
    public decimal Shortfall => Math.Max(0, Approved - (OrdinaryIssued + EffectiveReplacements - TotalWaste));
    public bool IsOverrun => WasteId is null;
    public string Token => IsOverrun ? OperationFingerprint.Compute("ReviewJobOverrunBasis", RequirementId, new
    {
        JobId, MaterialId, BaseUnitId, Precision, JobVersion, OriginalRevision, ApprovedRevision,
        RequirementVersion, Approved, OrdinaryIssued, ReservedForRequirement, TotalWaste,
        EffectiveOverrun, OverrunExecuted, StockVersion, PhysicalVersion, OnHand, Reserved, Eligible
    }) : OperationFingerprint.Compute("ReviewWasteReplacementBasis", WasteId.GetValueOrDefault(), new
    {
        JobId, RequirementId, MaterialId, BaseUnitId, Precision, JobVersion, OriginalRevision, ApprovedRevision,
        RequirementVersion, Approved, OrdinaryIssued, ReservedForRequirement, WasteQuantity, WasteUsed, TotalWaste,
        EffectiveReplacements, StockVersion, PhysicalVersion, OnHand, Reserved, Eligible
    });
}

public sealed record WasteReplacementRequest(Guid Id, Guid? WasteId, Guid JobId, Guid RequirementId,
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
    Task<WasteReplacementBasis?> ReadOverrunBasisAsync(Guid jobId, Guid requirementId, CancellationToken ct);
    Task<WasteReplacementRequest?> ReadRequestAsync(Guid jobId, Guid id, Guid? requester, bool overrun, CancellationToken ct);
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

    public const string OverrunTarget = "job_overrun";
    public static readonly BusinessAction CreateOverrunAction = CreateAction with { Name = "CreateJobOverrun", TargetType = OverrunTarget };
    public static readonly BusinessAction ApproveOverrunAction = ApproveAction with { Name = "ApproveJobOverrun", TargetType = OverrunTarget };
    public static readonly BusinessAction RejectOverrunAction = ApproveOverrunAction with { Name = "RejectJobOverrun" };

    public AccessDecision ReadAccess => ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed
        ? AccessDecision.Allowed : CreateAction.Check(authorization.Actor);

    public Task<WasteReplacementBasis?> ReadBasisAsync(Guid jobId, Guid wasteId, CancellationToken ct) =>
        store.ReadBasisAsync(jobId, wasteId, ct);

    public Task<WasteReplacementBasis?> ReadOverrunBasisAsync(Guid jobId, Guid requirementId, CancellationToken ct) =>
        store.ReadOverrunBasisAsync(jobId, requirementId, ct);

    private Task<WasteReplacementBasis?> ReadBasisAsync(Guid job, Guid source, bool overrun, CancellationToken ct) =>
        overrun ? store.ReadOverrunBasisAsync(job, source, ct) : store.ReadBasisAsync(job, source, ct);

    public async Task<WasteReplacementView?> ReadAsync(Guid jobId, Guid id, CancellationToken ct, bool overrun = false)
    {
        var reviewer = ApproveAction.Check(authorization.Actor) == AccessDecision.Allowed;
        var actor = authorization.Actor!;
        var request = await store.ReadRequestAsync(jobId, id, reviewer ? null : actor.UserId, overrun, ct);
        if (request is null) return null;
        var decision = await store.ReadDecisionAsync(id, ct);
        if (!reviewer || decision is not null || request.RequestedBy == actor.UserId) return new(request, decision);
        var basis = await ReadBasisAsync(jobId, request.WasteId ?? request.RequirementId, overrun, ct);
        var blocker = basis?.Token == request.BasisToken ? CheckBasis(basis, request.Quantity) : Stale;
        return new(request, null, blocker is null ? ReviewToken(request, actor.UserId) : null, blocker?.Code);
    }

    public Task<BusinessResult<WasteReplacementView>> CreateAsync(Guid jobId, Guid wasteId, Guid key,
        decimal quantity, string? basisToken, string? reason, CancellationToken ct, bool overrun = false)
    {
        var action = overrun ? CreateOverrunAction : CreateAction;
        var access = action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (wasteId == Guid.Empty || !ValidToken(basisToken) || !Meaningful(reason))
            return Task.FromResult(Reject(BusinessFailure.Invalid("body", overrun ? "Supply the approved requirement, current basis token and reason." : "Supply the approved waste source, current basis token and reason.")));
        if (quantity is <= 0 or > QuantityLimits.Maximum || !QuantityLimits.FitsPrecision(quantity, QuantityLimits.MaximumPrecision))
            return Task.FromResult(Reject(BusinessFailure.Invalid("quantity", "Enter a positive exact quantity.")));

        var normalized = reason!.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, action.Name, jobId),
            new { wasteId, quantity, basisToken, reason = normalized }, async (tx, token) =>
            {
                var source = await ReadBasisAsync(jobId, wasteId, overrun, token);
                if (source is null) return Reject(BusinessFailure.NotFound);
                var locked = await stock.LockAsync(new StockLockPlan([source.MaterialId], [jobId]), token);
                if (locked.Failure is { } failure) return Reject(failure);
                var basis = await ReadBasisAsync(jobId, wasteId, overrun, token);
                if (basis is null || basis.Token != basisToken) return Reject(Stale);
                if (CheckBasis(basis, quantity) is { } blocked) return Reject(blocked);

                var request = new WasteReplacementRequest(Guid.NewGuid(), basis.WasteId, jobId, basis.RequirementId,
                    basis.MaterialId, basis.BaseUnitId, quantity, basis.ApprovedRevision, basis.Token,
                    basis.StockVersion, basis.PhysicalVersion, basis.OnHand, basis.Reserved,
                    tx.Actor.UserId, tx.RecordedAt, normalized);
                await store.InsertRequestAsync(request, tx.ReceiptId, token);
                var collection = overrun ? "overrun-requests" : "waste-replacement-requests";
                return Changed(request, null, $"/api/v1/jobs/{jobId}/{collection}/{request.Id}");
            }, ct);
    }

    public Task<BusinessResult<WasteReplacementView>> DecideAsync(Guid jobId, Guid id, Guid key, bool approve,
        string? proof, string? reason, CancellationToken ct, bool overrun = false)
    {
        var action = overrun ? (approve ? ApproveOverrunAction : RejectOverrunAction) : (approve ? ApproveAction : RejectAction);
        var access = action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Task.FromResult(Reject(BusinessFailure.Denied(access)));
        if (!Meaningful(reason) || (approve && !ValidToken(proof)))
            return Task.FromResult(Reject(BusinessFailure.Invalid("body", "Supply a decision reason and the current review token for approval.")));

        var normalized = reason!.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, action.Name, id),
            new { jobId, proof, reason = normalized }, async (tx, token) =>
            {
                var request = await store.ReadRequestAsync(jobId, id, null, overrun, token);
                if (request is null) return Reject(BusinessFailure.NotFound);
                var locked = await stock.LockAsync(new StockLockPlan(approve ? [request.MaterialId] : [], [jobId]), token);
                if (locked.Failure is { } failure) return Reject(failure);
                var independent = IndependentApproval.Check(tx.Actor, ApprovalKind.JobException, request.RequestedBy);
                if (independent != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(independent));
                if (await store.ReadDecisionAsync(id, token) is not null)
                    return Reject(new(409, overrun ? "job.overrunAlreadyDecided" : "job.replacementAlreadyDecided", "The request already has a decision."));

                StagedIssue? issue = null;
                if (approve)
                {
                    var basis = await ReadBasisAsync(jobId, request.WasteId ?? request.RequirementId, overrun, token);
                    if (basis is null || basis.Token != request.BasisToken || proof != ReviewToken(request, tx.Actor.UserId))
                        return Reject(Stale);
                    if (CheckBasis(basis, request.Quantity) is { } blocked) return Reject(blocked);
                    var result = stock.StageIssue(tx, new StockIssueDraft([
                        new(IssueSourceMode.UnreservedJob, request.MaterialId, request.BaseUnitId, request.Quantity, jobId, request.RequirementId)
                    ], Notes: overrun ? "Approved material overrun" : "Approved waste replacement", JobExceptionRequestId: request.Id));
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
            return basis.IsOverrun
                ? new(409, "job.overrunUnavailable", "Overrun requires an active job with fulfilled ordinary demand, no outstanding reservation and no waste or replacement activity for this requirement.")
                : new(409, "job.replacementUnavailable", "Replacement requires fulfilled ordinary demand and no overrun or outstanding reservation for this requirement.");
        if (!QuantityLimits.FitsPrecision(quantity, basis.Precision))
            return BusinessFailure.Invalid("quantity", "Use the approved material precision.", "quantity.precision");
        if (!basis.IsOverrun && (quantity > basis.SourceRemaining || quantity > basis.Shortfall))
            return new(409, "job.replacementCapacity", "The quantity exceeds unused waste capacity or remaining usable demand.");
        return quantity > basis.Available
            ? new(409, "stock.insufficientAvailable", "The requested quantity exceeds available stock.") : null;
    }

    private static BusinessResult<WasteReplacementView> Changed(WasteReplacementRequest request, WasteReplacementDecision? decision,
        string? location = null)
    {
        List<OperationReference> links = [new("job", request.JobId), new("job_requirement", request.RequirementId)];
        if (request.WasteId is { } waste) links.Add(new("issue_disposition", waste));
        if (decision?.PostingId is Guid posting) links.Add(new("stock_posting", posting));
        if (decision?.MovementId is Guid movement) links.Add(new("stock_movement", movement));
        var status = decision is null ? "pending" : decision.PostingId is null ? "rejected" : "posted";
        return BusinessResult<WasteReplacementView>.Change(new(request, decision),
            new BusinessAudit(request.WasteId is null ? OverrunTarget : Target, request.Id, null, new { status, request.Quantity, request.ApprovedRevision },
                $"{(request.WasteId is null ? "Material overrun" : "Waste replacement")} {status}", links), location);
    }

    private static readonly BusinessFailure Stale = new(409, "control.staleReview", "The job or reviewed stock evidence changed. Review the current basis.");
    private static BusinessResult<WasteReplacementView> Reject(BusinessFailure failure) => BusinessResult<WasteReplacementView>.Reject(failure);
    private static string ReviewToken(WasteReplacementRequest request, Guid actor) =>
        OperationFingerprint.Compute(request.WasteId is null ? "ReviewJobOverrun" : "ReviewJobWasteReplacement", request.Id, new { actor, request.BasisToken, request.Quantity });
    private static bool ValidToken(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Meaningful(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) && CatalogueText.ValidText(reason, CatalogueText.NotesLength) && reason.Any(char.IsLetterOrDigit);
}