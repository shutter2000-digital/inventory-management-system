using Inventory.Application.Authorization;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Application.Catalogue;

public sealed class CatalogueCommands(ICatalogueWriter store, IBusinessOperations operations)
{
    public const string CreateMaterial = "CreateMaterial";
    public const string UpdateMaterial = "UpdateMaterial";
    public const string ArchiveMaterial = "ArchiveMaterial";
    public const string CreateCategory = "CreateMaterialCategory";
    public const string UpdateCategory = "UpdateMaterialCategory";
    public const string ArchiveCategory = "ArchiveMaterialCategory";
    public const string CreateUnit = "CreateUnitOfMeasure";
    public const string UpdateUnit = "UpdateUnitOfMeasure";
    public const string ArchiveUnit = "ArchiveUnitOfMeasure";

    private static readonly BusinessFailure ArchivingBlocked =
        new(409, "catalogue.archiveBlocked", "Stock, references or unreviewed dependencies prevent archiving.");
    private static readonly BusinessFailure HistoryProtected =
        new(409, "catalogue.historyProtected", "Recorded use or unreviewed history prevents changing the quantity meaning.");

    public Task<BusinessResult<MaterialView>> CreateMaterialAsync(Guid key, MaterialInput input, CancellationToken ct) =>
        SaveMaterialAsync(key, null, null, input, ct);

    public Task<BusinessResult<MaterialView>> UpdateMaterialAsync(Guid key, Guid id, long expectedVersion, MaterialInput input,
        CancellationToken ct) => SaveMaterialAsync(key, id, expectedVersion, input, ct);

    private Task<BusinessResult<MaterialView>> SaveMaterialAsync(Guid key, Guid? id, long? expectedVersion, MaterialInput input,
        CancellationToken ct)
    {
        var error = ValidateMaterial(input, out var code, out var name);
        if (error is not null)
        {
            return Task.FromResult(BusinessResult<MaterialView>.Reject(error));
        }

        var payload = new MaterialSettings(input.CategoryId, input.BaseUnitId, (short)input.QuantityPrecision,
            input.LowStockThreshold, string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim());
        var operation = new BusinessOperation(key, id is null ? CreateMaterial : UpdateMaterial, id);

        return operations.ExecuteAsync(operation, new { code = code.Display, name = name.Display, payload, expectedVersion },
            async (transaction, token) =>
            {
                var (_, actor, now) = transaction;
                Material? material = null;
                StockPosition? position = null;
                if (id is Guid materialId)
                {
                    position = await store.LockPositionAsync(materialId, token);
                    material = await store.LockMaterialAsync(materialId, token);
                    if (CheckEditable(material, expectedVersion!.Value) is { } invalid)
                    {
                        return BusinessResult<MaterialView>.Reject(invalid);
                    }
                    if (position is null)
                    {
                        return BusinessResult<MaterialView>.Reject(BusinessFailure.Unavailable);
                    }
                    if ((material!.BaseUnitId != payload.BaseUnitId || material.AllowedDecimalPlaces != payload.Precision)
                        && (position.HasRecordedUse || await store.HasOpeningHistoryAsync(materialId, token)
                            || await store.HasJobRequirementHistoryAsync(materialId, token)
                            || await store.HasUnreviewedDependentsAsync(token)))
                    {
                        return BusinessResult<MaterialView>.Reject(HistoryProtected);
                    }
                }

                if (await store.LockCategoryAsync(payload.CategoryId, token) is not { IsActive: true })
                {
                    return BusinessResult<MaterialView>.Reject(BusinessFailure.Invalid("categoryId", "Choose an active category."));
                }
                // Archive and precision changes lock the same unit before validating references.
                // Lock both units in database UUID order so an edit can snapshot its former unit as well.
                var units = await LockUnitsAsync(material?.BaseUnitId, payload.BaseUnitId, token);
                var unit = units.GetValueOrDefault(payload.BaseUnitId);
                if (unit is not { IsActive: true })
                {
                    return BusinessResult<MaterialView>.Reject(BusinessFailure.Invalid("baseUnitId", "Choose an active base unit."));
                }
                if (payload.Precision > unit.MaxDecimalPlaces)
                {
                    return BusinessResult<MaterialView>.Reject(BusinessFailure.Invalid("quantityPrecision",
                        "The material precision exceeds the base unit precision.", "quantity.precision"));
                }

                if (material is null)
                {
                    material = new Material(Guid.NewGuid(), code, name, payload, actor.UserId, now);
                    position = new StockPosition(material.Id, now);
                    store.Add(material, position);
                    return MaterialChange(material, position, unit, null, created: true);
                }

                var before = ReadMaterial(material, position!, units[material.BaseUnitId]);
                material.Edit(code, name, payload, actor.UserId, now);
                return MaterialChange(material, position!, unit, before);
            }, ct);
    }

