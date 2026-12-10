using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed record ReceiptCorrectionTarget(Guid MovementId, Guid PostingId, Guid MaterialId, Guid BaseUnitId,
    short Precision, decimal Received, decimal Corrected, bool IsEligible, bool HasLaterDeduction,
    decimal OnHand, decimal Reserved, long StockVersion, long PhysicalVersion)
{
    public decimal Remaining => Received - Corrected;
    public decimal Available => OnHand - Reserved;
    public string Token => OperationFingerprint.Compute("ReceiptCorrectionTarget", MovementId,
        new { Received, Corrected, HasLaterDeduction, BaseUnitId, Precision, OnHand, Reserved, StockVersion, PhysicalVersion });
}

public sealed record ReceiptCorrectionRequest(Guid Id, Guid MovementId, Guid MaterialId, Guid BaseUnitId,
    decimal Quantity, decimal OnHand, decimal Reserved, long StockVersion, long PhysicalVersion, string TargetToken,
    Guid RequestedBy, DateTimeOffset RequestedAt, Guid OperationReceiptId, string Reason,
    string DeliveryEvidenceReference, string ReconciliationReference);

public sealed record ReceiptCorrectionDecision(Guid RequestId, Guid ActorId, DateTimeOffset RecordedAt,
    Guid OperationReceiptId, string Reason, Guid? PostingId, Guid? MovementId);

public sealed record ReceiptCorrectionRecord(ReceiptCorrectionRequest Request, ReceiptCorrectionDecision? Decision)
{
    public string Status => Decision is null ? "pending" : Decision.PostingId is not null ? "posted" : "rejected";
    public long Version => Decision is null ? 1 : 2;
}

public sealed record ReceiptCorrectionView(ReceiptCorrectionRecord Record, ReceiptCorrectionTarget? CurrentTarget,
    string? ReviewToken, string? ApprovalBlocker);

public sealed record ReceiptCorrectionSummary(Guid Id, Guid MovementId, Guid MaterialId, decimal Quantity,
    Guid RequestedBy, DateTimeOffset RequestedAt, string Status);

public sealed record ReceiptCorrectionInput(Guid MovementId, decimal Quantity, long StockVersion, long PhysicalVersion,
    string TargetToken, string Reason, string DeliveryEvidenceReference, string ReconciliationReference);

public interface IReceiptCorrectionStore
{
    Task<ReceiptCorrectionTarget?> TargetAsync(Guid id, CancellationToken ct);
    Task<ReceiptCorrectionRecord?> RequestAsync(Guid id, Guid? requester, CancellationToken ct);
    Task<StockPage<ReceiptCorrectionSummary>> ListAsync(Guid? requester, string? status, int offset, int size, CancellationToken ct);
    Task InsertAsync(ReceiptCorrectionRequest request, CancellationToken ct);
    Task InsertAsync(ReceiptCorrectionDecision decision, CancellationToken ct);
}

