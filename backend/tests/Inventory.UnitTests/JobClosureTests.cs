using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Domain.Stock;
using Xunit;

namespace Inventory.UnitTests;

public sealed class JobClosureTests
{
    [Theory]
    [InlineData(6, 5, 3, 2, 5, MaterialCoverage.PartiallyCovered)]
    [InlineData(6, 5, 5, 0, 5, MaterialCoverage.Covered)]
    [InlineData(0, 0, 0, 10, 10, MaterialCoverage.Unallocated)]
    [InlineData(11, 10, 0, 0, 0, MaterialCoverage.Covered)]
    public void SeparatesCoverageAndRemainingIssueDemand(int gross, int net, int reserved, int unallocated,
        int remainingIssueDemand, MaterialCoverage coverage)
    {
        var value = new JobMaterialCommitment(10, gross, net, reserved);
        Assert.Equal(gross - net, value.ReusableReturned);
        Assert.Equal(unallocated, value.UnallocatedDemand);
        Assert.Equal(remainingIssueDemand, value.RemainingIssueDemand);
        Assert.Equal(coverage, value.Coverage);
        Assert.Equal(net == 10 && reserved == 0, value.AllowsOrdinaryCompletion);
        Assert.Equal(net == 0, value.AllowsOrdinaryCancellation);
    }

    [Fact]
    public void UsesExactArithmeticAndFreeStockOnlyForTheCoverableShortage()
    {
        var value = new JobMaterialCommitment(4.000001m, 3.550001m, 3.000001m, 0.800001m);
        Assert.Equal(0.55m, value.ReusableReturned);
        Assert.Equal(0.199999m, value.UnallocatedDemand);
        Assert.Equal(1m, value.RemainingIssueDemand);
        Assert.Equal(0.15m, value.CoverableShortage(0.15m));
        Assert.Equal(0.199999m, value.CoverableShortage(99m));
    }

    [Theory]
    [InlineData(true, JobStatus.Completed)]
    [InlineData(true, JobStatus.Cancelled)]
    [InlineData(false, JobStatus.Cancelled)]
    public void ClosureAdvancesTheJobAndPreservesRevisionPointers(bool activate, JobStatus outcome)
    {
        Assert.True(CatalogueText.TryCreate("SYN-JOB", Job.ReferenceLength, out var reference));
        var actor = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var job = new Job(Guid.NewGuid(), reference, "Synthetic job", actor, now);
        Assert.False(job.CanCloseAs(JobStatus.Completed));
        if (activate) job.Activate(actor, now);
        var version = job.Version;
        var revision = job.CurrentRequirementRevision;
        var approved = job.CurrentApprovedRevision;

        job.Close(outcome, actor, now.AddSeconds(1));
        Assert.Equal(outcome, job.Status);
        Assert.Equal(version + 1, job.Version);
        Assert.Equal(revision, job.CurrentRequirementRevision);
        Assert.Equal(approved, job.OriginalApprovedRevision);
        Assert.Equal(approved, job.CurrentApprovedRevision);
        Assert.Throws<InvalidOperationException>(() => job.Close(JobStatus.Completed, actor, now));
        Assert.Throws<InvalidOperationException>(() => job.Close(JobStatus.Cancelled, actor, now));
        Assert.Throws<InvalidOperationException>(() => job.Activate(actor, now));
        Assert.Throws<InvalidOperationException>(() => job.ReviseDraft(actor, now));
    }

    [Fact]
    public void ReservationOnlyReleaseKeepsOnHandAndAdvancesTheProjectionOnce()
    {
        var position = new StockState(10m, 3.50m, 6, 11, true);
        var effects = new[] { new StockEffect(0m, -2.25m), new StockEffect(0m, -1.25m) };
        Assert.Equal(StockFailure.None, position.Plan(effects, 2, out var transition));
        Assert.Equal(new StockState(10m, 0m, 6, 12, true), transition!.After);
    }

    [Fact]
    public void ClosureFingerprintIncludesActionJobRevisionsAndSupervisorEvidence()
    {
        var job = Guid.NewGuid();
        var evidence = new JobHandoverConfirmation(true, true, true, "Supervisor confirmed handover", null);
        var input = new CloseJobInput(1, 2, new string('a', 64), "Synthetic closure", evidence);
        var fingerprint = OperationFingerprint.Compute(JobClosureCommands.Complete, job, input);
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(JobClosureCommands.Cancel, job, input));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(JobClosureCommands.Complete, Guid.NewGuid(), input));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(JobClosureCommands.Complete, job, input with { ExpectedJobVersion = 2 }));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(JobClosureCommands.Complete, job, input with { ExpectedApprovedRevision = 3 }));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(JobClosureCommands.Complete, job, input with { Reason = "Other reason" }));
        Assert.NotEqual(fingerprint, OperationFingerprint.Compute(JobClosureCommands.Complete, job,
            input with { Confirmation = evidence with { SupervisorConfirmation = "Other confirmation" } }));
    }
}
