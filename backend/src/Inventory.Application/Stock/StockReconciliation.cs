using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed record RecordStockCountInput(Guid MaterialId, decimal ObservedQuantity, long ExpectedPhysicalVersion, string? Notes);
public sealed record RequestAdjustmentInput(Guid CountId, string Reason);
public sealed record DecideAdjustmentInput(long ExpectedVersion, string Reason);

public sealed record ReconciliationPageQuery(int Offset, int Limit, bool Descending, Guid? MaterialId,
    string? Status, DateTimeOffset? From, DateTimeOffset? Until);

public sealed record StockCountView(Guid Id, Guid MaterialId, Guid BaseUnitId, short QuantityPrecision,
    decimal ObservedQuantity, decimal ExpectedOnHand, decimal Difference, long PhysicalVersionAtCount,
    Guid CountedBy, DateTimeOffset CountedAt, DateTimeOffset RecordedAt, string? Notes)
{
    public static StockCountView From(StockCount count) => new(count.Id, count.MaterialId, count.BaseUnitId,
        count.QuantityPrecision, count.ObservedQuantity, count.ExpectedOnHand, count.Difference, count.PhysicalVersionAtCount,
        count.CountedBy, count.CountedAt, count.RecordedAt, count.Notes);
}

public sealed record AdjustmentView(Guid Id, Guid CountId, Guid MaterialId, Guid BaseUnitId, short QuantityPrecision,
    decimal ObservedQuantity, decimal ExpectedOnHand, long PhysicalVersionAtCount, decimal QuantityDelta,
    string Reason, string Status, Guid RequestedBy, DateTimeOffset RequestedAt, Guid? DecidedBy,
    DateTimeOffset? DecidedAt, string? DecisionReason, long Version, Guid? PostingId)
{
    public static AdjustmentView From(AdjustmentRequest request, StockCount count, Guid? postingId = null) =>
        new(request.Id, count.Id, count.MaterialId, count.BaseUnitId, count.QuantityPrecision,
            count.ObservedQuantity, count.ExpectedOnHand, count.PhysicalVersionAtCount, request.QuantityDelta,
            request.Reason, request.Status, request.RequestedBy, request.RequestedAt, request.DecidedBy,
            request.DecidedAt, request.DecisionReason, request.Version, postingId);
}

public interface IStockReconciliationStore
{
    Task<StockCount?> FindCountAsync(Guid id, CancellationToken ct);
    Task<StockPage<StockCountView>> ListCountsAsync(ReconciliationPageQuery query, CancellationToken ct);
    Task<AdjustmentView?> ReadAdjustmentAsync(Guid id, CancellationToken ct);
    Task<StockPage<AdjustmentView>> ListAdjustmentsAsync(ReconciliationPageQuery query, CancellationToken ct);
    Task<StockCount?> FindAdjustmentCountAsync(Guid adjustmentId, CancellationToken ct);
    Task<AdjustmentRequest?> LockAdjustmentAsync(Guid id, CancellationToken ct);
    Task<bool> HasOpenOrPostedRequestAsync(Guid countId, CancellationToken ct);
    Task<bool> HasVerifiedOpeningAsync(Guid materialId, CancellationToken ct);
    void AddCount(StockCount count);
    void AddAdjustment(AdjustmentRequest request);
}

