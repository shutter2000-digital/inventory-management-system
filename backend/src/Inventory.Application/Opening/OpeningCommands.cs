using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Opening;

namespace Inventory.Application.Opening;

public sealed class OpeningCommands(IOpeningStore store, IStockWriter stock, IBusinessOperations operations)
{
    public const string Create = "CreateOpeningBatch";
    public const string Replace = "ReplaceOpeningBatch";
    public const string Submit = "SubmitOpeningBatch";
    public const string Approve = "ApproveOpeningBatch";
    public const string Reject = "RejectOpeningBatch";
    private const string Target = "opening_batch";
    private const string CollectionPath = "/api/v1/opening/batches";

    public static IReadOnlyList<BusinessAction> Actions { get; } =
    [
        new(Create, PermissionKeys.OpeningPrepare, Target),
        new(Replace, PermissionKeys.OpeningPrepare, Target),
        new(Submit, PermissionKeys.OpeningPrepare, Target),
        new(Approve, PermissionKeys.OpeningApprove, Target),
        new(Reject, PermissionKeys.OpeningApprove, Target)
    ];

    public static BusinessFailure AlreadyEstablished { get; } =
        new(409, "opening.alreadyEstablished", "A material already has an established opening balance.");

    private static readonly BusinessFailure InvalidState =
        new(409, "opening.invalidState", "The opening batch is not in the required state.");

    public Task<BusinessResult<OpeningBatchView>> CreateAsync(Guid key, OpeningInput input, CancellationToken ct)
    {
        if (Normalize(input, out var normalized) is { } invalid)
        {
            return Task.FromResult(BusinessResult<OpeningBatchView>.Reject(invalid));
        }

        return operations.ExecuteAsync(new BusinessOperation(key, Create), normalized!, async (transaction, token) =>
        {
            var proposed = normalized!;
            var resources = await LockAsync(null, proposed.Lines, token);
            var error = resources.Failure ?? Validate(proposed.BaselineDate, proposed.Lines, resources, transaction.RecordedAt);
            if (error is not null) return BusinessResult<OpeningBatchView>.Reject(error);

            var batch = new OpeningBatch(Guid.NewGuid(), proposed.BaselineDate, proposed.SourceReference,
                transaction.Actor.UserId, transaction.RecordedAt);
            var lines = BuildLines(batch.Id, proposed.Lines);
            store.Add(batch);
            store.AddLines(lines);
            return Change(View(batch, lines), null, location: $"{CollectionPath}/{batch.Id}");
        }, ct);
    }

    public Task<BusinessResult<OpeningBatchView>> ReplaceAsync(Guid key, Guid id, long expectedVersion, OpeningInput input, CancellationToken ct)
    {
        if (Normalize(input, out var normalized) is { } invalid)
        {
            return Task.FromResult(BusinessResult<OpeningBatchView>.Reject(invalid));
        }

        return operations.ExecuteAsync(new BusinessOperation(key, Replace, id), new { expectedVersion, batch = normalized },
            async (transaction, token) =>
            {
                var proposed = normalized!;
                var resources = await LockAsync(id, proposed.Lines, token);
                if (resources.Changed) return BusinessResult<OpeningBatchView>.ResourcesChanged();
                if (resources.Failure is { } unavailable) return BusinessResult<OpeningBatchView>.Reject(unavailable);
                var (batch, oldLines) = resources.Existing!;
                var error = RequireDraft(batch, transaction.Actor.UserId, expectedVersion)
                    ?? Validate(proposed.BaselineDate, proposed.Lines, resources, transaction.RecordedAt);
                if (error is not null) return BusinessResult<OpeningBatchView>.Reject(error);

                var before = View(batch, oldLines);
                var lines = BuildLines(id, proposed.Lines);
                await store.RemoveDraftLinesAsync(id, token);
                batch.ReplaceDraft(transaction.Actor.UserId, proposed.BaselineDate, proposed.SourceReference);
                store.AddLines(lines);
                return Change(View(batch, lines), before);
            }, ct);
    }

