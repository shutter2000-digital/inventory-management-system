using Inventory.Application.Stock;
using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Stock;

internal sealed class PostgreSqlStockWriter(InventoryDbContext db, PostgreSqlStockLocks locks) : IStockWriter
{
    private static readonly BusinessFailure Unsupported =
        new(409, "stock.workflowUnavailable", "The requested stock workflow has no registered persistence.");
    private LockedResources? locked;
    private bool staged;

    public async Task<StockLockResult> LockAsync(StockLockPlan plan, CancellationToken ct)
    {
        var transactionId = TransactionId();
        if (locked?.TransactionId == transactionId)
        {
            throw new InvalidOperationException("Declare the complete affected set in one lock call per transaction attempt.");
        }

        // Job-backed commands will add the job lock phase here before taking any position locks.
        if (plan.JobIds.Length != 0)
        {
            return new StockLockResult([], Unsupported);
        }

        var ids = plan.MaterialIds.ToArray();
        if (ids.Length == 0 || ids.Contains(Guid.Empty))
        {
            return new StockLockResult([], BusinessFailure.Invalid("materials", "Supply the complete nonempty material set."));
        }

        var positions = await locks.PositionsAsync(ids, ct);
        var materials = await locks.MaterialsAsync(ids, ct);
        if (positions.Length != ids.Length || materials.Length != ids.Length)
        {
            return new StockLockResult([], BusinessFailure.NotFound);
        }

        var entries = materials.Join(positions, material => material.Id, position => position.MaterialId,
            (material, position) => new LockedRow(material, position)).ToDictionary(entry => entry.Material.Id);
        locked = new LockedResources(transactionId, plan, entries);
        staged = false;
        return new StockLockResult(ids.Select(id => entries[id].Snapshot()).ToArray());
    }

    public StockStageResult StagePhysical(BusinessTransaction transaction, PhysicalPostingDraft draft)
    {
        if (locked is not { } resources || resources.TransactionId != TransactionId() || staged)
        {
            throw new InvalidOperationException("A posting requires one complete stock lock set in the active transaction.");
        }

        var today = StockBusinessDate.At(transaction.RecordedAt);
        var issue = ValidateDraft(draft, today, out var kind);
        if (issue is not null)
        {
            return new StockStageResult(Failure: issue);
        }

        var permission = draft.Kind switch
        {
            PhysicalPostingKind.Receipt => PermissionKeys.StockReceiptPost,
            PhysicalPostingKind.Issue => PermissionKeys.StockIssuePost,
            PhysicalPostingKind.InStockWaste => PermissionKeys.StockWastePost,
            _ => string.Empty
        };
        var decision = StaffAuthorization.Check(transaction.Actor, [permission]);
        if (decision != AccessDecision.Allowed)
        {
            return new StockStageResult(Failure: BusinessFailure.Denied(decision));
        }

        var requested = new StockLockPlan(draft.Lines.Select(line => line.MaterialId));
        if (!resources.Plan.Matches(requested))
        {
            return new StockStageResult(RecomputeResources: true);
        }

        var transitions = new Dictionary<Guid, StockTransition>();
        foreach (var group in draft.Lines.GroupBy(line => line.MaterialId))
        {
            var row = resources.Rows[group.Key];
            if (!row.Material.IsActive)
            {
                return new StockStageResult(Failure: new BusinessFailure(409, "stock.materialInactive", "The material is archived."));
            }
            if (group.Any(line => line.BaseUnitId != row.Material.BaseUnitId))
            {
                return new StockStageResult(Failure: BusinessFailure.Invalid("lines", "Use each material's current base unit."));
            }

            var effects = group.Select(line => new StockEffect(line.QuantityDelta, 0)).ToArray();
            var result = row.Position.State.Plan(effects, row.Material.AllowedDecimalPlaces, out var transition);
            if (result != StockFailure.None)
            {
                return new StockStageResult(Failure: MapFailure(result));
            }
            transitions.Add(group.Key, transition!);
        }

        var posting = new StockPosting
        {
            Id = Guid.NewGuid(),
            ActorId = transaction.Actor.UserId,
            OperationReceiptId = transaction.ReceiptId,
            Kind = kind!,
            EffectiveDate = draft.EffectiveDate ?? today,
            RecordedAt = transaction.RecordedAt,
            DeliveryReference = Optional(draft.DeliveryReference),
            Reason = Optional(draft.Reason)
        };

        var movements = draft.Lines.Select((line, index) => new StockMovement
        {
            Id = Guid.NewGuid(),
            PostingId = posting.Id,
            LineNumber = index + 1,
            MaterialId = line.MaterialId,
            BaseUnitId = line.BaseUnitId,
            QuantityDelta = line.QuantityDelta,
            Kind = posting.Kind,
            NonJobPurpose = Optional(line.NonJobPurpose),
            PositionPhysicalVersion = transitions[line.MaterialId].After.PhysicalVersion
        }).ToArray();

        foreach (var (id, transition) in transitions)
        {
            resources.Rows[id].Position.ApplyPhysical(transition, transaction.RecordedAt);
        }
        db.StockPostings.Add(posting);
        db.StockMovements.AddRange(movements);
        staged = true;

        return new StockStageResult(new StagedPosting(posting.Id, posting.EffectiveDate, movements.Select(row => row.Id).ToArray(),
            resources.Plan.MaterialIds.Select(id => new PostedPosition(id, transitions[id].Before, transitions[id].After)).ToArray()));
    }