    public Task<BusinessResult<MaterialView>> ArchiveMaterialAsync(Guid key, Guid id, ArchiveInput input, CancellationToken ct) =>
        ArchiveEntryAsync(new BusinessOperation(key, ArchiveMaterial, id), input,
            async (actor, now, reason, token) =>
            {
                var position = await store.LockPositionAsync(id, token);
                var material = await store.LockMaterialAsync(id, token);
                if (CheckEditable(material, input.ExpectedVersion) is { } invalid)
                {
                    return BusinessResult<MaterialView>.Reject(invalid);
                }
                if (position is null)
                {
                    return BusinessResult<MaterialView>.Reject(BusinessFailure.Unavailable);
                }
                if (position.OnHand != 0 || position.Reserved != 0 || await store.HasUnresolvedOpeningAsync(id, token)
                    || await store.HasPendingAdjustmentAsync(id, token)
                    || await store.HasPendingStockControlAsync(id, token)
                    || await store.HasActiveApprovedJobDemandAsync(id, token)
                    || await store.HasOutstandingReservationsAsync(id, token)
                    || await store.HasUnreviewedDependentsAsync(token))
                {
                    return BusinessResult<MaterialView>.Reject(ArchivingBlocked);
                }
                var unit = await store.LockUnitAsync(material!.BaseUnitId, token);
                if (unit is null)
                {
                    return BusinessResult<MaterialView>.Reject(BusinessFailure.Unavailable);
                }
                var before = ReadMaterial(material, position, unit);
                material.Archive(actor.UserId, now);
                return MaterialChange(material, position, unit, before, reason);
            }, ct);

    public Task<BusinessResult<CategoryView>> CreateCategoryAsync(Guid key, CategoryInput input, CancellationToken ct) =>
        SaveCategoryAsync(key, null, null, input, ct);

    public Task<BusinessResult<CategoryView>> UpdateCategoryAsync(Guid key, Guid id, long expectedVersion, CategoryInput input,
        CancellationToken ct) => SaveCategoryAsync(key, id, expectedVersion, input, ct);

    private Task<BusinessResult<CategoryView>> SaveCategoryAsync(Guid key, Guid? id, long? expectedVersion, CategoryInput input,
        CancellationToken ct)
    {
        if (ValidateLabel(input.Code, input.Name, out var code, out var name) is { } invalid)
        {
            return Task.FromResult(BusinessResult<CategoryView>.Reject(invalid));
        }

        var operation = new BusinessOperation(key, id is null ? CreateCategory : UpdateCategory, id);
        return operations.ExecuteAsync(operation, new { code = code.Display, name = name.Display, expectedVersion },
            async (transaction, token) =>
            {
                var (_, actor, now) = transaction;
                if (id is not Guid categoryId)
                {
                    var created = new MaterialCategory(Guid.NewGuid(), code, name, actor.UserId, now);
                    store.Add(created);
                    return CategoryChange(created, null, created: true);
                }

                var category = await store.LockCategoryAsync(categoryId, token);
                if (CheckEditable(category, expectedVersion!.Value) is { } conflict)
                {
                    return BusinessResult<CategoryView>.Reject(conflict);
                }
                var before = ReadCategory(category!);
                category!.Edit(code, name, actor.UserId, now);
                return CategoryChange(category, before);
            }, ct);
    }

    public Task<BusinessResult<CategoryView>> ArchiveCategoryAsync(Guid key, Guid id, ArchiveInput input, CancellationToken ct) =>
        ArchiveEntryAsync(new BusinessOperation(key, ArchiveCategory, id), input,
            async (actor, now, reason, token) =>
            {
                var category = await store.LockCategoryAsync(id, token);
                if (CheckEditable(category, input.ExpectedVersion) is { } invalid)
                {
                    return BusinessResult<CategoryView>.Reject(invalid);
                }
                if (await store.HasActiveCategoryReferencesAsync(id, token))
                {
                    return BusinessResult<CategoryView>.Reject(ArchivingBlocked);
                }
                var before = ReadCategory(category!);
                category!.Archive(actor.UserId, now);
                return CategoryChange(category, before, reason);
            }, ct);

    public Task<BusinessResult<UnitView>> CreateUnitAsync(Guid key, UnitInput input, CancellationToken ct) =>
        SaveUnitAsync(key, null, null, input, ct);

