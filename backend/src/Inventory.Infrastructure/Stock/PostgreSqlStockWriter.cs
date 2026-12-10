using Inventory.Application.Jobs;
using Inventory.Application.Stock;
using Inventory.Application.Authorization;
using Inventory.Application.Opening;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Opening;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Opening;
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

        var ids = plan.MaterialIds.ToArray();
        var jobIds = plan.JobIds.ToArray();
        if ((ids.Length == 0 && jobIds.Length == 0) || ids.Contains(Guid.Empty) || jobIds.Contains(Guid.Empty))
        {
            return new StockLockResult([], BusinessFailure.Invalid("resources", "Supply the complete nonempty job or material set."));
        }

        var jobs = jobIds.Length == 0 ? [] : await locks.JobsAsync(jobIds, ct);
        if (jobs.Length != jobIds.Length)
        {
            return new StockLockResult([], BusinessFailure.NotFound);
        }

        var positions = ids.Length == 0 ? [] : await locks.PositionsAsync(ids, ct);
        var materials = ids.Length == 0 ? [] : await locks.MaterialsAsync(ids, ct);
        if (positions.Length != ids.Length || materials.Length != ids.Length)
        {
            return new StockLockResult([], BusinessFailure.NotFound);
        }

        var entries = materials.Join(positions, material => material.Id, position => position.MaterialId,
            (material, position) => new LockedRow(material, position)).ToDictionary(entry => entry.Material.Id);
        locked = new LockedResources(transactionId, plan, entries);
        staged = false;
        return new StockLockResult(ids.Select(id => entries[id].Snapshot()).ToArray()) { Jobs = jobs };
    }

    public async Task<ReceiptStockLockResult> LockReceiptAsync(StockLockPlan plan, CancellationToken ct)
    {
        if (plan.JobIds.Length != 0 || plan.MaterialIds.Length == 0)
            return new ReceiptStockLockResult([], Unsupported);
        var result = await LockAsync(plan, ct);
        if (result.Failure is { } failure)
            return new ReceiptStockLockResult([], failure);
        if (result.Positions.Any(position => !position.Active))
            return new ReceiptStockLockResult([], new BusinessFailure(409, "stock.materialInactive", "A receipt material is archived.", "lines"));

        var materials = locked!.Rows.Values.Select(row => row.Material).ToArray();
        var categories = (await locks.CategoriesAsync(materials.Select(row => row.CategoryId).Distinct().ToArray(), ct))
            .ToDictionary(row => row.Id);
        var units = (await locks.UnitsAsync(materials.Select(row => row.BaseUnitId).Distinct().ToArray(), ct))
            .ToDictionary(row => row.Id);
        var ids = plan.MaterialIds.ToArray();
        var established = (await db.OpeningEstablishments.Where(row => ids.Contains(row.MaterialId))
            .Select(row => row.MaterialId).ToArrayAsync(ct)).ToHashSet();

        List<LockedReceiptPosition> positions = [];
        foreach (var position in result.Positions)
        {
            var material = locked.Rows[position.MaterialId].Material;
            if (!categories.TryGetValue(material.CategoryId, out var category) || !category.IsActive ||
                !units.TryGetValue(material.BaseUnitId, out var unit) || !unit.IsActive || position.Precision > unit.MaxDecimalPlaces)
                return new ReceiptStockLockResult([], BusinessFailure.Invalid("lines", "Use materials with current active categories, units and precision."));

            var labels = new StockBalanceLabels(material.Id, material.Code, material.Name, category.Name, unit.Symbol,
                position.Precision, position.Active, material.LowStockThreshold);
            positions.Add(new LockedReceiptPosition(position, labels, established.Contains(material.Id)));
        }
        return new ReceiptStockLockResult(positions);
    }

    public StockStageResult StagePhysical(BusinessTransaction transaction, PhysicalPostingDraft draft)
    {
        if (locked is not { } resources || resources.TransactionId != TransactionId() || staged)
        {
            throw new InvalidOperationException("A posting requires one complete stock lock set in the active transaction.");
        }
        if (resources.Plan.JobIds.Length != 0)
            return new StockStageResult(Failure: Unsupported);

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
            PhysicalPostingKind.Adjustment => PermissionKeys.AdjustmentsApprove,
            _ => string.Empty
        };
        var decision = draft.Kind switch
        {
            PhysicalPostingKind.InStockWaste => StockControlAccess.WriteOffApprove.Check(transaction.Actor),
            PhysicalPostingKind.ReceiptCorrection => ReceiptCorrections.Approve.Check(transaction.Actor),
            _ => StaffAuthorization.Check(transaction.Actor, [permission])
        };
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
            SupplierId = draft.SupplierId,
            DeliveryReference = Optional(draft.DeliveryReference),
            Reason = Optional(draft.Reason),
            AdjustmentRequestId = draft.AdjustmentRequestId,
            WriteOffRequestId = draft.WriteOffRequestId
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
            IssueSource = draft.Kind == PhysicalPostingKind.Issue ? "non_job" : null,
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

    public OpeningStageResult StageOpening(BusinessTransaction transaction, OpeningBatch approved, IReadOnlyList<OpeningLine> lines)
    {
        if (locked is not { } resources || resources.TransactionId != TransactionId() || staged)
        {
            throw new InvalidOperationException("An opening requires one complete stock lock set in the active transaction.");
        }
        if (approved.Status != OpeningStatus.Posted || approved.DecisionOperationId != transaction.ReceiptId
            || approved.DecidedBy != transaction.Actor.UserId || approved.DecidedAt != transaction.RecordedAt
            || string.IsNullOrWhiteSpace(approved.SignOffReference) || lines.Count == 0
            || lines.Any(line => line.BatchId != approved.Id)
            || !resources.Plan.Matches(new StockLockPlan(lines.Select(line => line.MaterialId))))
        {
            throw new InvalidOperationException("An opening requires its approved batch and exactly its locked materials.");
        }

        var access = IndependentApproval.Check(transaction.Actor, ApprovalKind.Opening, approved.PreparedBy);
        if (access != AccessDecision.Allowed) return new OpeningStageResult(Failure: BusinessFailure.Denied(access));
        var transitions = new Dictionary<Guid, StockTransition>();
        foreach (var line in lines)
        {
            var row = resources.Rows[line.MaterialId];
            if (!row.Material.IsActive || row.Material.BaseUnitId != line.BaseUnitId)
                return new OpeningStageResult(Failure: BusinessFailure.Invalid("lines", "Use active materials and their current base units."));
            var failure = row.Position.State.PlanOpening(line.Quantity, row.Material.AllowedDecimalPlaces, out var transition);
            if (failure != StockFailure.None)
            {
                return new OpeningStageResult(Failure: failure == StockFailure.OpeningAlreadyEstablished
                    ? OpeningCommands.AlreadyEstablished : MapFailure(failure));
            }
            if (!transitions.TryAdd(line.MaterialId, transition!))
                return new OpeningStageResult(Failure: BusinessFailure.Invalid("lines", "Use each material only once per opening batch."));
        }

        var effectiveDate = StockBusinessDate.At(transaction.RecordedAt);
        var postingId = lines.Any(line => line.Quantity > 0) ? Guid.NewGuid() : (Guid?)null;
        if (postingId is Guid id)
        {
            db.StockPostings.Add(new StockPosting
            {
                Id = id,
                OperationReceiptId = transaction.ReceiptId,
                ActorId = transaction.Actor.UserId,
                Kind = "opening",
                EffectiveDate = effectiveDate,
                RecordedAt = transaction.RecordedAt,
                Reason = approved.DecisionReason,
                OpeningBatchId = approved.Id
            });
        }

        List<OpeningMovement> movements = [];
        foreach (var line in lines)
        {
            var transition = transitions[line.MaterialId];
            var movementId = line.Quantity > 0 ? Guid.NewGuid() : (Guid?)null;
            if (movementId is Guid movement)
            {
                db.StockMovements.Add(new StockMovement
                {
                    Id = movement,
                    PostingId = postingId!.Value,
                    LineNumber = line.LineNumber,
                    MaterialId = line.MaterialId,
                    BaseUnitId = line.BaseUnitId,
                    Kind = "opening",
                    QuantityDelta = line.Quantity,
                    PositionPhysicalVersion = transition.After.PhysicalVersion,
                    OpeningLineId = line.Id
                });
                movements.Add(new OpeningMovement(line.Id, movement));
            }

            db.OpeningEstablishments.Add(new OpeningEstablishment
            {
                MaterialId = line.MaterialId,
                OpeningLineId = line.Id,
                OperationReceiptId = transaction.ReceiptId,
                OpeningMovementId = movementId,
                EstablishedAt = transaction.RecordedAt
            });
            resources.Rows[line.MaterialId].Position.ApplyOpening(transition, transaction.RecordedAt);
        }
        staged = true;
        return new OpeningStageResult(new StagedOpening(postingId, effectiveDate, movements,
            resources.Plan.MaterialIds.Select(id => new PostedPosition(id, transitions[id].Before, transitions[id].After)).ToArray()));
    }

    public ReservationStageResult StageReservations(BusinessTransaction transaction, IReadOnlyList<ReservationStockEffect> effects)
    {
        if (locked is not { } resources || resources.TransactionId != TransactionId() || staged)
        {
            throw new InvalidOperationException("Reservation staging requires one complete lock set in the active transaction.");
        }
        if (resources.Plan.JobIds.Length == 0 || effects.Count == 0)
        {
            return new ReservationStageResult(Failure: BusinessFailure.Invalid("lines", "Supply at least one locked job and reservation effect."));
        }

        foreach (var effect in effects)
        {
            if (!resources.Rows.ContainsKey(effect.MaterialId))
            {
                return new ReservationStageResult(RecomputeResources: true);
            }
            if (effect.ReservationDelta == 0)
            {
                return new ReservationStageResult(Failure: BusinessFailure.Invalid("lines",
                    "Reservation effects must be nonzero.", "quantity.invalid"));
            }
        }

        var transitions = new Dictionary<Guid, StockTransition>();
        var affectedSet = effects.Select(effect => effect.MaterialId).ToHashSet();
        var affectedMaterials = resources.Plan.MaterialIds.Where(affectedSet.Contains).ToArray();
        foreach (var materialId in affectedMaterials)
        {
            var row = resources.Rows[materialId];
            var materialEffects = effects.Where(effect => effect.MaterialId == materialId)
                .Select(effect => new StockEffect(0m, effect.ReservationDelta)).ToArray();
            if (materialEffects.Any(effect => effect.ReservationDelta > 0) && !row.Material.IsActive)
            {
                return new ReservationStageResult(Failure: new BusinessFailure(409, "job.materialInactive",
                    "Choose an active material with an active category and base unit."));
            }

            var result = row.Position.State.Plan(materialEffects, row.Material.AllowedDecimalPlaces, out var transition);
            if (result != StockFailure.None)
            {
                return new ReservationStageResult(Failure: MapFailure(result));
            }
            transitions.Add(materialId, transition!);
        }

        foreach (var materialId in affectedMaterials)
        {
            resources.Rows[materialId].Position.ApplyReservation(transitions[materialId], transaction.RecordedAt);
        }

        staged = true;
        var effectiveDate = StockBusinessDate.At(transaction.RecordedAt);
        return new ReservationStageResult(new StagedReservationPositions(effectiveDate,
            affectedMaterials.Select(id => new PostedPosition(id, transitions[id].Before, transitions[id].After)).ToArray()));
    }

    public IssueStageResult StageIssue(BusinessTransaction transaction, StockIssueDraft draft)
    {
        if (locked is not { } resources || resources.TransactionId != TransactionId() || staged)
        {
            throw new InvalidOperationException("Issue staging requires one complete lock set in the active transaction.");
        }

        var exceptionalIssue = draft.JobExceptionRequestId.HasValue;
        var access = exceptionalIssue ? JobWasteReplacements.ApproveAction.Check(transaction.Actor)
            : StaffAuthorization.Check(transaction.Actor, [PermissionKeys.StockIssuePost]);
        if (access != AccessDecision.Allowed)
        {
            return new IssueStageResult(Failure: BusinessFailure.Denied(access));
        }
        if (exceptionalIssue && (draft.Lines.Count != 1 || draft.Lines[0].Mode != IssueSourceMode.UnreservedJob))
            return new IssueStageResult(Failure: BusinessFailure.Invalid("lines", "An exceptional issue requires exactly one unreserved job issue."));

        var today = StockBusinessDate.At(transaction.RecordedAt);
        if (draft.EffectiveDate is { } requested && requested != today)
        {
            return new IssueStageResult(Failure: BusinessFailure.Invalid("effectiveDate",
                "Use the current Colombo business date.", "date.invalid"));
        }
        if (draft.Lines.Count is < 1 or > IssueCommands.MaximumLines)
        {
            return new IssueStageResult(Failure: BusinessFailure.Invalid("lines",
                $"Supply between 1 and {IssueCommands.MaximumLines} issue lines."));
        }
        if (!CatalogueText.ValidText(draft.Notes, CatalogueText.NotesLength))
        {
            return new IssueStageResult(Failure: BusinessFailure.Invalid("notes", "Use at most 1000 characters."));
        }
        var reference = Optional(draft.Reference);
        if (reference is not null && (reference.Length > IssueCommands.ReferenceLength || reference.Any(char.IsControl)))
        {
            return new IssueStageResult(Failure: BusinessFailure.Invalid("reference",
                "Supply a single-line issue reference of at most 128 characters."));
        }

        var lockedJobSet = resources.Plan.JobIds.ToHashSet();
        var effectsByMaterial = new Dictionary<Guid, List<StockEffect>>();
        for (var i = 0; i < draft.Lines.Count; i++)
        {
            var line = draft.Lines[i];
            if (!resources.Rows.TryGetValue(line.MaterialId, out var row))
            {
                return new IssueStageResult(RecomputeResources: true);
            }
            if (!row.Material.IsActive)
            {
                return new IssueStageResult(Failure: new BusinessFailure(409, "stock.materialInactive",
                    "The material is archived.", $"lines[{i}].materialId"));
            }
            if (line.BaseUnitId != row.Material.BaseUnitId)
            {
                return new IssueStageResult(Failure: BusinessFailure.Invalid($"lines[{i}].materialId",
                    "Use each material's current base unit.", "unit.mismatch"));
            }
            if (line.Quantity <= 0)
            {
                return new IssueStageResult(Failure: BusinessFailure.Invalid($"lines[{i}].quantity",
                    "Supply a positive exact quantity.", "quantity.invalid"));
            }

            if (!effectsByMaterial.TryGetValue(line.MaterialId, out var materialEffects))
            {
                materialEffects = [];
                effectsByMaterial[line.MaterialId] = materialEffects;
            }

            switch (line.Mode)
            {
                case IssueSourceMode.Reserved:
                    if (line.JobId is not Guid resJobId || !lockedJobSet.Contains(resJobId))
                        return new IssueStageResult(RecomputeResources: true);
                    if (line.RequirementId is not Guid || Optional(line.NonJobPurpose) is not null
                        || line.Allocations is null || line.Allocations.Count == 0
                        || line.Allocations.Any(item => item.Quantity <= 0)
                        || line.Allocations.Sum(item => item.Quantity) != line.Quantity)
                    {
                        return new IssueStageResult(Failure: BusinessFailure.Invalid($"lines[{i}]",
                            "Reserved issue lines require matching requirement and reservation allocations."));
                    }
                    materialEffects.Add(new StockEffect(-line.Quantity, -line.Quantity));
                    break;

                case IssueSourceMode.UnreservedJob:
                    if (line.JobId is not Guid unresJobId || !lockedJobSet.Contains(unresJobId))
                        return new IssueStageResult(RecomputeResources: true);
                    if (line.RequirementId is not Guid || Optional(line.NonJobPurpose) is not null
                        || line.Allocations is { Count: > 0 })
                    {
                        return new IssueStageResult(Failure: BusinessFailure.Invalid($"lines[{i}]",
                            "Unreserved job issue lines require a requirement without allocations or non-job purpose."));
                    }
                    materialEffects.Add(new StockEffect(-line.Quantity, 0m));
                    break;

                case IssueSourceMode.UnreservedNonJob:
                    if (line.JobId is not null || line.RequirementId is not null || line.Allocations is { Count: > 0 }
                        || Optional(line.NonJobPurpose) is null)
                    {
                        return new IssueStageResult(Failure: BusinessFailure.Invalid($"lines[{i}]",
                            "Non-job issue lines require an explicit purpose without job references."));
                    }
                    materialEffects.Add(new StockEffect(-line.Quantity, 0m));
                    break;

                default:
                    return new IssueStageResult(Failure: Unsupported);
            }
        }

        var affectedMaterials = resources.Plan.MaterialIds.Where(effectsByMaterial.ContainsKey).ToArray();
        var transitions = new Dictionary<Guid, StockTransition>(affectedMaterials.Length);
        foreach (var materialId in affectedMaterials)
        {
            var row = resources.Rows[materialId];
            var failure = row.Position.State.Plan(effectsByMaterial[materialId], row.Material.AllowedDecimalPlaces, out var transition);
            if (failure != StockFailure.None)
            {
                return new IssueStageResult(Failure: MapFailure(failure));
            }
            transitions.Add(materialId, transition!);
        }

        var posting = new StockPosting
        {
            Id = Guid.NewGuid(),
            ActorId = transaction.Actor.UserId,
            OperationReceiptId = transaction.ReceiptId,
            Kind = "issue",
            EffectiveDate = draft.EffectiveDate ?? today,
            RecordedAt = transaction.RecordedAt,
            IssueReference = reference,
            Reason = Optional(draft.Notes)
        };

        var movements = new StockMovement[draft.Lines.Count];
        var stagedMovements = new StagedIssueMovement[draft.Lines.Count];
        for (var i = 0; i < draft.Lines.Count; i++)
        {
            var line = draft.Lines[i];
            var after = transitions[line.MaterialId].After;
            var movementId = Guid.NewGuid();
            movements[i] = new StockMovement
            {
                Id = movementId,
                PostingId = posting.Id,
                LineNumber = i + 1,
                MaterialId = line.MaterialId,
                BaseUnitId = line.BaseUnitId,
                Kind = "issue",
                QuantityDelta = -line.Quantity,
                RequirementId = line.RequirementId,
                IssueSource = IssueSourceModes.ToDatabaseValue(line.Mode),
                NonJobPurpose = Optional(line.NonJobPurpose),
                PositionPhysicalVersion = after.PhysicalVersion
            };
            stagedMovements[i] = new StagedIssueMovement(movementId, i + 1, line.MaterialId, after.PhysicalVersion, after.Version);
        }

        foreach (var materialId in affectedMaterials)
        {
            resources.Rows[materialId].Position.ApplyIssue(transitions[materialId], transaction.RecordedAt);
        }
        db.StockPostings.Add(posting);
        db.StockMovements.AddRange(movements);
        staged = true;

        return new IssueStageResult(new StagedIssue(posting.Id, posting.EffectiveDate, stagedMovements,
            affectedMaterials.Select(id => new PostedPosition(id, transitions[id].Before, transitions[id].After)).ToArray()));
    }

    public ReturnStageResult StageReturn(BusinessTransaction transaction, DateOnly effectiveDate, IReadOnlyList<StockReturnLineDraft> lines)
    {
        if (locked is not { } resources || resources.TransactionId != TransactionId() || staged)
            throw new InvalidOperationException("A return requires one complete stock lock set in the active transaction.");

        var requested = new StockLockPlan(lines.Select(line => line.Issue.MaterialId),
            lines.Where(line => line.Issue.JobId.HasValue).Select(line => line.Issue.JobId!.Value));
        if (lines.Count == 0 || !requested.Matches(resources.Plan))
            throw new InvalidOperationException("Return lines must use the declared job and material set.");

        var transitions = new Dictionary<Guid, StockTransition>();
        foreach (var group in lines.GroupBy(line => line.Issue.MaterialId))
        {
            var row = resources.Rows[group.Key];
            if (group.Any(line => line.Quantity <= 0 || line.Issue.BaseUnitId != row.Material.BaseUnitId))
                throw new InvalidOperationException("Return lines must have a positive quantity in the locked material's base unit.");

            var effects = group.Select(line => new StockEffect(line.Quantity, 0m)).ToArray();
            var failure = row.Position.State.Plan(effects, row.Material.AllowedDecimalPlaces, out var transition);
            if (failure != StockFailure.None)
                return new ReturnStageResult(Failure: MapFailure(failure));
            transitions.Add(group.Key, transition!);
        }

        var posting = new StockPosting
        {
            Id = Guid.NewGuid(),
            OperationReceiptId = transaction.ReceiptId,
            ActorId = transaction.Actor.UserId,
            Kind = IssueDisposition.ReusableReturn,
            EffectiveDate = effectiveDate,
            RecordedAt = transaction.RecordedAt
        };
        db.StockPostings.Add(posting);

        var stagedLines = new StagedReturnLine[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var issue = line.Issue;
            var after = transitions[issue.MaterialId].After;
            var movementId = Guid.NewGuid();
            var dispositionId = Guid.NewGuid();
            db.StockMovements.Add(new StockMovement
            {
                Id = movementId,
                PostingId = posting.Id,
                LineNumber = i + 1,
                MaterialId = issue.MaterialId,
                BaseUnitId = issue.BaseUnitId,
                Kind = posting.Kind,
                QuantityDelta = line.Quantity,
                RequirementId = issue.RequirementId,
                PositionPhysicalVersion = after.PhysicalVersion
            });
            db.IssueDispositions.Add(new IssueDisposition
            {
                Id = dispositionId,
                IssueMovementId = issue.MovementId,
                OperationReceiptId = transaction.ReceiptId,
                EventNo = i + 1,
                QuantityDelta = line.Quantity,
                ReturnMovementId = movementId,
                RecordedAt = transaction.RecordedAt,
                EffectiveDate = effectiveDate,
                ActorId = transaction.Actor.UserId,
                Reason = line.Reason
            });
            stagedLines[i] = new StagedReturnLine(movementId, dispositionId, i + 1, after.PhysicalVersion, after.Version);
        }

        foreach (var (id, transition) in transitions)
            resources.Rows[id].Position.ApplyPhysical(transition, transaction.RecordedAt);
        staged = true;

        return new ReturnStageResult(new StagedReturn(posting.Id, effectiveDate, stagedLines,
            resources.Plan.MaterialIds.Select(id => new PostedPosition(id, transitions[id].Before, transitions[id].After)).ToArray()));
    }

    public Guid StagePostIssueWaste(BusinessTransaction transaction, PostIssueWasteRequest request)
    {
        var requested = new StockLockPlan([request.MaterialId], [request.JobId]);
        if (locked is not { } resources || resources.TransactionId != TransactionId() || staged
            || !resources.Plan.Matches(requested) || request.Status != StockControlRequest.Posted
            || StockControlAccess.WasteApprove.Check(transaction.Actor) != AccessDecision.Allowed)
            throw new InvalidOperationException("Approved post-issue waste requires the locked job, position and independent decision.");

        var id = Guid.NewGuid();
        db.IssueDispositions.Add(new IssueDisposition
        {
            Id = id,
            IssueMovementId = request.IssueMovementId,
            OperationReceiptId = transaction.ReceiptId,
            EventNo = 1,
            Kind = IssueDisposition.PostIssueWaste,
            QuantityDelta = request.Quantity,
            WasteRequestId = request.Id,
            RecordedAt = transaction.RecordedAt,
            EffectiveDate = StockBusinessDate.At(transaction.RecordedAt),
            ActorId = transaction.Actor.UserId,
            Reason = "Approved post-issue waste"
        });
        staged = true;
        return id;
    }

    private static BusinessFailure? ValidateDraft(PhysicalPostingDraft draft, DateOnly today, out string? kind)
    {
        kind = draft.Kind switch
        {
            PhysicalPostingKind.Receipt => "receipt",
            PhysicalPostingKind.Issue => "issue",
            PhysicalPostingKind.InStockWaste => "in_stock_waste",
            PhysicalPostingKind.Adjustment => "adjustment",
            PhysicalPostingKind.ReceiptCorrection => "receipt_correction",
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
        var isReceipt = draft.Kind == PhysicalPostingKind.Receipt;
        var isAdjustment = draft.Kind == PhysicalPostingKind.Adjustment;
        var isWriteOff = draft.Kind == PhysicalPostingKind.InStockWaste;
        if (isWriteOff != draft.WriteOffRequestId.HasValue ||
            (isWriteOff && (draft.WriteOffRequestId == Guid.Empty || draft.Lines.Count != 1)))
        {
            return BusinessFailure.Invalid("writeOffRequestId", "A write-off needs an approved request and one movement.");
        }
        if (isAdjustment != draft.AdjustmentRequestId.HasValue ||
            (isAdjustment && (draft.AdjustmentRequestId == Guid.Empty || draft.Lines.Count != 1 || Optional(draft.Reason) is null)))
        {
            return BusinessFailure.Invalid("adjustmentRequestId", "An adjustment needs a request, one movement and a decision reason.");
        }
        if (!CatalogueText.ValidText(draft.Reason, CatalogueText.NotesLength) ||
            !CatalogueText.ValidText(draft.DeliveryReference, ReceiptCommands.ReferenceLength) ||
            (!isReceipt && (draft.SupplierId is not null || Optional(draft.DeliveryReference) is not null)))
        {
            return BusinessFailure.Invalid("reference", "Use a supported delivery reference or reason.");
        }
        if (isReceipt && (draft.SupplierId == Guid.Empty || Optional(draft.DeliveryReference) is null))
        {
            return BusinessFailure.Invalid("deliveryReference", "Supply a delivery reference and a valid supplier when applicable.");
        }
        if ((draft.Kind == PhysicalPostingKind.InStockWaste || (isReceipt && draft.SupplierId is null)) &&
            Optional(draft.Reason) is null)
        {
            return BusinessFailure.Invalid("reason", "Supply the stock waste reason or the reason for a receipt without a supplier.");
        }
        if (draft.Kind == PhysicalPostingKind.ReceiptCorrection && (draft.Lines.Count != 1 || Optional(draft.Reason) is null))
            return BusinessFailure.Invalid("lines", "A receipt correction needs one movement and a reason.");

        if (draft.Lines.Count == 0)
        {
            return BusinessFailure.Invalid("lines", "Supply at least one physical movement.");
        }

        var isIssue = draft.Kind == PhysicalPostingKind.Issue;
        foreach (var line in draft.Lines)
        {
            var invalidSign = isAdjustment ? line.QuantityDelta == 0
                : isReceipt ? line.QuantityDelta <= 0 : line.QuantityDelta >= 0;
            if (invalidSign || !CatalogueText.ValidText(line.NonJobPurpose, 1000)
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
