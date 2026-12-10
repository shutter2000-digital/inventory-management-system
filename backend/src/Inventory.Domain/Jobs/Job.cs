using Inventory.Domain.Catalogue;

namespace Inventory.Domain.Jobs;

public enum JobStatus
{
    Draft,
    Active,
    Completed,
    Cancelled
}

public sealed class Job
{
    public const int ReferenceLength = 128;
    public const int TitleLength = 200;
    public const int MaximumRequirements = 100;

    private Job() { }

    public Job(Guid id, CatalogueText reference, string title, Guid actorId, DateTimeOffset now)
    {
        Id = id;
        Reference = reference.Display;
        ReferenceKey = reference.Key;
        Title = title;
        Status = JobStatus.Draft;
        CurrentRequirementRevision = 1;
        CreatedBy = UpdatedBy = actorId;
        CreatedAt = UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public string Reference { get; private set; } = null!;
    public string ReferenceKey { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public JobStatus Status { get; private set; }
    public long Version { get; private set; }
    public long CurrentRequirementRevision { get; private set; }
    public long? OriginalApprovedRevision { get; private set; }
    public long? CurrentApprovedRevision { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid UpdatedBy { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static bool TryReference(string? value, out CatalogueText reference) =>
        CatalogueText.TryCreate(value, ReferenceLength, out reference) && !reference.Display.Any(char.IsControl);

    public static bool TryTitle(string? value, out string title)
    {
        title = value?.Trim() ?? "";
        return title.Length > 0 && !title.Any(char.IsControl) && CatalogueText.ValidText(title, TitleLength);
    }

    public void ReviseDraft(Guid actorId, DateTimeOffset now)
    {
        if (Status != JobStatus.Draft)
            throw new InvalidOperationException("Only a draft job can use draft requirement editing.");

        Version = checked(Version + 1);
        CurrentRequirementRevision = checked(CurrentRequirementRevision + 1);
        UpdatedBy = actorId;
        UpdatedAt = now;
    }

    public void Activate(Guid actorId, DateTimeOffset now)
    {
        if (Status != JobStatus.Draft || OriginalApprovedRevision is not null || CurrentApprovedRevision is not null)
            throw new InvalidOperationException("Only an unapproved draft job can be activated.");

        Version = checked(Version + 1);
        CurrentRequirementRevision = checked(CurrentRequirementRevision + 1);
        OriginalApprovedRevision = CurrentRequirementRevision;
        CurrentApprovedRevision = CurrentRequirementRevision;
        Status = JobStatus.Active;
        UpdatedBy = actorId;
        UpdatedAt = now;
    }

    public bool CanCloseAs(JobStatus outcome) =>
        (Status == JobStatus.Active && outcome is JobStatus.Completed or JobStatus.Cancelled)
        || (Status == JobStatus.Draft && outcome == JobStatus.Cancelled);

    public void Close(JobStatus outcome, Guid actorId, DateTimeOffset now)
    {
        if (!CanCloseAs(outcome))
            throw new InvalidOperationException("The requested job lifecycle transition is unavailable.");

        Version = checked(Version + 1);
        Status = outcome;
        UpdatedBy = actorId;
        UpdatedAt = now;
    }
}