    public Task<BusinessResult<OpeningBatchView>> SubmitAsync(Guid key, Guid id, long expectedVersion, CancellationToken ct) =>
        operations.ExecuteAsync(new BusinessOperation(key, Submit, id), new { expectedVersion }, async (transaction, token) =>
        {
            var resources = await LockAsync(id, [], token);
            if (resources.Changed) return BusinessResult<OpeningBatchView>.ResourcesChanged();
            if (resources.Failure is { } unavailable) return BusinessResult<OpeningBatchView>.Reject(unavailable);
            var (batch, lines) = resources.Existing!;
            var error = RequireDraft(batch, transaction.Actor.UserId, expectedVersion)
                ?? Validate(batch.BaselineDate, AsInput(lines), resources, transaction.RecordedAt);
            if (error is not null) return BusinessResult<OpeningBatchView>.Reject(error);

            var before = View(batch, lines);
            batch.Submit(transaction.Actor.UserId, transaction.RecordedAt);
            return Change(View(batch, lines), before);
        }, ct);

    public Task<BusinessResult<OpeningDecisionView>> DecideAsync(Guid key, Guid id, OpeningDecision decision, bool approve, CancellationToken ct)
    {
        if (!RequiredText(decision.Reason, CatalogueText.NotesLength))
        {
            return Task.FromResult(BusinessResult<OpeningDecisionView>.Reject(BusinessFailure.Invalid("reason", "Supply a decision reason.")));
        }
        if (approve && !RequiredText(decision.SignOffReference, OpeningBatch.ReferenceLength))
        {
            return Task.FromResult(BusinessResult<OpeningDecisionView>.Reject(
                BusinessFailure.Invalid("signOffReference", "Supply the approved sign-off reference.")));
        }

        var reason = decision.Reason.Trim();
        var signOffReference = approve ? decision.SignOffReference!.Trim() : null;
        var payload = new { decision.ExpectedVersion, reason, signOffReference };
        return operations.ExecuteAsync(new BusinessOperation(key, approve ? Approve : Reject, id), payload, async (transaction, token) =>
        {
            var resources = await LockAsync(id, [], token);
            if (resources.Changed) return BusinessResult<OpeningDecisionView>.ResourcesChanged();
            if (resources.Failure is { } unavailable) return BusinessResult<OpeningDecisionView>.Reject(unavailable);

            var (batch, lines) = resources.Existing!;
            var access = IndependentApproval.Check(transaction.Actor, ApprovalKind.Opening, batch.PreparedBy);
            if (access != AccessDecision.Allowed) return BusinessResult<OpeningDecisionView>.Reject(BusinessFailure.Denied(access));
            if (batch.Version != decision.ExpectedVersion) return BusinessResult<OpeningDecisionView>.Reject(BusinessFailure.StaleVersion);
            if (batch.Status != OpeningStatus.Pending) return BusinessResult<OpeningDecisionView>.Reject(InvalidState);

            var before = View(batch, lines);
            if (!approve)
            {
                batch.Decide(transaction.Actor.UserId, transaction.RecordedAt, transaction.ReceiptId, reason, signOffReference: null);
                var rejected = View(batch, lines);
                return BusinessResult<OpeningDecisionView>.Change(new OpeningDecisionView(rejected, null),
                    new BusinessAudit(Target, id, before, rejected, reason));
            }

            if (Validate(batch.BaselineDate, AsInput(lines), resources, transaction.RecordedAt) is { } invalid)
            {
                return BusinessResult<OpeningDecisionView>.Reject(invalid);
            }

            batch.Decide(transaction.Actor.UserId, transaction.RecordedAt, transaction.ReceiptId, reason, signOffReference);
            var stage = stock.StageOpening(transaction, batch, lines);
            if (stage.Failure is { } stageFailure) return BusinessResult<OpeningDecisionView>.Reject(stageFailure);
            var posted = stage.Opening!;
            var after = View(batch, lines, posted.Movements);
            var labels = await store.BalanceLabelsAsync(posted.Positions.Select(position => position.MaterialId).ToArray(), token);
            var balances = posted.Positions.Join(labels, position => position.MaterialId, label => label.MaterialId,
                (position, label) => new OpeningBalanceView(label, position.After, transaction.RecordedAt)).ToArray();

            List<OperationReference> references = [];
            if (posted.PostingId is Guid postingId) references.Add(new OperationReference("stock_posting", postingId));
            references.AddRange(posted.Movements.Select(movement => new OperationReference("stock_movement", movement.MovementId)));
            references.AddRange(posted.Positions.Select(position => new OperationReference("opening_establishment", position.MaterialId)));

            var result = new OpeningPostingView(posted.PostingId, posted.EffectiveDate, posted.Movements.Select(item => item.MovementId).ToArray(),
                balances, [new OperationReference(Target, id), .. references]);
            var audit = new BusinessAudit(Target, id, new { batch = before, positions = posted.Positions.Select(item => item.Before) },
                new { batch = after, positions = posted.Positions }, reason, references);
            return BusinessResult<OpeningDecisionView>.Change(new OpeningDecisionView(after, result), audit);
        }, ct);
    }

