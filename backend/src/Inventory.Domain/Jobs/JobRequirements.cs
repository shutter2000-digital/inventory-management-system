using Inventory.Domain.Catalogue;

namespace Inventory.Domain.Jobs;

public sealed class JobRequirement
{
    private JobRequirement() { }

    public JobRequirement(Guid id, Guid jobId, Guid materialId, Guid baseUnitId, short quantityPrecision)
    {
        Id = id;
        JobId = jobId;
        MaterialId = materialId;
        BaseUnitId = baseUnitId;
        QuantityPrecision = quantityPrecision;
    }

    public Guid Id { get; private set; }
    public Guid JobId { get; private set; }
    public Guid MaterialId { get; private set; }
    public Guid BaseUnitId { get; private set; }
    public short QuantityPrecision { get; private set; }

    public static bool IsPositiveQuantity(decimal quantity) => quantity is > 0 and <= QuantityLimits.Maximum;

    // Future approved revisions must satisfy the stock commitments read under the job lock.
    public static bool CoversCommitments(decimal proposed, decimal effectiveNetIssued, decimal outstandingReservation) =>
        effectiveNetIssued >= 0 && outstandingReservation >= 0 && proposed >= effectiveNetIssued &&
        proposed - effectiveNetIssued >= outstandingReservation;
}

public sealed class JobRequirementRevision
{
    private JobRequirementRevision() { }

    public JobRequirementRevision(Job job, Guid receiptId, string? reason, int lineCount)
    {
        JobId = job.Id;
        Revision = job.CurrentRequirementRevision;
        OperationReceiptId = receiptId;
        CreatedBy = job.UpdatedBy;
        CreatedAt = job.UpdatedAt;
        Reason = reason;
        LineCount = lineCount;
    }

    public static JobRequirementRevision Approved(Job job, Guid receiptId, string reason, int lineCount,
        string? signOffReference = null)
    {
        if (job.Status != JobStatus.Active || job.CurrentApprovedRevision != job.CurrentRequirementRevision)
            throw new InvalidOperationException("An approved snapshot requires an active job pointing to that revision.");
        if (string.IsNullOrWhiteSpace(reason) || lineCount is <= 0 or > Job.MaximumRequirements)
            throw new InvalidOperationException("An approved snapshot requires a reason and between 1 and 100 lines.");

        string? normalizedSignOff = null;
        if (signOffReference is not null)
        {
            if (!CatalogueText.TryCreate(signOffReference, Reservation.SignOffReferenceLength, out var parsed)
                || parsed.Display.Any(char.IsControl))
            {
                throw new ArgumentException("Optional sign-off reference must be a nonblank single-line string of at most 128 characters.",
                    nameof(signOffReference));
            }
            normalizedSignOff = parsed.Display;
        }

        return new JobRequirementRevision(job, receiptId, reason.Trim(), lineCount)
        {
            ApprovedBy = job.UpdatedBy,
            ApprovedAt = job.UpdatedAt,
            SignOffReference = normalizedSignOff
        };
    }

    public Guid JobId { get; private set; }
    public long Revision { get; private set; }
    public Guid OperationReceiptId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string? Reason { get; private set; }
    public int LineCount { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public string? SignOffReference { get; private set; }
}

public sealed class JobRequirementRevisionLine
{
    private JobRequirementRevisionLine() { }

    public JobRequirementRevisionLine(JobRequirementRevision snapshot, Guid requirementId, decimal quantity, long version)
    {
        JobId = snapshot.JobId;
        Revision = snapshot.Revision;
        RequirementId = requirementId;
        RequiredQuantity = quantity;
        RequirementVersion = version;
    }

    public Guid JobId { get; private set; }
    public long Revision { get; private set; }
    public Guid RequirementId { get; private set; }
    public decimal RequiredQuantity { get; private set; }
    public long RequirementVersion { get; private set; }
}
