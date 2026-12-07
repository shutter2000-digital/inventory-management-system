using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed class StockControlReads(IStockControlStore store, StaffAuthorization authorization)
{
    public AccessDecision ListAccess(bool waste, bool review) =>
        (review ? StockControlAccess.Review(waste) : StockControlAccess.Submit(waste)).Check(authorization.Actor);

    public AccessDecision DetailAccess(bool waste) => ListAccess(waste, true) == AccessDecision.Allowed
        ? AccessDecision.Allowed : ListAccess(waste, false);

    public Task<StockPage<StockControlSummary>> ListAsync(bool waste, StockControlPageQuery query, CancellationToken ct) =>
        store.ListAsync(waste, query.Review ? null : authorization.Actor!.UserId, query, ct);

    public async Task<StockControlDetail<WriteOffBasis, WriteOffEffect>?> WriteOffAsync(Guid id, CancellationToken ct)
    {
        var actor = authorization.Actor!;
        var reviewer = ListAccess(false, true) == AccessDecision.Allowed;
        var row = await store.ReadWriteOffAsync(id, reviewer ? null : actor.UserId, ct);
        return row is null ? null : WriteOffDetail(row.Request, row.Summary, row.Decision, row.Effect,
            CanReview(row.Request, actor, reviewer) ? actor.UserId : null, row.Balance);
    }

    public async Task<StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>?> WasteAsync(Guid id, CancellationToken ct)
    {
        var actor = authorization.Actor!;
        var reviewer = ListAccess(true, true) == AccessDecision.Allowed;
        var row = await store.ReadWasteAsync(id, reviewer ? null : actor.UserId, ct);
        return row is null ? null : WasteDetail(row.Request, row.Summary, row.Decision, row.Effect,
            CanReview(row.Request, actor, reviewer) ? actor.UserId : null, row.Source);
    }

    public Task<PostIssueWasteSourceContext?> SourceAsync(Guid issueId, CancellationToken ct) =>
        store.ReadSourceAsync(issueId, ct);

    private static bool CanReview(StockControlRequest request, StaffActor actor, bool reviewer) =>
        reviewer && request.Status == StockControlRequest.Pending && actor.UserId != request.RequestedBy;

    internal static StockControlSummary Summary(StockControlRequest request, string family, StockActor requester,
        StockControlMaterial material, StockControlJob? job, StockControlDecisionView? decision) =>
        new(request.Id, family, request.Status, request.Version, requester, request.RequestedAt,
            request.Quantity, material, job, decision?.DecidedAt);

    internal static StockControlDetail<WriteOffBasis, WriteOffEffect> WriteOffDetail(StockWriteOffRequest request,
        StockControlSummary summary, StockControlDecisionView? decision, WriteOffEffect? effect,
        Guid? reviewer = null, StockBalanceView? current = null)
    {
        var blocker = reviewer is null ? null
            : current is null || !MatchesWriteOff(request, current.State) ? "control.staleReview"
            : !current.Labels.Active || !current.State.OpeningEstablished ? "control.variantUnavailable"
            : request.Quantity > current.State.Available ? "stock.insufficientAvailable" : null;
        OperationReference[] references = effect is null
            ? [new(StockControlAccess.WriteOffTarget, request.Id), new("material", request.MaterialId)]
            : [new(StockControlAccess.WriteOffTarget, request.Id), new("material", request.MaterialId),
               new("stock_posting", effect.PostingId), new("stock_movement", effect.MovementId)];

        return new(summary, request.Reason, new(request.EvidenceKind, request.EvidenceReference), request.SupersedesRequestId,
            new(request.ReviewedOnHand, request.ReviewedReserved, request.StockVersion, request.PhysicalVersion, request.InspectionNote),
            reviewer is Guid id ? ApprovalToken(request, id) : null, blocker, decision, effect, references);
    }

    internal static StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect> WasteDetail(PostIssueWasteRequest request,
        StockControlSummary summary, StockControlDecisionView? decision, PostIssueWasteEffect? effect,
        Guid? reviewer = null, PostIssueWasteSourceContext? source = null)
    {
        var blocker = reviewer is null ? null
            : source is null || !MatchesWaste(request, source) ? "control.staleReview"
            : source.Blocker ?? (source.Capacity.CanDispose(request.Quantity) ? null : "stock.dispositionCapacity");
        List<OperationReference> references =
        [
            new(StockControlAccess.WasteTarget, request.Id), new("material", request.MaterialId), new("job", request.JobId),
            new("job_requirement", request.RequirementId), new("stock_movement", request.IssueMovementId)
        ];
        if (effect is not null) references.Add(new("issue_disposition", effect.DispositionId));
        return new(summary, request.Reason, new(request.EvidenceKind, request.EvidenceReference), request.SupersedesRequestId,
            new(request.IssueMovementId, request.RequirementId, request.JobVersion,
                new(request.IssuedQuantity, request.ReturnedQuantity, request.WasteQuantity), request.VerificationNote),
            reviewer is Guid id ? ApprovalToken(request, id) : null, blocker, decision, effect, references);
    }

    internal static bool MatchesWriteOff(StockWriteOffRequest request, StockState state) =>
        state.Version == request.StockVersion && state.PhysicalVersion == request.PhysicalVersion
        && state.OnHand == request.ReviewedOnHand && state.Reserved == request.ReviewedReserved;

    internal static bool MatchesWaste(PostIssueWasteRequest request, PostIssueWasteSourceContext source) =>
        source.SourceToken == request.SourceToken && source.JobVersion == request.JobVersion
        && source.Issue.MovementId == request.IssueMovementId && source.Issue.JobId == request.JobId
        && source.Issue.RequirementId == request.RequirementId && source.Issue.MaterialId == request.MaterialId
        && source.Issue.BaseUnitId == request.BaseUnitId && source.Issue.QuantityPrecision == request.QuantityPrecision;

    internal static string ApprovalToken(StockControlRequest request, Guid reviewer)
    {
        object basis = request switch
        {
            StockWriteOffRequest writeOff => new { writeOff.StockVersion, writeOff.PhysicalVersion,
                writeOff.ReviewedOnHand, writeOff.ReviewedReserved, writeOff.InspectionNote },
            PostIssueWasteRequest waste => new { waste.IssueMovementId, waste.JobId, waste.RequirementId, waste.JobVersion,
                waste.SourceToken, waste.IssuedQuantity, waste.ReturnedQuantity, waste.WasteQuantity, waste.VerificationNote },
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };
        return OperationFingerprint.Compute("ReviewStockControl", request.Id, new
        {
            request.Status, request.Version, request.RequestedBy, request.MaterialId, request.BaseUnitId,
            request.QuantityPrecision, request.Quantity, request.EvidenceKind, request.EvidenceReference,
            request.Reason, request.SupersedesRequestId, reviewer, basis
        });
    }
}