    private async Task<OpeningResources> LockAsync(Guid? id, IReadOnlyList<OpeningLineInput> proposed, CancellationToken ct)
    {
        OpeningLockSet[] previous = [];
        if (id is Guid existing)
        {
            var found = await store.DiscoverAsync(existing, ct);
            if (found is null) return OpeningResources.Unavailable(BusinessFailure.NotFound);
            previous = found;
        }

        var affected = previous.Concat(proposed.Select(line => new OpeningLockSet(line.MaterialId, line.BaseUnitId))).ToArray();
        var stockResult = await stock.LockAsync(new StockLockPlan(affected.Select(item => item.MaterialId)), ct);
        if (stockResult.Failure is { } error) return OpeningResources.Unavailable(error);
        var units = await store.LockActiveUnitsAsync(affected.Select(item => item.BaseUnitId).Distinct().Order().ToArray(), ct);
        if (id is null) return new OpeningResources(null, stockResult.Positions, units);

        var batch = await store.LockBatchAsync(id.Value, ct);
        if (batch is null) return OpeningResources.Unavailable(BusinessFailure.NotFound);
        var current = batch.Lines.Select(line => new OpeningLockSet(line.MaterialId, line.BaseUnitId)).OrderBy(item => item.MaterialId);
        if (!previous.OrderBy(item => item.MaterialId).SequenceEqual(current))
        {
            return new OpeningResources(null, [], units, Changed: true);
        }
        return new OpeningResources(batch, stockResult.Positions, units);
    }

