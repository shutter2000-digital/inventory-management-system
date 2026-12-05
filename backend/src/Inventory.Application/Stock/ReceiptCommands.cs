using Inventory.Application.Authorization;
using Inventory.Application.Catalogue;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Application.Stock;

public sealed record ReceiptInput(Guid? SupplierId, string DeliveryReference, DateOnly? EffectiveDate,
    string? Notes, IReadOnlyList<ReceiptLine> Lines);

public sealed record ReceiptLine(Guid MaterialId, decimal Quantity);

public sealed record ReceiptPosting(Guid PostingId, IReadOnlyList<Guid> MovementIds,
    IReadOnlyList<StockBalanceView> Balances, IReadOnlyList<OperationReference> ResultReferences);

public sealed class ReceiptCommands(IBusinessOperations operations, IStockWriter stock, IStockReader reader,
    ISupplierCatalogue suppliers, StaffAuthorization authorization)
{
    public const string Post = "PostStockReceipt";
    public const string PostingTarget = "stock_posting";
    public const int MaximumLines = 100;
    public const int ReferenceLength = 128;

    public static BusinessAction Action { get; } =
        new(Post, PermissionKeys.StockReceiptPost, PostingTarget, BusinessResponseScope.StockReceipt);

    public async Task<BusinessResult<ReceiptPosting>> PostAsync(Guid key, ReceiptInput input, CancellationToken ct)
    {
        var access = Action.Check(authorization.Actor);
        if (access != AccessDecision.Allowed)
            return Reject(BusinessFailure.Denied(access));
        if (input.SupplierId is not null && !authorization.HasPermission(PermissionKeys.SuppliersRead))
            return Reject(BusinessFailure.Denied(AccessDecision.Forbidden));
        if (input.SupplierId == Guid.Empty)
            return Reject(BusinessFailure.Invalid("supplierId", "Supply a nonempty supplier UUID."));
        if (!CatalogueText.TryCreate(input.DeliveryReference, ReferenceLength, out var reference)
            || reference.Display.Any(char.IsControl))
            return Reject(BusinessFailure.Invalid("deliveryReference", "Supply a nonblank single-line delivery reference of at most 128 characters."));
        if (!CatalogueText.ValidText(input.Notes, CatalogueText.NotesLength))
            return Reject(BusinessFailure.Invalid("notes", "Supply notes of at most 1000 characters."));
        var notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (input.SupplierId is null && notes is null)
            return Reject(BusinessFailure.Invalid("notes", "Explain why no supplier applies to this receipt."));
        if (input.Lines.Count is < 1 or > MaximumLines)
            return Reject(BusinessFailure.Invalid("lines", "Supply between 1 and 100 receipt lines."));

        var lines = input.Lines.ToArray();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.MaterialId == Guid.Empty)
                return Reject(BusinessFailure.Invalid($"lines[{i}].materialId", "Supply a nonempty material UUID."));
            if (line.Quantity is <= 0 or > QuantityLimits.Maximum || !QuantityLimits.FitsPrecision(line.Quantity, QuantityLimits.MaximumPrecision))
                return Reject(BusinessFailure.Invalid($"lines[{i}].quantity", "Supply an exact positive quantity within the supported range.", "quantity.invalid"));
        }

        var plan = new StockLockPlan(lines.Select(line => line.MaterialId));
        // Validate submitted scale even on replay, before the shared fingerprint removes trailing zeroes.
        var precisions = await reader.PrecisionsAsync(plan.MaterialIds.ToArray(), ct);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (precisions.TryGetValue(line.MaterialId, out var precision) && !QuantityLimits.FitsPrecision(line.Quantity, precision))
                return Reject(InvalidPrecision(i));
        }

        var normalized = new ReceiptInput(input.SupplierId, reference.Display, input.EffectiveDate, notes, lines);
        return await operations.ExecuteAsync(new BusinessOperation(key, Post), normalized,
            (transaction, token) => StageAsync(transaction, plan, normalized, token), ct);
    }

    private async Task<BusinessResult<ReceiptPosting>> StageAsync(BusinessTransaction transaction, StockLockPlan plan,
        ReceiptInput input, CancellationToken ct)
    {
        var locks = await stock.LockReceiptAsync(plan, ct);
        if (locks.Failure is { } failure)
            return Reject(failure);
        var positions = locks.Positions.ToDictionary(item => item.Position.MaterialId);
        if (input.SupplierId is Guid id)
        {
            var access = StaffAuthorization.Check(transaction.Actor, [PermissionKeys.SuppliersRead]);
            if (access != AccessDecision.Allowed)
                return Reject(BusinessFailure.Denied(access));
            var supplier = await suppliers.LockSupplierAsync(id, ct);
            if (supplier is null)
                return Reject(BusinessFailure.NotFound with { Field = "supplierId" });
            if (!supplier.IsActive)
                return Reject(new BusinessFailure(409, "catalogue.inactive", "The supplier is archived.", "supplierId"));
        }

        var lines = new PhysicalLine[input.Lines.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            var line = input.Lines[i];
            var row = positions[line.MaterialId];
            if (!row.Position.State.OpeningEstablished || !row.HasOpeningEvidence)
                return Reject(new BusinessFailure(409, "stock.openingRequired", "Establish opening before posting.", $"lines[{i}].materialId"));
            if (!QuantityLimits.FitsPrecision(line.Quantity, row.Position.Precision))
                return Reject(InvalidPrecision(i));
            lines[i] = new PhysicalLine(line.MaterialId, row.Position.BaseUnitId, line.Quantity);
        }

        var staged = stock.StagePhysical(transaction, new PhysicalPostingDraft(PhysicalPostingKind.Receipt, lines,
            input.EffectiveDate, input.DeliveryReference, input.Notes, input.SupplierId));
        if (staged.RecomputeResources)
            return BusinessResult<ReceiptPosting>.ResourcesChanged();
        if (staged.Failure is { } error)
            return Reject(error);

        var posting = staged.Posting!;
        var balances = posting.Positions.Select(position => new StockBalanceView(positions[position.MaterialId].Labels,
            position.After, transaction.RecordedAt)).ToArray();
        var movements = posting.MovementIds.Select(id => new OperationReference("stock_movement", id)).ToArray();
        OperationReference[] resultReferences = [new(PostingTarget, posting.PostingId), .. movements];
        var audit = new BusinessAudit(PostingTarget, posting.PostingId,
            posting.Positions.Select(position => new { position.MaterialId, State = position.Before }).ToArray(),
            new
            {
                input.SupplierId, input.DeliveryReference, posting.EffectiveDate, posting.MovementIds,
                Positions = posting.Positions.Select(position => new { position.MaterialId, State = position.After }).ToArray()
            }, RelatedReferences: movements);
        return BusinessResult<ReceiptPosting>.Change(
            new ReceiptPosting(posting.PostingId, posting.MovementIds, balances, resultReferences), audit,
            $"/api/v1/stock/postings/{posting.PostingId}");
    }

    private static BusinessFailure InvalidPrecision(int index) =>
        BusinessFailure.Invalid($"lines[{index}].quantity", "Use the approved material precision.", "quantity.precision");

    private static BusinessResult<ReceiptPosting> Reject(BusinessFailure failure) => BusinessResult<ReceiptPosting>.Reject(failure);
}