public sealed class ReceiptCorrections(IReceiptCorrectionStore store, IStockWriter stock, IBusinessOperations operations,
    StaffAuthorization authorization)
{
    public const string TargetType = "correction_request";
    public static readonly BusinessAction Create = new("CreateCorrectionRequest", PermissionKeys.StockCorrectionRequest,
        TargetType, BusinessResponseScope.StockReceipt);
    public static readonly BusinessAction Approve = new("ApproveCorrectionRequest", PermissionKeys.StockCorrectionApprove,
        TargetType, BusinessResponseScope.StockReceipt, [PermissionKeys.DirectorDecide]);
    public static readonly BusinessAction Reject = Approve with { Name = "RejectCorrectionRequest" };

    private static readonly BusinessFailure Stale = new(409, "control.staleReview", "The receipt or stock basis changed. Review fresh evidence.");
    private static readonly BusinessFailure Related = new(409, "correction.laterDeduction", "A later stock deduction prevents safe attribution to this receipt.");
    private static readonly BusinessFailure Limit = new(409, "correction.sourceCapacity", "The quantity exceeds the uncorrected receipt quantity.");
    private static readonly BusinessFailure FreeStock = new(409, "stock.insufficientAvailable", "The correction exceeds available stock.");
    private static readonly BusinessFailure Ineligible = new(409, "control.variantUnavailable", "This receipt is ineligible for this correction.");

    public AccessDecision ReadAccess => CanReview ? AccessDecision.Allowed : Create.Check(authorization.Actor);
    public AccessDecision ListAccess(bool review) => (review ? Approve : Create).Check(authorization.Actor);
    private bool CanReview => Approve.Check(authorization.Actor) == AccessDecision.Allowed;

    public Task<ReceiptCorrectionTarget?> ReadTargetAsync(Guid id, CancellationToken ct) => store.TargetAsync(id, ct);

    public Task<StockPage<ReceiptCorrectionSummary>> ListAsync(bool review, string? status, int offset, int size, CancellationToken ct) =>
        store.ListAsync(review ? null : authorization.Actor!.UserId, status, offset, size, ct);

    public async Task<ReceiptCorrectionView?> ReadAsync(Guid id, CancellationToken ct)
    {
        var actor = authorization.Actor!;
        var reviewer = CanReview;
        var record = await store.RequestAsync(id, reviewer ? null : actor.UserId, ct);
        if (record is null) return null;
        if (record.Decision is not null || !reviewer || record.Request.RequestedBy == actor.UserId)
            return new(record, null, null, null);
        var target = await store.TargetAsync(record.Request.MovementId, ct);
        var blocked = ApprovalFailure(record.Request, target);
        return new(record, target, blocked is null ? ReviewToken(record.Request, actor.UserId) : null, blocked?.Code);
    }

    public Task<BusinessResult<ReceiptCorrectionView>> CreateAsync(Guid key, ReceiptCorrectionInput input, CancellationToken ct)
    {
        if (input.MovementId == Guid.Empty || input.Quantity <= 0 || !QuantityLimits.FitsPrecision(input.Quantity, QuantityLimits.MaximumPrecision)
            || input.PhysicalVersion < 0 || input.StockVersion < input.PhysicalVersion || !ValidToken(input.TargetToken)
            || !ValidText(input.Reason, 1000) || !ValidText(input.DeliveryEvidenceReference, 128)
            || !ValidText(input.ReconciliationReference, 128))
            return Task.FromResult(Deny(BusinessFailure.Invalid("body", "Supply a valid receipt basis, positive quantity and verified delivery and reconciliation evidence.")));

        var payload = input with { Reason = input.Reason.Trim(), DeliveryEvidenceReference = input.DeliveryEvidenceReference.Trim(),
            ReconciliationReference = input.ReconciliationReference.Trim() };
        return operations.ExecuteAsync(new BusinessOperation(key, Create.Name), payload, async (tx, token) =>
        {
            var discovered = await store.TargetAsync(payload.MovementId, token);
            if (discovered is null) return Deny(BusinessFailure.NotFound);
            var locked = await stock.LockAsync(new StockLockPlan([discovered.MaterialId]), token);
            if (locked.Failure is { } failure) return Deny(failure);
            var target = await store.TargetAsync(payload.MovementId, token);
            if (target is null || target.MaterialId != discovered.MaterialId || target.StockVersion != payload.StockVersion
                || target.PhysicalVersion != payload.PhysicalVersion || target.Token != payload.TargetToken)
                return Deny(Stale);
            if (TargetFailure(target, payload.Quantity) is { } blocked) return Deny(blocked);

            var request = new ReceiptCorrectionRequest(Guid.NewGuid(), target.MovementId, target.MaterialId, target.BaseUnitId,
                payload.Quantity, target.OnHand, target.Reserved, target.StockVersion, target.PhysicalVersion, target.Token,
                tx.Actor.UserId, tx.RecordedAt, tx.ReceiptId, payload.Reason, payload.DeliveryEvidenceReference, payload.ReconciliationReference);
            await store.InsertAsync(request, token);
            return Changed(new ReceiptCorrectionRecord(request, null), target, $"/api/v1/stock/corrections/{request.Id}");
        }, ct);
    }

    public Task<BusinessResult<ReceiptCorrectionView>> DecideAsync(Guid key, Guid id, long version, string? proof, string reason,
        bool approve, CancellationToken ct)
    {
        if (id == Guid.Empty || version < 1 || !ValidText(reason, 1000) || (approve ? !ValidToken(proof) : proof is not null))
            return Task.FromResult(Deny(BusinessFailure.Invalid("body", "Supply the reviewed version and decision reason.")));
        var action = approve ? Approve : Reject;
        var normalized = reason.Trim();
        return operations.ExecuteAsync(new BusinessOperation(key, action.Name, id), new { version, proof, reason = normalized },
            async (tx, token) =>
            {
                var discovered = await store.RequestAsync(id, null, token);
                if (discovered is null) return Deny(BusinessFailure.NotFound);
                var locked = await stock.LockAsync(new StockLockPlan([discovered.Request.MaterialId]), token);
                if (locked.Failure is { } failure) return Deny(failure);
                var current = await store.RequestAsync(id, null, token);
                if (current is null) return Deny(BusinessFailure.NotFound);
                var request = current.Request;
                var decision = IndependentApproval.Check(tx.Actor, ApprovalKind.Correction, request.RequestedBy);
                if (decision != AccessDecision.Allowed) return Deny(BusinessFailure.Denied(decision));
                if (current.Decision is not null || current.Version != version) return Deny(BusinessFailure.StaleVersion);

                StagedPosting? applied = null;
                var target = await store.TargetAsync(request.MovementId, token);
                if (approve)
                {
                    if (ApprovalFailure(request, target) is { } blocked) return Deny(blocked);
                    if (proof != ReviewToken(request, tx.Actor.UserId)) return Deny(Stale);
                    var result = stock.StagePhysical(tx, new PhysicalPostingDraft(PhysicalPostingKind.ReceiptCorrection,
                        [new(request.MaterialId, request.BaseUnitId, -request.Quantity)], Reason: "Approved receipt correction"));
                    if (result.RecomputeResources) return BusinessResult<ReceiptCorrectionView>.ResourcesChanged();
                    if (result.Failure is { } postingFailure) return Deny(postingFailure);
                    applied = result.Posting!;
                }

                var stored = new ReceiptCorrectionDecision(id, tx.Actor.UserId, tx.RecordedAt, tx.ReceiptId, normalized,
                    applied?.PostingId, applied?.MovementIds.Single());
                await store.InsertAsync(stored, token);
                return Changed(new ReceiptCorrectionRecord(request, stored), target);
            }, ct);
    }

    private static BusinessFailure? ApprovalFailure(ReceiptCorrectionRequest request, ReceiptCorrectionTarget? target) =>
        target is null || target.Token != request.TargetToken || target.StockVersion != request.StockVersion
            || target.PhysicalVersion != request.PhysicalVersion ? Stale : TargetFailure(target, request.Quantity);

    private static BusinessFailure? TargetFailure(ReceiptCorrectionTarget target, decimal quantity)
    {
        if (!target.IsEligible) return Ineligible;
        if (!QuantityLimits.FitsPrecision(quantity, target.Precision))
            return BusinessFailure.Invalid("quantity", "Use the approved material precision.", "quantity.precision");
        if (target.HasLaterDeduction) return Related;
        if (quantity > target.Remaining) return Limit;
        return quantity > target.Available ? FreeStock : null;
    }

    private static string ReviewToken(ReceiptCorrectionRequest request, Guid reviewer) =>
        OperationFingerprint.Compute("ReceiptCorrectionReview", request.Id, new { reviewer, request.TargetToken, request.Quantity });

    private static bool ValidToken(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool ValidText(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && CatalogueText.ValidText(value, limit) && value.Any(char.IsLetterOrDigit);

    private static BusinessResult<ReceiptCorrectionView> Deny(BusinessFailure failure) => BusinessResult<ReceiptCorrectionView>.Reject(failure);

    private static BusinessResult<ReceiptCorrectionView> Changed(ReceiptCorrectionRecord record, ReceiptCorrectionTarget? target,
        string? location = null)
    {
        var request = record.Request;
        var decision = record.Decision;
        List<OperationReference> links = [new("stock_movement", request.MovementId), new("material", request.MaterialId)];
        if (target is not null) links.Add(new("stock_posting", target.PostingId));
        if (decision?.PostingId is { } posting) links.Add(new("stock_posting", posting));
        if (decision?.MovementId is { } movement) links.Add(new("stock_movement", movement));
        var before = new { onHand = request.OnHand, reserved = request.Reserved, available = request.OnHand - request.Reserved };
        var onHand = decision?.PostingId is not null ? request.OnHand - request.Quantity : request.OnHand;
        var after = new { status = record.Status, quantity = request.Quantity, onHand, reserved = request.Reserved, available = onHand - request.Reserved };
        return BusinessResult<ReceiptCorrectionView>.Change(new(record, null, null, null),
            new(TargetType, request.Id, before, after, decision?.Reason ?? request.Reason, links), location);
    }
}