    private static BusinessFailure? Validate(DateOnly baselineDate, IReadOnlyList<OpeningLineInput> lines, OpeningResources resources,
        DateTimeOffset recordedAt)
    {
        if (baselineDate > StockBusinessDate.At(recordedAt))
            return BusinessFailure.Invalid("baselineDate", "The observation date cannot be in the future.");
        if (lines.Count is < 1 or > OpeningBatch.MaximumLines)
            return BusinessFailure.Invalid("lines", "Supply between one and 100 opening lines.");

        var positions = resources.Positions.ToDictionary(position => position.MaterialId);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var state = positions[line.MaterialId];
            var path = $"lines[{index}]";
            if (!state.Active)
                return BusinessFailure.Invalid(path + ".materialId", "Choose an active material.");
            if (state.BaseUnitId != line.BaseUnitId || !resources.ActiveUnits.Contains(line.BaseUnitId))
                return BusinessFailure.Invalid(path + ".baseUnitId", "Use the material's active base unit.");
            if (!QuantityLimits.FitsPrecision(line.Quantity, state.Precision))
                return BusinessFailure.Invalid(path + ".quantity", "Use the material's approved quantity precision.", "quantity.precision");
            if (state.State.OpeningEstablished) return AlreadyEstablished;
            if (!state.State.CanEstablishOpening) return BusinessFailure.Unavailable;
        }
        return null;
    }

    private static BusinessFailure? Normalize(OpeningInput input, out OpeningInput? normalized)
    {
        normalized = null;
        if (!RequiredText(input.SourceReference, OpeningBatch.ReferenceLength))
            return BusinessFailure.Invalid("sourceReference", "Supply a source reference.");
        if (input.Lines.Count is < 1 or > OpeningBatch.MaximumLines)
            return BusinessFailure.Invalid("lines", "Supply between one and 100 opening lines.");

        var ids = new HashSet<Guid>();
        var lines = new List<OpeningLineInput>(input.Lines.Count);
        for (var index = 0; index < input.Lines.Count; index++)
        {
            var line = input.Lines[index];
            var path = $"lines[{index}]";
            if (line.MaterialId == Guid.Empty || line.BaseUnitId == Guid.Empty)
                return BusinessFailure.Invalid(path, "Supply material and base unit UUIDs.");
            if (!ids.Add(line.MaterialId))
                return BusinessFailure.Invalid(path + ".materialId", "Use each material only once per batch.", "opening.duplicateMaterial");
            if (!QuantityLimits.ValidThreshold(line.Quantity))
                return BusinessFailure.Invalid(path + ".quantity", "Supply an exact nonnegative opening quantity.", "quantity.invalid");
            if (!CatalogueText.ValidText(line.SourceRowReference, OpeningBatch.ReferenceLength))
                return BusinessFailure.Invalid(path + ".sourceRowReference", "Supply a valid optional source row reference.");

            lines.Add(line with { SourceRowReference = string.IsNullOrWhiteSpace(line.SourceRowReference) ? null : line.SourceRowReference.Trim() });
        }

        normalized = new OpeningInput(input.BaselineDate, input.SourceReference.Trim(), lines);
        return null;
    }

    private static BusinessFailure? RequireDraft(OpeningBatch batch, Guid actor, long expectedVersion) =>
        batch.PreparedBy != actor ? BusinessFailure.Denied(AccessDecision.Forbidden)
        : batch.Version != expectedVersion ? BusinessFailure.StaleVersion
        : batch.Status != OpeningStatus.Draft ? InvalidState : null;

    private static bool RequiredText(string? value, int max) => !string.IsNullOrWhiteSpace(value) && CatalogueText.ValidText(value, max);

    private static OpeningLine[] BuildLines(Guid id, IReadOnlyList<OpeningLineInput> lines) =>
        lines.Select((line, index) => new OpeningLine(Guid.NewGuid(), id, index + 1, line.MaterialId, line.BaseUnitId,
            line.Quantity, line.SourceRowReference)).ToArray();

    private static OpeningLineInput[] AsInput(IReadOnlyList<OpeningLine> lines) =>
        lines.Select(line => new OpeningLineInput(line.MaterialId, line.BaseUnitId, line.Quantity, line.SourceRowReference)).ToArray();

    private static OpeningBatchView View(OpeningBatch batch, IReadOnlyList<OpeningLine> lines, IReadOnlyList<OpeningMovement>? movements = null)
    {
        var byLine = (movements ?? []).ToDictionary(item => item.LineId, item => (Guid?)item.MovementId);
        return new OpeningBatchView(OpeningBatchSummary.From(batch), lines.Select(line => new OpeningLineView(line.Id, line.LineNumber,
            line.MaterialId, line.BaseUnitId, line.Quantity, line.SourceRowReference, byLine.GetValueOrDefault(line.Id))).ToArray());
    }

    private static BusinessResult<OpeningBatchView> Change(OpeningBatchView after, OpeningBatchView? before, string? location = null) =>
        BusinessResult<OpeningBatchView>.Change(after, new BusinessAudit(Target, after.Summary.Id, before, after), location);

    private sealed record OpeningResources(LockedOpeningBatch? Existing, IReadOnlyList<LockedStockPosition> Positions,
        IReadOnlySet<Guid> ActiveUnits, BusinessFailure? Failure = null, bool Changed = false)
    {
        public static OpeningResources Unavailable(BusinessFailure failure) => new(null, [], new HashSet<Guid>(), failure);
    }
}
