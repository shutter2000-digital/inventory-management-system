using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;
using static Inventory.Application.Stock.StockControlAccess;
using static Inventory.Application.Stock.StockControlReads;

namespace Inventory.Application.Stock;

public sealed class StockControlCommands(IBusinessOperations operations, IStockWriter stock,
    IStockReader reader, IStockControlStore store, StaffAuthorization authorization)
{
    private const string WriteOffPath = "/api/v1/stock/write-off-requests";
    private const string WastePath = "/api/v1/stock/post-issue-waste-requests";
    private static readonly BusinessFailure Stale = new(409, "control.staleReview", "The reviewed evidence changed. Review current stock and submit a fresh request.");
    private static readonly BusinessFailure Decided = new(409, "control.requestDecided", "This request already has a decision.");
    private static readonly BusinessFailure Capacity = new(409, "stock.dispositionCapacity", "The quantity exceeds the original issue's remaining capacity.");
    private static readonly BusinessFailure Available = new(409, "stock.insufficientAvailable", "The write-off exceeds available stock. Resolve reservations separately.");
    private static readonly BusinessFailure Variant = new(409, "control.variantUnavailable", "Post-issue waste requires an ordinary original issue on an active job.");
    private static readonly BusinessFailure InvalidPredecessor = BusinessFailure.Invalid("supersedesRequestId",
        "Choose your rejected request for the same source that has no successor.");

    public async Task<BusinessResult<StockControlDetail<WriteOffBasis, WriteOffEffect>>> CreateWriteOffAsync(
        Guid key, WriteOffInput input, CancellationToken ct)
    {
        var access = WriteOffSubmit.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject<WriteOffBasis, WriteOffEffect>(BusinessFailure.Denied(access));
        if (input.MaterialId == Guid.Empty)
            return Reject<WriteOffBasis, WriteOffEffect>(BusinessFailure.Invalid("materialId", "Choose a material."));
        if (input.ExpectedPhysicalVersion < 0 || input.ExpectedStockVersion < input.ExpectedPhysicalVersion)
            return Reject<WriteOffBasis, WriteOffEffect>(BusinessFailure.Invalid("expectedStockVersion", "Use both current stock revisions."));
        if (ValidateCreate(input.Quantity, input.Reason, input.Evidence, input.InspectionNote, "inspectionNote", input.SupersedesRequestId)
            is { } invalid)
            return Reject<WriteOffBasis, WriteOffEffect>(invalid);
        var precisions = await reader.PrecisionsAsync([input.MaterialId], ct);
        if (precisions.TryGetValue(input.MaterialId, out var precision) && !QuantityLimits.FitsPrecision(input.Quantity, precision))
            return Reject<WriteOffBasis, WriteOffEffect>(JobReservationCommands.InvalidPrecision("quantity"));

        var payload = input with { Reason = input.Reason.Trim(), InspectionNote = input.InspectionNote.Trim(),
            Evidence = input.Evidence with { Reference = input.Evidence.Reference.Trim() } };
        return await operations.ExecuteAsync(new BusinessOperation(key, CreateWriteOff), payload, async (tx, token) =>
        {
            var locked = await stock.LockAsync(new StockLockPlan([payload.MaterialId]), token);
            if (locked.Failure is { } failure) return Reject<WriteOffBasis, WriteOffEffect>(failure);
            var position = locked.Positions.Single();
            if (await CheckPositionAsync(position, token) is { } ineligible) return Reject<WriteOffBasis, WriteOffEffect>(ineligible);
            if (position.State.Version != payload.ExpectedStockVersion || position.State.PhysicalVersion != payload.ExpectedPhysicalVersion)
                return Reject<WriteOffBasis, WriteOffEffect>(Stale);
            if (!QuantityLimits.FitsPrecision(payload.Quantity, position.Precision))
                return Reject<WriteOffBasis, WriteOffEffect>(JobReservationCommands.InvalidPrecision("quantity"));
            if (payload.Quantity > position.State.OnHand)
                return Reject<WriteOffBasis, WriteOffEffect>(new BusinessFailure(409, "stock.insufficientOnHand",
                    "The damaged quantity exceeds the recorded stock on hand. Review it through physical reconciliation."));
            if (payload.SupersedesRequestId is Guid previous &&
                !await store.CanSupersedeAsync(false, previous, tx.Actor.UserId, payload.MaterialId, token))
                return Reject<WriteOffBasis, WriteOffEffect>(InvalidPredecessor);

            var request = new StockWriteOffRequest
            {
                Id = Guid.NewGuid(), MaterialId = payload.MaterialId, BaseUnitId = position.BaseUnitId,
                QuantityPrecision = position.Precision, Quantity = payload.Quantity,
                RequestedBy = tx.Actor.UserId, RequestedAt = tx.RecordedAt, RequestOperationId = tx.ReceiptId,
                Reason = payload.Reason, EvidenceKind = payload.Evidence.Kind, EvidenceReference = payload.Evidence.Reference,
                SupersedesRequestId = payload.SupersedesRequestId, InspectionNote = payload.InspectionNote,
                ReviewedOnHand = position.State.OnHand, ReviewedReserved = position.State.Reserved,
                StockVersion = position.State.Version, PhysicalVersion = position.State.PhysicalVersion
            };
            store.Add(request);
            var material = await store.FindMaterialAsync(request.MaterialId, request.QuantityPrecision, token);
            var requester = await store.FindActorAsync(request.RequestedBy, token);
            var summary = Summary(request, "writeOff", requester, material!, null, null);
            return Changed(WriteOffDetail(request, summary, null, null), WriteOffTarget, null, WriteOffPath);
        }, ct);
    }

    public async Task<BusinessResult<StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>>> CreateWasteAsync(
        Guid key, PostIssueWasteInput input, CancellationToken ct)
    {
        var access = WasteSubmit.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(BusinessFailure.Denied(access));
        if (input.IssueMovementId == Guid.Empty)
            return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(BusinessFailure.Invalid("issueMovementId", "Choose an original job issue."));
        if (input.ExpectedJobVersion < 0 || !ValidToken(input.ExpectedSourceToken))
            return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(BusinessFailure.Invalid("expectedSourceToken", "Review the current source and job version."));
        if (ValidateCreate(input.Quantity, input.Reason, input.Evidence, input.VerificationNote, "verificationNote", input.SupersedesRequestId)
            is { } invalid)
            return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(invalid);

        var eligibleSources = await reader.OriginalIssuesAsync([input.IssueMovementId], jobScope: true, ct);
        if (eligibleSources.TryGetValue(input.IssueMovementId, out var original)
            && original.Ordinary && original.JobId.HasValue && !QuantityLimits.FitsPrecision(input.Quantity, original.QuantityPrecision))
            return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(JobReservationCommands.InvalidPrecision("quantity"));

        var payload = input with { Reason = input.Reason.Trim(), VerificationNote = input.VerificationNote.Trim(),
            Evidence = input.Evidence with { Reference = input.Evidence.Reference.Trim() } };
        return await operations.ExecuteAsync(new BusinessOperation(key, CreateWaste), payload, async (tx, token) =>
        {
            var discovered = await store.ReadSourceAsync(payload.IssueMovementId, token);
            if (discovered is null) return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(BusinessFailure.NotFound);
            var plan = new StockLockPlan([discovered.Material.Id], [discovered.Job.Id]);
            var locked = await stock.LockAsync(plan, token);
            if (locked.Failure is { } failure) return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(failure);

            var source = await store.ReadSourceAsync(payload.IssueMovementId, token);
            if (source is null || !plan.Matches(new StockLockPlan([source.Material.Id], [source.Job.Id])))
                return BusinessResult<StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>>.ResourcesChanged();
            if (source.Blocker is "control.variantUnavailable") return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(Variant);
            if (await CheckPositionAsync(locked.Positions.Single(), token) is { } ineligible)
                return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(ineligible);
            if (source.SourceToken != payload.ExpectedSourceToken || source.JobVersion != payload.ExpectedJobVersion)
                return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(Stale);
            if (!QuantityLimits.FitsPrecision(payload.Quantity, source.Issue.QuantityPrecision))
                return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(JobReservationCommands.InvalidPrecision("quantity"));
            if (!source.Capacity.CanDispose(payload.Quantity)) return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(Capacity);
            if (payload.SupersedesRequestId is Guid previous &&
                !await store.CanSupersedeAsync(true, previous, tx.Actor.UserId, payload.IssueMovementId, token))
                return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(InvalidPredecessor);

            var request = new PostIssueWasteRequest
            {
                Id = Guid.NewGuid(), MaterialId = source.Issue.MaterialId, BaseUnitId = source.Issue.BaseUnitId,
                QuantityPrecision = source.Issue.QuantityPrecision, Quantity = payload.Quantity,
                RequestedBy = tx.Actor.UserId, RequestedAt = tx.RecordedAt, RequestOperationId = tx.ReceiptId,
                Reason = payload.Reason, EvidenceKind = payload.Evidence.Kind, EvidenceReference = payload.Evidence.Reference,
                SupersedesRequestId = payload.SupersedesRequestId, VerificationNote = payload.VerificationNote,
                IssueMovementId = source.Issue.MovementId, JobId = source.Job.Id, RequirementId = source.Issue.RequirementId!.Value,
                JobVersion = source.JobVersion, SourceToken = source.SourceToken, IssuedQuantity = source.Capacity.IssuedQuantity,
                ReturnedQuantity = source.Capacity.ReturnedQuantity, WasteQuantity = source.Capacity.PostIssueWasteQuantity
            };
            store.Add(request);
            var requester = await store.FindActorAsync(request.RequestedBy, token);
            var summary = Summary(request, "postIssueWaste", requester, source.Material, source.Job, null);
            return Changed(WasteDetail(request, summary, null, null), WasteTarget, null, WastePath);
        }, ct);
    }

    public Task<BusinessResult<StockControlDetail<WriteOffBasis, WriteOffEffect>>> DecideWriteOffAsync(
        Guid key, Guid id, StockControlDecisionInput input, bool approve, CancellationToken ct)
    {
        if (ValidateDecision(id, input, approve) is { } invalid)
            return Task.FromResult(Reject<WriteOffBasis, WriteOffEffect>(invalid));

        var payload = input with { Reason = input.Reason.Trim() };
        return operations.ExecuteAsync(new BusinessOperation(key, approve ? ApproveWriteOff : RejectWriteOff, id), payload,
            async (tx, token) =>
            {
                var plan = await store.FindWriteOffAsync(id, token);
                if (plan is null) return Reject<WriteOffBasis, WriteOffEffect>(BusinessFailure.NotFound);
                var locked = await stock.LockAsync(new StockLockPlan([plan.MaterialId]), token);
                if (locked.Failure is { } failure) return Reject<WriteOffBasis, WriteOffEffect>(failure);

                var request = await store.LockWriteOffAsync(id, token);
                if (request is null || request.MaterialId != plan.MaterialId)
                    return BusinessResult<StockControlDetail<WriteOffBasis, WriteOffEffect>>.ResourcesChanged();
                if (CheckDecision(request, payload, tx.Actor) is { } blocked)
                    return Reject<WriteOffBasis, WriteOffEffect>(blocked);

                WriteOffEffect? effect = null;
                if (approve)
                {
                    var position = locked.Positions.Single();
                    if (await CheckPositionAsync(position, token) is { } ineligible)
                        return Reject<WriteOffBasis, WriteOffEffect>(ineligible);
                    if (!MatchesWriteOff(request, position.State) || request.BaseUnitId != position.BaseUnitId
                        || request.QuantityPrecision != position.Precision || ApprovalToken(request, tx.Actor.UserId) != payload.ReviewToken)
                        return Reject<WriteOffBasis, WriteOffEffect>(Stale);
                    if (request.Quantity > position.State.Available) return Reject<WriteOffBasis, WriteOffEffect>(Available);

                    var posting = stock.StagePhysical(tx, new PhysicalPostingDraft(PhysicalPostingKind.InStockWaste,
                        [new(request.MaterialId, request.BaseUnitId, -request.Quantity)], Reason: "Approved in-stock write-off",
                        WriteOffRequestId: request.Id));
                    if (posting.RecomputeResources)
                        return BusinessResult<StockControlDetail<WriteOffBasis, WriteOffEffect>>.ResourcesChanged();
                    if (posting.Failure is { } postingFailure) return Reject<WriteOffBasis, WriteOffEffect>(postingFailure);
                    var result = posting.Posting!;
                    var after = result.Positions.Single().After;
                    effect = new(result.PostingId, result.MovementIds.Single(), result.EffectiveDate, -request.Quantity,
                        after.OnHand, after.Reserved, after.Version, after.PhysicalVersion);
                }

                request.Decide(approve);
                store.Add(new StockWriteOffDecision
                {
                    RequestId = id, Outcome = request.Status, DecidedBy = tx.Actor.UserId, DecidedAt = tx.RecordedAt,
                    Reason = payload.Reason, ReviewTokenDigest = payload.ReviewToken, OperationReceiptId = tx.ReceiptId,
                    ResultingVersion = request.Version
                });
                var decision = await DecisionView(request, payload, tx, key, token);
                var material = await store.FindMaterialAsync(request.MaterialId, request.QuantityPrecision, token);
                var requester = await store.FindActorAsync(request.RequestedBy, token);
                var summary = Summary(request, "writeOff", requester, material!, null, decision);
                return Changed(WriteOffDetail(request, summary, decision, effect), WriteOffTarget, tx.Actor.UserId);
            }, ct);
    }

    public Task<BusinessResult<StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>>> DecideWasteAsync(
        Guid key, Guid id, StockControlDecisionInput input, bool approve, CancellationToken ct)
    {
        if (ValidateDecision(id, input, approve) is { } invalid)
            return Task.FromResult(Reject<PostIssueWasteBasis, PostIssueWasteEffect>(invalid));

        var payload = input with { Reason = input.Reason.Trim() };
        return operations.ExecuteAsync(new BusinessOperation(key, approve ? ApproveWaste : RejectWaste, id), payload,
            async (tx, token) =>
            {
                var plan = await store.FindWasteAsync(id, token);
                if (plan is null) return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(BusinessFailure.NotFound);
                var locked = await stock.LockAsync(new StockLockPlan([plan.MaterialId], [plan.JobId]), token);
                if (locked.Failure is { } failure) return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(failure);

                var source = await store.ReadSourceAsync(plan.IssueMovementId, token);
                var request = await store.LockWasteAsync(id, token);
                if (request is null || request.MaterialId != plan.MaterialId || request.JobId != plan.JobId
                    || request.IssueMovementId != plan.IssueMovementId)
                    return BusinessResult<StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect>>.ResourcesChanged();
                if (CheckDecision(request, payload, tx.Actor) is { } blocked)
                    return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(blocked);
                if (source is null)
                    return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(BusinessFailure.NotFound);

                if (approve)
                {
                    if (source.Blocker == "control.variantUnavailable") return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(Variant);
                    if (await CheckPositionAsync(locked.Positions.Single(), token) is { } ineligible)
                        return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(ineligible);
                    if (!MatchesWaste(request, source) || ApprovalToken(request, tx.Actor.UserId) != payload.ReviewToken)
                        return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(Stale);
                    if (!source.Capacity.CanDispose(request.Quantity))
                        return Reject<PostIssueWasteBasis, PostIssueWasteEffect>(Capacity);
                }

                request.Decide(approve);
                store.Add(new PostIssueWasteDecision
                {
                    RequestId = id, Outcome = request.Status, DecidedBy = tx.Actor.UserId, DecidedAt = tx.RecordedAt,
                    Reason = payload.Reason, ReviewTokenDigest = payload.ReviewToken, OperationReceiptId = tx.ReceiptId,
                    ResultingVersion = request.Version
                });
                var effect = approve
                    ? new PostIssueWasteEffect(stock.StagePostIssueWaste(tx, request), StockBusinessDate.At(tx.RecordedAt),
                        request.Quantity, source.Capacity with { PostIssueWasteQuantity = source.Capacity.PostIssueWasteQuantity + request.Quantity })
                    : null;
                var decision = await DecisionView(request, payload, tx, key, token);
                var requester = await store.FindActorAsync(request.RequestedBy, token);
                var summary = Summary(request, "postIssueWaste", requester, source.Material, source.Job, decision);
                return Changed(WasteDetail(request, summary, decision, effect), WasteTarget, tx.Actor.UserId);
            }, ct);
    }

    private async Task<StockControlDecisionView> DecisionView(StockControlRequest request,
        StockControlDecisionInput input, BusinessTransaction tx, Guid key, CancellationToken ct) =>
        new(request.Status, await store.FindActorAsync(tx.Actor.UserId, ct), tx.RecordedAt, input.Reason, key, request.Version);

    private async Task<BusinessFailure?> CheckPositionAsync(LockedStockPosition position, CancellationToken ct)
    {
        if (!position.Active) return new(409, "stock.materialInactive", "The material is archived.");
        if (!position.State.OpeningEstablished || !await store.HasVerifiedOpeningAsync(position.MaterialId, ct))
            return new(409, "stock.openingRequired", "Establish opening before recording a stock control request.");
        return null;
    }

    private static BusinessFailure? CheckDecision(StockControlRequest request, StockControlDecisionInput input, StaffActor actor)
    {
        var separation = IndependentApproval.Check(actor, ApprovalKind.StockControl, request.RequestedBy);
        if (separation == AccessDecision.SelfApproval)
            return new(403, "control.independentReviewerRequired", "A distinct appointed Director must decide this request.");
        if (separation != AccessDecision.Allowed) return BusinessFailure.Denied(separation);
        if (request.Status != StockControlRequest.Pending) return Decided;
        return request.Version != input.ExpectedVersion ? Stale : null;
    }

    private static BusinessFailure? ValidateCreate(decimal quantity, string reason, StockControlEvidence? evidence,
        string note, string noteField, Guid? supersedes)
    {
        if (JobReservationCommands.PositiveQuantityError(quantity, QuantityLimits.MaximumPrecision, "quantity") is { } invalid)
            return invalid;
        if (!Meaningful(reason)) return BusinessFailure.Invalid("reason", "Supply a meaningful reason of at most 1,000 characters.");
        if (!Meaningful(note)) return BusinessFailure.Invalid(noteField, "Record verified inspection or handling evidence of at most 1,000 characters.");
        if (evidence?.Kind != "inspection") return BusinessFailure.Invalid("evidence.kind", "Use inspection evidence.");
        if (!CatalogueText.ValidText(evidence.Reference, 128) || string.IsNullOrWhiteSpace(evidence.Reference))
            return BusinessFailure.Invalid("evidence.reference", "Supply a verifiable record reference of at most 128 characters.");
        return supersedes == Guid.Empty ? InvalidPredecessor : null;
    }

    private static BusinessFailure? ValidateDecision(Guid id, StockControlDecisionInput input, bool approve)
    {
        if (id == Guid.Empty) return BusinessFailure.NotFound;
        if (input.ExpectedVersion < 0) return BusinessFailure.Invalid("expectedVersion", "Use the reviewed request version.");
        if (approve ? !ValidToken(input.ReviewToken) : input.ReviewToken is not null)
            return BusinessFailure.Invalid("reviewToken", "Approval requires the current review token. Rejection uses the request version.");
        return Meaningful(input.Reason) ? null : BusinessFailure.Invalid("reason", "Supply a meaningful decision reason of at most 1,000 characters.");
    }

    private static bool Meaningful(string? value) =>
        !string.IsNullOrWhiteSpace(value) && CatalogueText.ValidText(value, CatalogueText.NotesLength) && value.Any(char.IsLetterOrDigit);

    private static bool ValidToken(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static BusinessResult<StockControlDetail<TBasis, TEffect>> Reject<TBasis, TEffect>(BusinessFailure failure) =>
        BusinessResult<StockControlDetail<TBasis, TEffect>>.Reject(failure);

    private static BusinessResult<StockControlDetail<TBasis, TEffect>> Changed<TBasis, TEffect>(
        StockControlDetail<TBasis, TEffect> detail, string type, Guid? decisionActor, string? collection = null)
    {
        var summary = detail.Summary;
        var audit = new BusinessAudit(type, summary.Id, null, new
        {
            MaterialId = summary.Material.Id, JobId = summary.Job?.Id, summary.Quantity, summary.Status,
            RequestedBy = summary.RequestedBy.Id, DecidedBy = decisionActor
        }, RelatedReferences: detail.ResultReferences.Where(reference => reference.Type != type).ToArray());
        return BusinessResult<StockControlDetail<TBasis, TEffect>>.Change(detail, audit,
            collection is null ? null : $"{collection}/{summary.Id:D}");
    }
}