public sealed class StockReconciliationCommands(IBusinessOperations operations, IStockWriter stock,
    IStockReader stockReader, IStockReconciliationStore store, StaffAuthorization authorization)
{
    public const string Record = "RecordStockCount";
    public const string Request = "RequestStockAdjustment";
    public const string Approve = "ApproveStockAdjustment";
    public const string Reject = "RejectStockAdjustment";
    public const string CountTarget = "stock_count";
    public const string AdjustmentTarget = "adjustment_request";

    public static BusinessAction RecordAction { get; } =
        new(Record, PermissionKeys.CountsRecord, CountTarget, AdditionalPermissions: [PermissionKeys.CountsRead]);
    public static BusinessAction RequestAction { get; } =
        new(Request, PermissionKeys.AdjustmentsRequest, AdjustmentTarget, AdditionalPermissions: [PermissionKeys.AdjustmentsRead]);
    public static BusinessAction ApproveAction { get; } =
        new(Approve, PermissionKeys.AdjustmentsApprove, AdjustmentTarget, AdditionalPermissions: [PermissionKeys.AdjustmentsRead]);
    public static BusinessAction RejectAction { get; } =
        new(Reject, PermissionKeys.AdjustmentsApprove, AdjustmentTarget, AdditionalPermissions: [PermissionKeys.AdjustmentsRead]);

    private static readonly BusinessFailure StaleCount = new(409, "count.stale", "Physical stock changed. Record a fresh count.");
    private static readonly BusinessFailure Precision = BusinessFailure.Invalid("observedQuantity",
        "Use the material's approved quantity precision.", "quantity.precision");

    public async Task<BusinessResult<StockCountView>> RecordAsync(Guid key, RecordStockCountInput input, CancellationToken ct)
    {
        var access = RecordAction.Check(authorization.Actor);
        if (access != AccessDecision.Allowed)
            return BusinessResult<StockCountView>.Reject(BusinessFailure.Denied(access));
        if (input.MaterialId == Guid.Empty)
            return BusinessResult<StockCountView>.Reject(BusinessFailure.Invalid("materialId", "Choose a material."));
        if (input.ExpectedPhysicalVersion < 0)
            return BusinessResult<StockCountView>.Reject(BusinessFailure.Invalid("expectedPhysicalVersion", "Use a nonnegative physical version."));
        if (!QuantityLimits.ValidThreshold(input.ObservedQuantity))
            return BusinessResult<StockCountView>.Reject(BusinessFailure.Invalid("observedQuantity", "Count a nonnegative quantity.", "quantity.invalid"));
        if (!CatalogueText.ValidText(input.Notes, CatalogueText.NotesLength))
            return BusinessResult<StockCountView>.Reject(BusinessFailure.Invalid("notes", "Use at most 1000 characters."));

        // Validate the submitted scale before the fingerprint normalizes equivalent decimal quantities.
        var precisions = await stockReader.PrecisionsAsync([input.MaterialId], ct);
        if (precisions.TryGetValue(input.MaterialId, out var precision) && !QuantityLimits.FitsPrecision(input.ObservedQuantity, precision))
            return BusinessResult<StockCountView>.Reject(Precision);

        var payload = input with { Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim() };
        return await operations.ExecuteAsync(new BusinessOperation(key, Record), payload, async (tx, token) =>
        {
            var locked = await stock.LockAsync(new StockLockPlan([payload.MaterialId]), token);
            if (locked.Failure is { } failure) return BusinessResult<StockCountView>.Reject(failure);
            var position = locked.Positions.Single();
            if (await CheckPositionAsync(position, token) is { } ineligible)
                return BusinessResult<StockCountView>.Reject(ineligible);
            if (position.State.PhysicalVersion != payload.ExpectedPhysicalVersion)
                return BusinessResult<StockCountView>.Reject(StaleCount with { Field = "expectedPhysicalVersion" });
            if (!QuantityLimits.FitsPrecision(payload.ObservedQuantity, position.Precision))
                return BusinessResult<StockCountView>.Reject(Precision);

            var count = new StockCount(Guid.NewGuid(), position.MaterialId, position.BaseUnitId, position.Precision,
                payload.ObservedQuantity, position.State, tx.Actor.UserId, tx.ReceiptId, tx.RecordedAt, payload.Notes);
            store.AddCount(count);
            var view = StockCountView.From(count);
            return BusinessResult<StockCountView>.Change(view,
                new BusinessAudit(CountTarget, count.Id, null, view, payload.Notes, [new("material", count.MaterialId)]),
                $"/api/v1/stock/counts/{count.Id}");
        }, ct);
    }

    public Task<BusinessResult<AdjustmentView>> RequestAsync(Guid key, RequestAdjustmentInput input, CancellationToken ct)
    {
        if (input.CountId == Guid.Empty)
            return Task.FromResult(Failure(BusinessFailure.Invalid("countId", "Choose a stock count.")));
        if (!ValidReason(input.Reason))
            return Task.FromResult(Failure(ReasonRequired));

        var payload = input with { Reason = input.Reason.Trim() };
        return operations.ExecuteAsync(new BusinessOperation(key, Request), payload, async (tx, token) =>
        {
            var count = await store.FindCountAsync(payload.CountId, token);
            if (count is null) return Failure(BusinessFailure.NotFound);
            var locked = await stock.LockAsync(new StockLockPlan([count.MaterialId]), token);
            if (locked.Failure is { } failure) return Failure(failure);
            var position = locked.Positions.Single();
            if (await CheckPositionAsync(position, token) is { } ineligible) return Failure(ineligible);
            if (count.Difference == 0)
                return Failure(new BusinessFailure(409, "adjustment.noDiscrepancy", "This count has no discrepancy."));
            if (!MatchesCount(position, count)) return Failure(StaleCount);
            if (await store.HasOpenOrPostedRequestAsync(count.Id, token))
                return Failure(new BusinessFailure(409, "adjustment.requestExists", "A pending or posted adjustment already uses this count."));

            var request = new AdjustmentRequest(Guid.NewGuid(), count, payload.Reason, tx.Actor.UserId, tx.ReceiptId, tx.RecordedAt);
            store.AddAdjustment(request);
            var view = AdjustmentView.From(request, count);
            return BusinessResult<AdjustmentView>.Change(view,
                new BusinessAudit(AdjustmentTarget, request.Id, null, view, request.Reason,
                    [new(CountTarget, count.Id), new("material", count.MaterialId)]),
                $"/api/v1/stock/adjustments/{request.Id}");
        }, ct);
    }

    public Task<BusinessResult<AdjustmentView>> DecideAsync(Guid key, Guid id, DecideAdjustmentInput input, bool approve,
        CancellationToken ct)
    {
        if (input.ExpectedVersion < 0)
            return Task.FromResult(Failure(BusinessFailure.Invalid("expectedVersion", "Use a nonnegative request version.")));
        if (!ValidReason(input.Reason))
            return Task.FromResult(Failure(ReasonRequired));

        var payload = input with { Reason = input.Reason.Trim() };
        return operations.ExecuteAsync(new BusinessOperation(key, approve ? Approve : Reject, id), payload, async (tx, token) =>
        {
            // The count link is immutable. Discover the material before locking the request.
            var count = await store.FindAdjustmentCountAsync(id, token);
            if (count is null) return Failure(BusinessFailure.NotFound);
            var locked = await stock.LockAsync(new StockLockPlan([count.MaterialId]), token);
            if (locked.Failure is { } failure) return Failure(failure);
            var request = await store.LockAdjustmentAsync(id, token);
            if (request is null) return Failure(BusinessFailure.NotFound);
            var access = IndependentApproval.Check(tx.Actor, ApprovalKind.Adjustment, request.RequestedBy);
            if (access != AccessDecision.Allowed) return Failure(BusinessFailure.Denied(access));
            if (request.Version != payload.ExpectedVersion) return Failure(BusinessFailure.StaleVersion);
            if (request.Status != AdjustmentRequest.Pending)
                return Failure(new BusinessFailure(409, "adjustment.invalidState", "Only pending adjustments can be decided."));

            var before = AdjustmentView.From(request, count);
            StagedPosting? posting = null;
            if (approve)
            {
                var position = locked.Positions.Single();
                if (await CheckPositionAsync(position, token) is { } ineligible) return Failure(ineligible);
                if (!MatchesCount(position, count)) return Failure(StaleCount);
                if (count.ObservedQuantity < position.State.Reserved)
                    return Failure(new BusinessFailure(409, "adjustment.reservedConflict",
                        "Resolve outstanding reservations before approving this adjustment."));
                var draft = new PhysicalPostingDraft(PhysicalPostingKind.Adjustment,
                    [new(count.MaterialId, count.BaseUnitId, request.QuantityDelta)], Reason: payload.Reason, AdjustmentRequestId: id);
                var staged = stock.StagePhysical(tx, draft);
                if (staged.Failure is { } postingFailure) return Failure(postingFailure);
                if (staged.RecomputeResources) return BusinessResult<AdjustmentView>.ResourcesChanged();
                posting = staged.Posting!;
            }

            request.Decide(approve, payload.Reason, tx.Actor.UserId, tx.ReceiptId, tx.RecordedAt);
            var view = AdjustmentView.From(request, count, posting?.PostingId);
            OperationReference[] related = posting is null
                ? [new(CountTarget, count.Id), new("material", count.MaterialId)]
                : [new(CountTarget, count.Id), new("material", count.MaterialId), new("stock_posting", posting.PostingId),
                    new("stock_movement", posting.MovementIds.Single())];
            return BusinessResult<AdjustmentView>.Change(view,
                new BusinessAudit(AdjustmentTarget, id, new { Request = before, Position = posting?.Positions.Single().Before },
                    new { Request = view, Position = posting?.Positions.Single().After }, payload.Reason, related));
        }, ct);
    }

    private async Task<BusinessFailure?> CheckPositionAsync(LockedStockPosition position, CancellationToken ct)
    {
        if (!position.Active)
            return new(409, "stock.materialInactive", "Choose an active material.");
        if (!position.State.OpeningEstablished || !await store.HasVerifiedOpeningAsync(position.MaterialId, ct))
            return new(409, "stock.openingRequired", "Establish approved opening before recording or applying a count.");
        return null;
    }

    private static bool MatchesCount(LockedStockPosition position, StockCount count) =>
        position.State.PhysicalVersion == count.PhysicalVersionAtCount && position.State.OnHand == count.ExpectedOnHand
        && position.BaseUnitId == count.BaseUnitId && position.Precision == count.QuantityPrecision;

    private static readonly BusinessFailure ReasonRequired = BusinessFailure.Invalid("reason", "Enter a meaningful reason of up to 1000 characters.");
    private static bool ValidReason(string? reason) => reason is not null &&
        CatalogueText.ValidText(reason, CatalogueText.NotesLength) && reason.Any(char.IsLetterOrDigit);
    private static BusinessResult<AdjustmentView> Failure(BusinessFailure failure) => BusinessResult<AdjustmentView>.Reject(failure);
}
