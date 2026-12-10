using Inventory.Application.Jobs;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Xunit;

namespace Inventory.UnitTests;

public sealed class JobFoundationTests
{
    [Fact]
    public void ExternalReferencePreservesDisplayButSharesTheCatalogueNormalizationPolicy()
    {
        Assert.True(Job.TryReference("  JOB-DEMO-e\u0301  ", out var first));
        Assert.True(Job.TryReference("job-demo-É", out var second));
        Assert.Equal("JOB-DEMO-é", first.Display);
        Assert.Equal(first.Key, second.Key);
        Assert.False(Job.TryReference(" ", out _));
        Assert.False(Job.TryReference("a\nb", out _));
        Assert.False(Job.TryReference(new string('r', Job.ReferenceLength + 1), out _));
    }

    [Fact]
    public void DraftRevisionKeepsTheJobIdentityAndDoesNotCreateAnApproval()
    {
        var founder = Guid.NewGuid();
        var editor = Guid.NewGuid();
        Assert.True(Job.TryTitle("  Synthetic fabrication  ", out var title));
        Assert.False(Job.TryTitle(" \t ", out _));
        Assert.False(Job.TryTitle("Line\rBreak", out _));
        Assert.False(Job.TryTitle(new string('a', Job.TitleLength + 1), out _));
        Assert.True(Job.TryReference("JOB-DEMO-001", out var reference));
        var now = DateTimeOffset.UnixEpoch;
        var job = new Job(Guid.NewGuid(), reference, title, founder, now);
        var initial = new JobRequirementRevision(job, Guid.NewGuid(), null, 1);
        var requirement = new JobRequirement(Guid.NewGuid(), job.Id, Guid.NewGuid(), Guid.NewGuid(), 2);
        var initialLine = new JobRequirementRevisionLine(initial, requirement.Id, 1.25m, 1);

        job.ReviseDraft(editor, now.AddMinutes(1));
        var revision = new JobRequirementRevision(job, Guid.NewGuid(), "Synthetic estimate revision", 1);
        var revisedLine = new JobRequirementRevisionLine(revision, requirement.Id, 2.75m, 2);

        Assert.Equal("Synthetic fabrication", job.Title);
        Assert.Equal(JobStatus.Draft, job.Status);
        Assert.Equal(founder, job.CreatedBy);
        Assert.Equal(editor, job.UpdatedBy);
        Assert.Equal(1, job.Version);
        Assert.Equal(2, job.CurrentRequirementRevision);
        Assert.Null(job.OriginalApprovedRevision);
        Assert.Null(job.CurrentApprovedRevision);
        Assert.Null(revision.ApprovedBy);
        Assert.Null(revision.ApprovedAt);
        Assert.Equal(initialLine.RequirementId, revisedLine.RequirementId);
        Assert.Equal(1.25m, initialLine.RequiredQuantity);
        Assert.Equal(2.75m, revisedLine.RequiredQuantity);
        Assert.Equal(1, initial.Revision);
        Assert.Equal(2, revision.Revision);
    }

    [Fact]
    public void QuantityAndFutureCommitmentArithmeticUseExactDecimals()
    {
        Assert.False(JobRequirement.IsPositiveQuantity(0));
        Assert.False(JobRequirement.IsPositiveQuantity(-1));
        Assert.True(JobRequirement.IsPositiveQuantity(QuantityLimits.Maximum));
        Assert.False(JobRequirement.IsPositiveQuantity(1_000_000_000_000m));
        Assert.False(QuantityLimits.FitsPrecision(1.00m, 0));
        Assert.True(QuantityLimits.FitsPrecision(1.25m, 2));
        Assert.False(QuantityLimits.FitsPrecision(1.250m, 2));
        Assert.True(JobRequirement.CoversCommitments(2.750m, 1.625m, 1.125m));
        Assert.False(JobRequirement.CoversCommitments(2.749m, 1.625m, 1.125m));
        Assert.False(JobRequirement.CoversCommitments(2, -1, 1));
    }

    [Fact]
    public void FingerprintsBindJobActionTargetMaterialAndRevisions()
    {
        var job = Guid.NewGuid();
        var material = Guid.NewGuid();
        var input = new SetJobRequirementInput(2.50m, 0, 1, "Reviewed synthetic quantity");
        var canonical = OperationFingerprint.Compute(JobCommands.SetRequirement, job, new { materialId = material, input });
        string Fingerprint(SetJobRequirementInput change) =>
            OperationFingerprint.Compute(JobCommands.SetRequirement, job, new { materialId = material, input = change });
        Assert.Equal(canonical, Fingerprint(input with { RequiredQuantity = 2.5m }));
        Assert.NotEqual(canonical, Fingerprint(input with { ExpectedRequirementVersion = null }));
        Assert.NotEqual(canonical, Fingerprint(input with { Reason = "Different reason" }));
        Assert.NotEqual(canonical, OperationFingerprint.Compute(JobCommands.SetRequirement, Guid.NewGuid(), new { materialId = material, input }));
        Assert.NotEqual(canonical, OperationFingerprint.Compute(JobCommands.Create, job, new { materialId = material, input }));
    }

    [Fact]
    public void MultiJobPlansAreSortedDeduplicatedAndCompareTheCompleteMaterialSet()
    {
        var a = Guid.Parse("00000000-0000-4000-8000-000000000001");
        var b = Guid.Parse("80000000-0000-4000-8000-000000000001");
        var material = Guid.NewGuid();
        var plan = new StockLockPlan([material, material], [b, a, b]);
        Assert.Equal(new[] { a, b }, plan.JobIds);
        Assert.Equal(material, Assert.Single(plan.MaterialIds));
        Assert.True(plan.Matches(new StockLockPlan([material], [a, b])));
        Assert.False(plan.Matches(new StockLockPlan([material, Guid.NewGuid()], [a, b])));
    }
}