    public Task<BusinessResult<UnitView>> UpdateUnitAsync(Guid key, Guid id, long expectedVersion, UnitInput input,
        CancellationToken ct) => SaveUnitAsync(key, id, expectedVersion, input, ct);

    private Task<BusinessResult<UnitView>> SaveUnitAsync(Guid key, Guid? id, long? expectedVersion, UnitInput input,
        CancellationToken ct)
    {
        if (ValidateLabel(input.Code, input.Name, out var code, out var name) is { } invalid)
        {
            return Task.FromResult(BusinessResult<UnitView>.Reject(invalid));
        }
        if (!CatalogueText.TryCreate(input.Symbol, CatalogueText.SymbolLength, out var symbol))
        {
            return Task.FromResult(BusinessResult<UnitView>.Reject(BusinessFailure.Invalid("symbol", "Enter a unit symbol of at most 32 characters.")));
        }
        if (!QuantityLimits.SupportsPrecision(input.Precision))
        {
            return Task.FromResult(BusinessResult<UnitView>.Reject(BusinessFailure.Invalid("precision", "Use a precision from zero to six.", "quantity.precision")));
        }

        var precision = (short)input.Precision;
        var operation = new BusinessOperation(key, id is null ? CreateUnit : UpdateUnit, id);
        return operations.ExecuteAsync(operation, new { code = code.Display, name = name.Display, symbol = symbol.Display, precision, expectedVersion },
            async (transaction, token) =>
            {
                var (_, actor, now) = transaction;
                if (id is not Guid unitId)
                {
                    var created = new UnitOfMeasure(Guid.NewGuid(), code, name, symbol, precision, actor.UserId, now);
                    store.Add(created);
                    return UnitChange(created, null, created: true);
                }

                var unit = await store.LockUnitAsync(unitId, token);
                if (CheckEditable(unit, expectedVersion!.Value) is { } conflict)
                {
                    return BusinessResult<UnitView>.Reject(conflict);
                }
                if ((unit!.Code != code.Display || unit.Name != name.Display || unit.Symbol != symbol.Display || unit.MaxDecimalPlaces != precision)
                    && (await store.HasUnreviewedDependentsAsync(token) || await store.HasRecordedUnitUseAsync(unitId, token)))
                {
                    return BusinessResult<UnitView>.Reject(HistoryProtected);
                }
                if (precision < unit.MaxDecimalPlaces && await store.HasUnitPrecisionConflictAsync(unitId, precision, token))
                {
                    return BusinessResult<UnitView>.Reject(BusinessFailure.Invalid("precision",
                        "The precision is below that of a material referencing this unit.", "quantity.precision"));
                }
                var before = ReadUnit(unit);
                unit.Edit(code, name, symbol, precision, actor.UserId, now);
                return UnitChange(unit, before);
            }, ct);
    }

    public Task<BusinessResult<UnitView>> ArchiveUnitAsync(Guid key, Guid id, ArchiveInput input, CancellationToken ct) =>
        ArchiveEntryAsync(new BusinessOperation(key, ArchiveUnit, id), input,
            async (actor, now, reason, token) =>
            {
                var unit = await store.LockUnitAsync(id, token);
                if (CheckEditable(unit, input.ExpectedVersion) is { } invalid)
                {
                    return BusinessResult<UnitView>.Reject(invalid);
                }
                if (await store.HasActiveUnitReferencesAsync(id, token))
                {
                    return BusinessResult<UnitView>.Reject(ArchivingBlocked);
                }
                var before = ReadUnit(unit!);
                unit!.Archive(actor.UserId, now);
                return UnitChange(unit, before, reason);
            }, ct);