    private static BusinessFailure? ValidateDraft(PhysicalPostingDraft draft, DateOnly today, out string? kind)
    {
        kind = draft.Kind switch
        {
            PhysicalPostingKind.Receipt => "receipt",
            PhysicalPostingKind.Issue => "issue",
            PhysicalPostingKind.InStockWaste => "in_stock_waste",
            _ => null
        };

        if (kind is null)
        {
            return Unsupported;
        }
        if (draft.EffectiveDate is { } requested && requested != today)
        {
            return BusinessFailure.Invalid("effectiveDate", "Use the current Colombo business date.");
        }
        if (!CatalogueText.ValidText(draft.Reason, 1000) || !CatalogueText.ValidText(draft.DeliveryReference, 128)
            || (draft.Kind != PhysicalPostingKind.Receipt && Optional(draft.DeliveryReference) is not null))
        {
            return BusinessFailure.Invalid("reference", "Use a supported delivery reference or reason.");
        }
        if (draft.Kind is (PhysicalPostingKind.Receipt or PhysicalPostingKind.InStockWaste) && Optional(draft.Reason) is null)
        {
            return BusinessFailure.Invalid("reason", "Supply the stock waste reason or the reason for a receipt without a supplier.");
        }
        if (draft.Lines.Count == 0)
        {
            return BusinessFailure.Invalid("lines", "Supply at least one physical movement.");
        }

        var isReceipt = draft.Kind == PhysicalPostingKind.Receipt;
        var isIssue = draft.Kind == PhysicalPostingKind.Issue;
        foreach (var line in draft.Lines)
        {
            if ((isReceipt ? line.QuantityDelta <= 0 : line.QuantityDelta >= 0)
                || !CatalogueText.ValidText(line.NonJobPurpose, 1000)
                || isIssue != (Optional(line.NonJobPurpose) is not null))
            {
                return BusinessFailure.Invalid("lines", "Supply movement signs and source details for the posting kind.");
            }
        }

        return null;
    }

    private static BusinessFailure MapFailure(StockFailure failure) => failure switch
    {
        StockFailure.PendingOpening => new(409, "stock.openingRequired", "Establish opening before posting."),
        StockFailure.InsufficientStock => new(409, "stock.insufficientAvailable", "The combined change exceeds available stock."),
        StockFailure.InvalidPrecision => BusinessFailure.Invalid("lines", "Use the approved material precision.", "quantity.precision"),
        StockFailure.InvalidQuantity => BusinessFailure.Invalid("lines", "Use exact quantities within the supported range.", "quantity.invalid"),
        _ => BusinessFailure.Unavailable
    };

    private Guid TransactionId() => db.Database.CurrentTransaction?.TransactionId ??
        throw new InvalidOperationException("Stock operations require the active business transaction.");

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record LockedResources(Guid TransactionId, StockLockPlan Plan, IReadOnlyDictionary<Guid, LockedRow> Rows);

    private sealed record LockedRow(Material Material, StockPosition Position)
    {
        public LockedStockPosition Snapshot() =>
            new(Material.Id, Material.BaseUnitId, Material.AllowedDecimalPlaces, Material.IsActive, Position.State);
    }
}
