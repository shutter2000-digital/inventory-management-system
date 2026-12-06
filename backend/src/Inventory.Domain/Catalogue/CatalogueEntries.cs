using Inventory.Domain.Stock;

namespace Inventory.Domain.Catalogue;

public abstract class CatalogueEntry
{
    protected CatalogueEntry() { }

    protected CatalogueEntry(Guid id, CatalogueText code, CatalogueText name, Guid actor, DateTimeOffset now)
    {
        Id = id;
        Code = code.Display;
        CodeKey = code.Key;
        Name = name.Display;
        IsActive = true;
        CreatedBy = UpdatedBy = actor;
        CreatedAt = UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string CodeKey { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public long Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public Guid UpdatedBy { get; private set; }

    protected void EditLabel(CatalogueText code, CatalogueText name, Guid actor, DateTimeOffset now)
    {
        Code = code.Display;
        CodeKey = code.Key;
        Name = name.Display;
        RecordChange(actor, now);
    }

    public void Archive(Guid actor, DateTimeOffset now)
    {
        IsActive = false;
        RecordChange(actor, now);
    }

    private void RecordChange(Guid actor, DateTimeOffset now)
    {
        Version = checked(Version + 1);
        UpdatedBy = actor;
        UpdatedAt = now;
    }
}

public sealed class MaterialCategory : CatalogueEntry
{
    private MaterialCategory() { }

    public MaterialCategory(Guid id, CatalogueText code, CatalogueText name, Guid actor, DateTimeOffset now)
        : base(id, code, name, actor, now) => NameKey = name.Key;

    public string NameKey { get; private set; } = string.Empty;

    public void Edit(CatalogueText code, CatalogueText name, Guid actor, DateTimeOffset now)
    {
        EditLabel(code, name, actor, now);
        NameKey = name.Key;
    }
}

public sealed class UnitOfMeasure : CatalogueEntry
{
    private UnitOfMeasure() { }

    public UnitOfMeasure(Guid id, CatalogueText code, CatalogueText name, CatalogueText symbol, short precision,
        Guid actor, DateTimeOffset now) : base(id, code, name, actor, now)
    {
        Symbol = symbol.Display;
        SymbolKey = symbol.Key;
        MaxDecimalPlaces = precision;
    }

    public string Symbol { get; private set; } = string.Empty;
    public string SymbolKey { get; private set; } = string.Empty;
    public short MaxDecimalPlaces { get; private set; }

    public void Edit(CatalogueText code, CatalogueText name, CatalogueText symbol, short precision,
        Guid actor, DateTimeOffset now)
    {
        EditLabel(code, name, actor, now);
        Symbol = symbol.Display;
        SymbolKey = symbol.Key;
        MaxDecimalPlaces = precision;
    }
}

public sealed class Material : CatalogueEntry
{
    private Material() { }

    public Material(Guid id, CatalogueText code, CatalogueText name, MaterialSettings settings,
        Guid actor, DateTimeOffset now) : base(id, code, name, actor, now) => Apply(settings);

    public Guid CategoryId { get; private set; }
    public Guid BaseUnitId { get; private set; }
    public short AllowedDecimalPlaces { get; private set; }
    public decimal? LowStockThreshold { get; private set; }
    public string? Notes { get; private set; }

    public void Edit(CatalogueText code, CatalogueText name, MaterialSettings settings, Guid actor, DateTimeOffset now)
    {
        EditLabel(code, name, actor, now);
        Apply(settings);
    }

    private void Apply(MaterialSettings settings)
    {
        CategoryId = settings.CategoryId;
        BaseUnitId = settings.BaseUnitId;
        AllowedDecimalPlaces = settings.Precision;
        LowStockThreshold = settings.Threshold;
        Notes = settings.Notes;
    }
}

public sealed record MaterialSettings(Guid CategoryId, Guid BaseUnitId, short Precision, decimal? Threshold, string? Notes);

public sealed class StockPosition
{
    private StockPosition() { }

    public StockPosition(Guid materialId, DateTimeOffset now)
    {
        MaterialId = materialId;
        UpdatedAt = now;
    }

    public Guid MaterialId { get; private set; }
    public decimal OnHand { get; private set; }
    public decimal Reserved { get; private set; }
    public long PhysicalVersion { get; private set; }
    public long Version { get; private set; }
    public bool OpeningEstablished { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public decimal Available => OnHand - Reserved;
    public bool HasRecordedUse => OpeningEstablished || OnHand != 0 || Reserved != 0 || PhysicalVersion != 0 || Version != 0;
    public StockState State => new(OnHand, Reserved, PhysicalVersion, Version, OpeningEstablished);

    public void ApplyPhysical(StockTransition transition, DateTimeOffset recordedAt)
    {
        if (transition.Before != State || transition.After.Reserved != Reserved
            || transition.After.PhysicalVersion != PhysicalVersion + 1)
        {
            throw new InvalidOperationException("The physical transition does not match the locked position.");
        }

        OnHand = transition.After.OnHand;
        PhysicalVersion = transition.After.PhysicalVersion;
        Version = transition.After.Version;
        UpdatedAt = recordedAt;
    }

    public void ApplyOpening(StockTransition transition, DateTimeOffset recordedAt)
    {
        if (!State.CanEstablishOpening || transition.Before != State || !transition.After.OpeningEstablished)
        {
            throw new InvalidOperationException("An opening transition requires an eligible locked position.");
        }

        OnHand = transition.After.OnHand;
        PhysicalVersion = transition.After.PhysicalVersion;
        Version = transition.After.Version;
        OpeningEstablished = true;
        UpdatedAt = recordedAt;
    }

    public void ApplyReservation(StockTransition transition, DateTimeOffset recordedAt)
    {
        if (transition.Before != State || transition.After.OnHand != OnHand
            || transition.After.PhysicalVersion != PhysicalVersion
            || transition.After.Version != Version + 1
            || !OpeningEstablished || !transition.After.OpeningEstablished)
        {
            throw new InvalidOperationException("The reservation transition does not match the locked position.");
        }

        Reserved = transition.After.Reserved;
        Version = transition.After.Version;
        UpdatedAt = recordedAt;
    }

    public void ApplyIssue(StockTransition transition, DateTimeOffset recordedAt)
    {
        if (transition.Before != State
            || !OpeningEstablished || !transition.After.OpeningEstablished
            || transition.After.OnHand >= OnHand
            || transition.After.Reserved > Reserved
            || transition.After.PhysicalVersion != PhysicalVersion + 1
            || transition.After.Version != Version + 1)
        {
            throw new InvalidOperationException("The issue transition does not match the locked position.");
        }

        OnHand = transition.After.OnHand;
        Reserved = transition.After.Reserved;
        PhysicalVersion = transition.After.PhysicalVersion;
        Version = transition.After.Version;
        UpdatedAt = recordedAt;
    }
}