    private Task<BusinessResult<T>> ArchiveEntryAsync<T>(BusinessOperation operation, ArchiveInput input,
        Func<StaffActor, DateTimeOffset, string, CancellationToken, Task<BusinessResult<T>>> apply, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Reason) || !CatalogueText.ValidText(input.Reason, CatalogueText.NotesLength))
        {
            return Task.FromResult(BusinessResult<T>.Reject(BusinessFailure.Invalid("reason", "Enter an archive reason of at most 1000 characters.")));
        }

        var reason = input.Reason.Trim();
        return operations.ExecuteAsync(operation, new { input.ExpectedVersion, reason },
            (transaction, token) => apply(transaction.Actor, transaction.RecordedAt, reason, token), ct);
    }

    private async Task<Dictionary<Guid, UnitOfMeasure>> LockUnitsAsync(Guid? previous, Guid next, CancellationToken ct)
    {
        var ids = previous is Guid old && old != next ? new[] { old, next } : [next];
        var units = new Dictionary<Guid, UnitOfMeasure>();
        // System.Guid compares the same UUID components in order as PostgreSQL.
        foreach (var id in ids.Order())
        {
            if (await store.LockUnitAsync(id, ct) is { } unit)
            {
                units.Add(id, unit);
            }
        }
        return units;
    }

    internal static BusinessFailure? CheckEditable(CatalogueEntry? entry, long version) => entry switch
    {
        null => BusinessFailure.NotFound,
        _ when entry.Version != version => BusinessFailure.StaleVersion,
        _ when !entry.IsActive => new BusinessFailure(409, "catalogue.inactive", "The record is archived."),
        _ => null
    };

    private static BusinessFailure? ValidateMaterial(MaterialInput input, out CatalogueText code, out CatalogueText name)
    {
        if (ValidateLabel(input.Code, input.Name, out code, out name) is { } invalid) return invalid;
        if (input.CategoryId == Guid.Empty) return BusinessFailure.Invalid("categoryId", "Choose a category.");
        if (input.BaseUnitId == Guid.Empty) return BusinessFailure.Invalid("baseUnitId", "Choose a base unit.");
        if (!QuantityLimits.SupportsPrecision(input.QuantityPrecision))
            return BusinessFailure.Invalid("quantityPrecision", "Use a precision from zero to six.", "quantity.precision");
        if (input.LowStockThreshold is decimal threshold)
        {
            if (!QuantityLimits.ValidThreshold(threshold))
                return BusinessFailure.Invalid("lowStockThreshold", "Use a supported nonnegative threshold.", "quantity.invalid");
            if (!QuantityLimits.FitsPrecision(threshold, input.QuantityPrecision))
                return BusinessFailure.Invalid("lowStockThreshold", "The threshold exceeds the material precision.", "quantity.precision");
        }
        return CatalogueText.ValidText(input.Notes, CatalogueText.NotesLength)
            ? null : BusinessFailure.Invalid("notes", "Use at most 1000 characters.");
    }

    private static BusinessFailure? ValidateLabel(string codeInput, string nameInput, out CatalogueText code, out CatalogueText name)
    {
        name = default;
        if (!CatalogueText.TryCreate(codeInput, CatalogueText.CodeLength, out code))
            return BusinessFailure.Invalid("code", "Enter a code of at most 64 characters.");
        return CatalogueText.TryCreate(nameInput, CatalogueText.NameLength, out name)
            ? null : BusinessFailure.Invalid("name", "Enter a name of at most 200 characters.");
    }

    private static MaterialView ReadMaterial(Material row, StockPosition position, UnitOfMeasure unit) =>
        new(row.Id, row.Code, row.Name, row.CategoryId, row.BaseUnitId, new UnitSummary(unit.Id, unit.Symbol, unit.Name, unit.MaxDecimalPlaces),
            row.AllowedDecimalPlaces, row.LowStockThreshold, row.Notes, row.IsActive, row.Version, position.OpeningEstablished,
            row.CreatedAt, row.UpdatedAt);

    private static CategoryView ReadCategory(MaterialCategory row) =>
        new(row.Id, row.Code, row.Name, row.IsActive, row.Version, row.CreatedAt, row.UpdatedAt);

    private static UnitView ReadUnit(UnitOfMeasure row) =>
        new(row.Id, row.Code, row.Name, row.Symbol, row.MaxDecimalPlaces, row.IsActive, row.Version, row.CreatedAt, row.UpdatedAt);

    private static BusinessResult<MaterialView> MaterialChange(Material row, StockPosition position, UnitOfMeasure unit,
        MaterialView? before, string? reason = null, bool created = false)
    {
        var after = ReadMaterial(row, position, unit);
        return BusinessResult<MaterialView>.Change(after,
            new BusinessAudit("material", row.Id, before, after, reason),
            created ? "/api/v1/materials/" + row.Id : null);
    }

    private static BusinessResult<CategoryView> CategoryChange(MaterialCategory row, CategoryView? before,
        string? reason = null, bool created = false)
    {
        var after = ReadCategory(row);
        return BusinessResult<CategoryView>.Change(after, new BusinessAudit("material_category", row.Id, before, after, reason),
            created ? "/api/v1/categories/" + row.Id : null);
    }

    private static BusinessResult<UnitView> UnitChange(UnitOfMeasure row, UnitView? before,
        string? reason = null, bool created = false)
    {
        var after = ReadUnit(row);
        return BusinessResult<UnitView>.Change(after, new BusinessAudit("unit_of_measure", row.Id, before, after, reason),
            created ? "/api/v1/units/" + row.Id : null);
    }
}
