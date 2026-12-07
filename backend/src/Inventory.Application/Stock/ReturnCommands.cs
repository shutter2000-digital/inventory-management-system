using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;

namespace Inventory.Application.Stock;

public sealed class ReturnCommands(IBusinessOperations operations, IStockWriter stock, IStockReader reader,
    IJobReservationStore reservations, StaffAuthorization authorization)
{
    public const string Post = "PostStockReturn";
    public const int MaximumLines = 100;

    public static BusinessAction Action { get; } =
        new(Post, PermissionKeys.StockReturnPost, ReceiptCommands.PostingTarget, BusinessResponseScope.StockReceipt);

    public async Task<BusinessResult<StockReturnResultView>> PostAsync(Guid key, StockReturnInput input, CancellationToken ct)
    {
        var access = Action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed) return Reject(BusinessFailure.Denied(access));
        if (input.Lines.Count is < 1 or > MaximumLines)
            return Reject(BusinessFailure.Invalid("lines", $"Supply between 1 and {MaximumLines} return lines."));

        var lines = new StockReturnLineInput[input.Lines.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            var line = input.Lines[i];
            if (line.IssueMovementId == Guid.Empty)
                return Reject(BusinessFailure.Invalid(SourceField(i), "Supply a nonempty original issue movement UUID."));
            if (JobReservationCommands.PositiveQuantityError(line.Quantity, QuantityLimits.MaximumPrecision,
                QuantityField(i)) is { } qtyFailure)
            {
                return Reject(qtyFailure);
            }
            if (string.IsNullOrWhiteSpace(line.Reason) || !CatalogueText.ValidText(line.Reason, CatalogueText.NotesLength)
                || !line.Reason.Any(char.IsLetterOrDigit))
            {
                return Reject(BusinessFailure.Invalid($"lines[{i}].reason",
                    "Enter a reason for the verified reusable return of up to 1000 characters."));
            }

            lines[i] = line with { Reason = line.Reason.Trim() };
        }

        var issueIds = lines.Select(line => line.IssueMovementId).Distinct().ToArray();
        // Material precision is fixed after first use. Check the submitted scale before hashing, including on replay.
        var sources = await reader.OriginalIssuesAsync(issueIds, authorization.HasPermission(PermissionKeys.JobsRead), ct);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (sources.TryGetValue(line.IssueMovementId, out var issue)
                && !QuantityLimits.FitsPrecision(line.Quantity, issue.QuantityPrecision))
                return Reject(JobReservationCommands.InvalidPrecision(QuantityField(i)));
        }

        var normalized = input with { Lines = lines };
        return await operations.ExecuteAsync(new BusinessOperation(key, Post), normalized,
            (transaction, token) => StageAsync(transaction, normalized, issueIds, token), ct);
    }

    private async Task<BusinessResult<StockReturnResultView>> StageAsync(BusinessTransaction transaction,
        StockReturnInput input, Guid[] issueIds, CancellationToken ct)
    {
        var today = StockBusinessDate.At(transaction.RecordedAt);
        if (input.EffectiveDate is { } requested && requested != today)
            return Reject(BusinessFailure.Invalid("effectiveDate", "Use the current Colombo business date."));

        var jobScope = StaffAuthorization.Check(transaction.Actor, [PermissionKeys.JobsRead]) == AccessDecision.Allowed;
        var discovered = await reader.OriginalIssuesAsync(issueIds, jobScope, ct);
        for (var i = 0; i < input.Lines.Count; i++)
        {
            if (!discovered.ContainsKey(input.Lines[i].IssueMovementId))
                return Reject(BusinessFailure.NotFound with { Field = SourceField(i) });
        }

        // Only the source positions change. The job roots serialize commitment reads with other job transactions.
        var plan = Plan(discovered.Values);
        var locked = await stock.LockAsync(plan, ct);
        if (locked.Failure is { } lockFailure) return Reject(lockFailure);

        var materials = await reservations.LockMaterialContextAsync(locked.Positions, ct);
        var sources = await reader.OriginalIssuesAsync(issueIds, jobScope, ct);
        if (sources.Count != discovered.Count || !plan.Matches(Plan(sources.Values)))
            return BusinessResult<StockReturnResultView>.ResourcesChanged();

        // Original issues and dispositions are immutable. Their parent position locks serialize capacity checks.
        var dispositions = await reader.DispositionTotalsAsync(issueIds, ct);
        var capacityBefore = sources.Values.ToDictionary(issue => issue.MovementId, issue =>
            (dispositions.GetValueOrDefault(issue.MovementId) ?? new IssueDispositionTotals()).Against(issue));
        var capacity = new Dictionary<Guid, IssueDispositionCapacity>(capacityBefore);

        var lines = new StockReturnLineDraft[input.Lines.Count];
        var capacityAfterLine = new IssueDispositionCapacity[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            var line = input.Lines[i];
            var issue = sources[line.IssueMovementId];
            var material = materials[issue.MaterialId];
            if (!material.IsCatalogueActive || material.BaseUnitId != issue.BaseUnitId ||
                material.QuantityPrecision != issue.QuantityPrecision)
            {
                return Reject(new BusinessFailure(409, "stock.returnSourceIneligible",
                    "The original material or unit is archived or incompatible. Refer this return to the Factory Manager.",
                    SourceField(i)));
            }
            if (!material.HasVerifiedOpening)
                return Reject(new BusinessFailure(409, "stock.openingRequired", "Establish opening before posting.", SourceField(i)));
            if (!QuantityLimits.FitsPrecision(line.Quantity, material.QuantityPrecision))
                return Reject(JobReservationCommands.InvalidPrecision(QuantityField(i)));
            if (!capacity[issue.MovementId].TryReturn(line.Quantity, out var after))
            {
                return Reject(new BusinessFailure(409, "stock.dispositionCapacity",
                    "The return exceeds the original issue's remaining disposition capacity.", QuantityField(i)));
            }

            capacity[issue.MovementId] = after;
            capacityAfterLine[i] = after;
            lines[i] = new StockReturnLineDraft(issue, line.Quantity, line.Reason);
        }

        var jobs = plan.JobIds.ToArray();
        var effectiveIssued = await reservations.ReadEffectiveNetIssuedByRequirementAsync(jobs, ct);
        var commitments = lines.Where(line => line.Issue.RequirementId.HasValue)
            .GroupBy(line => new { line.Issue.JobId, RequirementId = line.Issue.RequirementId!.Value })
            .Select(group =>
            {
                var before = effectiveIssued.GetValueOrDefault(group.Key.RequirementId);
                return new
                {
                    group.Key.JobId,
                    group.Key.RequirementId,
                    EffectiveNetIssuedBefore = before,
                    EffectiveNetIssuedAfter = before - group.Sum(line => line.Quantity)
                };
            }).ToArray();

        var result = stock.StageReturn(transaction, today, lines);
        if (result.Failure is { } stageFailure) return Reject(stageFailure);
        var staged = result.Return!;
        var committedLines = staged.Lines.Select((row, i) =>
        {
            var line = lines[i];
            var issue = line.Issue;
            var current = capacityAfterLine[i];
            return new CommittedReturnLineView(issue.MovementId, row.MovementId, row.DispositionId, row.LineNo,
                issue.MaterialId, issue.BaseUnitId, issue.UnitSymbol, issue.QuantityPrecision, line.Quantity,
                line.Reason, issue.JobId, issue.RequirementId, row.PhysicalVersion, row.PositionVersion,
                current.ReturnedQuantity, current.RemainingQuantity);
        }).ToArray();

        var balances = staged.Positions.Select(position => new StockBalanceView(
            materials[position.MaterialId].ToBalanceLabels(), position.After, transaction.RecordedAt)).ToArray();
        OperationReference[] related =
        [
            .. issueIds.Select(id => new OperationReference("stock_movement", id)),
            .. staged.Lines.Select(line => new OperationReference("stock_movement", line.MovementId)),
            .. staged.Lines.Select(line => new OperationReference("issue_disposition", line.DispositionId)),
            .. jobs.Select(id => new OperationReference("job", id)),
            .. commitments.Select(item => new OperationReference("job_requirement", item.RequirementId))
        ];
        var view = new StockReturnResultView(staged.PostingId, today, transaction.RecordedAt, committedLines, balances,
            jobs, [new OperationReference(ReceiptCommands.PostingTarget, staged.PostingId), .. related]);
        var audit = new BusinessAudit(ReceiptCommands.PostingTarget, staged.PostingId,
            new
            {
                Positions = staged.Positions.Select(position => new { position.MaterialId, State = position.Before }).ToArray(),
                Sources = capacityBefore.Select(entry => new { IssueMovementId = entry.Key, Capacity = entry.Value }).ToArray()
            },
            new
            {
                view.EffectiveDate,
                view.RecordedAt,
                view.Lines,
                Positions = staged.Positions.Select(position => new { position.MaterialId, State = position.After }).ToArray(),
                Commitments = commitments
            }, RelatedReferences: related);

        return BusinessResult<StockReturnResultView>.Change(view, audit, $"/api/v1/stock/postings/{staged.PostingId}");
    }

    private static StockLockPlan Plan(IEnumerable<OriginalIssueView> sources) =>
        new(sources.Select(issue => issue.MaterialId),
            sources.Where(issue => issue.JobId.HasValue).Select(issue => issue.JobId!.Value));

    private static string QuantityField(int index) => $"lines[{index}].quantity";
    private static string SourceField(int index) => $"lines[{index}].issueMovementId";

    private static BusinessResult<StockReturnResultView> Reject(BusinessFailure failure) => BusinessResult<StockReturnResultView>.Reject(failure);
}
