namespace Inventory.Domain.Opening;

public enum OpeningStatus
{
    Draft,
    Pending,
    Posted,
    Rejected
}

public sealed class OpeningBatch
{
    public const int ReferenceLength = 128;
    public const int MaximumLines = 100;

    private OpeningBatch() { }

    public OpeningBatch(Guid id, DateOnly baselineDate, string sourceReference, Guid preparer, DateTimeOffset preparedAt)
    {
        Id = id;
        BaselineDate = baselineDate;
        SourceReference = sourceReference;
        PreparedBy = preparer;
        PreparedAt = preparedAt;
    }

    public Guid Id { get; private set; }
    public DateOnly BaselineDate { get; private set; }
    public string SourceReference { get; private set; } = string.Empty;
    public string? SourceHash { get; private set; }
    public OpeningStatus Status { get; private set; }
    public Guid PreparedBy { get; private set; }
    public DateTimeOffset PreparedAt { get; private set; }
    public Guid? SubmittedBy { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? DecisionReason { get; private set; }
    public string? SignOffReference { get; private set; }
    public Guid? DecisionOperationId { get; private set; }
    public long Version { get; private set; }

    public void ReplaceDraft(Guid actor, DateOnly baselineDate, string sourceReference)
    {
        RequirePreparer(actor);
        Advance();
        BaselineDate = baselineDate;
        SourceReference = sourceReference;
    }

    public void Submit(Guid actor, DateTimeOffset at)
    {
        RequirePreparer(actor);
        Advance();
        Status = OpeningStatus.Pending;
        SubmittedBy = actor;
        SubmittedAt = at;
    }

    public void Decide(Guid actor, DateTimeOffset at, Guid receiptId, string reason, string? signOffReference)
    {
        if (Status != OpeningStatus.Pending || actor == Guid.Empty || actor == PreparedBy || receiptId == Guid.Empty
            || string.IsNullOrWhiteSpace(reason) || (signOffReference is not null && string.IsNullOrWhiteSpace(signOffReference)))
        {
            throw new InvalidOperationException("An opening decision requires a pending batch and independent evidence.");
        }

        Advance();
        Status = signOffReference is null ? OpeningStatus.Rejected : OpeningStatus.Posted;
        DecidedBy = actor;
        DecidedAt = at;
        DecisionOperationId = receiptId;
        DecisionReason = reason;
        SignOffReference = signOffReference;
    }

    private void RequirePreparer(Guid actor)
    {
        if (Status != OpeningStatus.Draft || actor != PreparedBy)
        {
            throw new InvalidOperationException("Only the preparer can change the draft.");
        }
    }

    private void Advance() => Version = checked(Version + 1);
}

public sealed record OpeningLine(Guid Id, Guid BatchId, int LineNumber, Guid MaterialId, Guid BaseUnitId,
    decimal Quantity, string? SourceRowReference);
