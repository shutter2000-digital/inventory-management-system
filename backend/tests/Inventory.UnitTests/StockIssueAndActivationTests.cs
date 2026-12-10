using Inventory.Application.Jobs;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Domain.Stock;
using Xunit;

namespace Inventory.UnitTests;

public sealed class StockIssueAndActivationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 6);

    [Fact]
    public void StockPositionApplyIssueHandlesReservedUnreservedAndMixedTransitionsOnce()
    {
        var material = Guid.NewGuid();
        var position = new StockPosition(material, Now);
        Assert.Equal(StockFailure.None, position.State.PlanOpening(10m, 0, out var opening));
        position.ApplyOpening(opening!, Now);
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(0m, 3m)], 0, out var reserve));
        position.ApplyReservation(reserve!, Now.AddMinutes(1));
        Assert.Equal(new StockState(10m, 3m, 1, 2, true), position.State);

        // Reserved issue of 2: H=8, R=1, A=7; both physicalVersion and version increment once.
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(-2m, -2m)], 0, out var reservedIssue));
        position.ApplyIssue(reservedIssue!, Now.AddMinutes(2));
        Assert.Equal(new StockState(8m, 1m, 2, 3, true), position.State);
        Assert.Equal(7m, position.Available);

        // Unreserved issue of 2: H=6, R=1, A=5; both versions increment once.
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(-2m, 0m)], 0, out var unreservedIssue));
        position.ApplyIssue(unreservedIssue!, Now.AddMinutes(3));
        Assert.Equal(new StockState(6m, 1m, 3, 4, true), position.State);
        Assert.Equal(5m, position.Available);

        // Mixed issue (1 reserved + 2 unreserved) in one posting: H=3, R=0, A=3; single increment each!
        Assert.Equal(StockFailure.None, position.State.Plan(
            [new StockEffect(-1m, -1m), new StockEffect(-2m, 0m)], 0, out var mixedIssue));
        position.ApplyIssue(mixedIssue!, Now.AddMinutes(4));
        Assert.Equal(new StockState(3m, 0m, 4, 5, true), position.State);
        Assert.Equal(3m, position.Available);

        // ApplyIssue rejects positive on-hand or reservation-only or reservation-increasing transitions.
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(1m, 0m)], 0, out var receipt));
        Assert.Throws<InvalidOperationException>(() => position.ApplyIssue(receipt!, Now.AddMinutes(5)));
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(0m, 1m)], 0, out var resOnly));
        Assert.Throws<InvalidOperationException>(() => position.ApplyIssue(resOnly!, Now.AddMinutes(5)));
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(-1m, 1m)], 0, out var resIncrease));
        Assert.Throws<InvalidOperationException>(() => position.ApplyIssue(resIncrease!, Now.AddMinutes(5)));
    }

    [Fact]
    public void ReservationConsumeAndReconcilesTrackAllocatedReleasedAndConsumedHistory()
    {
        var actor = Guid.NewGuid();
        var reservation = new Reservation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 10.00m, 2, actor, Now);

        Assert.False(reservation.CanConsume(0m, 2));
        Assert.False(reservation.CanConsume(-1.00m, 2));
        Assert.False(reservation.CanConsume(1.255m, 2));
        Assert.False(reservation.CanConsume(10.01m, 2));
        Assert.True(reservation.CanConsume(4.25m, 2));

        reservation.Consume(4.25m, 2);
        Assert.Equal(5.75m, reservation.RemainingQuantity);
        Assert.Equal(4.25m, reservation.SettledQuantity);
        Assert.Equal(1, reservation.Version);
        Assert.True(reservation.IsOutstanding);

        reservation.Release(1.75m, 2);
        Assert.Equal(4.00m, reservation.RemainingQuantity);
        Assert.Equal(6.00m, reservation.SettledQuantity);
        Assert.Equal(2, reservation.Version);

        Assert.Throws<InvalidOperationException>(() => reservation.Consume(4.01m, 2));
        reservation.Consume(4.00m, 2);
        Assert.Equal(0m, reservation.RemainingQuantity);
        Assert.Equal(10.00m, reservation.SettledQuantity);
        Assert.Equal(3, reservation.Version);
        Assert.False(reservation.IsOutstanding);

        Assert.True(Reservation.Reconciles(10.00m, 0m,
        [
            (ReservationEventKind.Allocated, 10.00m),
            (ReservationEventKind.Consumed, 4.25m),
            (ReservationEventKind.Released, 1.75m),
            (ReservationEventKind.Consumed, 4.00m)
        ]));
        Assert.False(Reservation.Reconciles(10.00m, 1.00m,
        [
            (ReservationEventKind.Allocated, 10.00m),
            (ReservationEventKind.Consumed, 4.25m),
            (ReservationEventKind.Released, 1.75m),
            (ReservationEventKind.Consumed, 4.00m)
        ]));
    }

    [Fact]
    public void ReservationEventConsumedRequiresMovementIdWhileAllocatedAndReleasedForbidIt()
    {
        var actor = Guid.NewGuid();
        var reservation = new Reservation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 5m, 0, actor, Now);
        var movementId = Guid.NewGuid();

        var consumed = ReservationEvent.Consumed(Guid.NewGuid(), reservation, Guid.NewGuid(), 1, movementId, 2m, 0, 2, actor, Now, Today);
        Assert.Equal(ReservationEventKind.Consumed, consumed.Kind);
        Assert.Equal(movementId, consumed.IssueMovementId);
        Assert.Null(consumed.Reason);

        Assert.Throws<ArgumentException>(() => ReservationEvent.Consumed(Guid.NewGuid(), reservation, Guid.NewGuid(), 1,
            Guid.Empty, 2m, 0, 2, actor, Now, Today));
        Assert.Throws<ArgumentException>(() => ReservationEvent.Create(Guid.NewGuid(), reservation, Guid.NewGuid(), 1,
            ReservationEventKind.Consumed, 2m, 0, 2, actor, Now, Today, null, issueMovementId: null));
        Assert.Throws<ArgumentException>(() => ReservationEvent.Create(Guid.NewGuid(), reservation, Guid.NewGuid(), 1,
            ReservationEventKind.Allocated, 5m, 0, 2, actor, Now, Today, null, issueMovementId: movementId));
        Assert.Throws<ArgumentException>(() => ReservationEvent.Create(Guid.NewGuid(), reservation, Guid.NewGuid(), 1,
            ReservationEventKind.Released, 1m, 0, 2, actor, Now, Today, "Priority", issueMovementId: movementId));
    }

    [Fact]
    public void IssueSourceModesConvertExactApiAndDatabaseValues()
    {
        Assert.True(IssueSourceModes.TryParseApiValue("reserved", out var res) && res == IssueSourceMode.Reserved);
        Assert.True(IssueSourceModes.TryParseApiValue("unreservedJob", out var uj) && uj == IssueSourceMode.UnreservedJob);
        Assert.True(IssueSourceModes.TryParseApiValue("unreservedNonJob", out var nj) && nj == IssueSourceMode.UnreservedNonJob);
        Assert.False(IssueSourceModes.TryParseApiValue("non_job", out _));
        Assert.False(IssueSourceModes.TryParseApiValue("Reserved", out _));

        Assert.Equal("reserved", IssueSourceModes.ToDatabaseValue(IssueSourceMode.Reserved));
        Assert.Equal("unreserved_job", IssueSourceModes.ToDatabaseValue(IssueSourceMode.UnreservedJob));
        Assert.Equal("non_job", IssueSourceModes.ToDatabaseValue(IssueSourceMode.UnreservedNonJob));
        Assert.Equal("reserved", IssueSourceModes.ToApiValue(IssueSourceMode.Reserved));
        Assert.Equal("unreservedJob", IssueSourceModes.ToApiValue(IssueSourceMode.UnreservedJob));
        Assert.Equal("unreservedNonJob", IssueSourceModes.ToApiValue(IssueSourceMode.UnreservedNonJob));
    }

    [Fact]
    public void ApprovedRevisionAcceptsOptionalSignOffReferenceAndRejectsMalformedValues()
    {
        Assert.True(Job.TryReference("JOB-ACT-001", out var reference));
        var actor = Guid.NewGuid();
        var job = new Job(Guid.NewGuid(), reference, "Synthetic roller shutter", actor, Now);
        job.Activate(actor, Now.AddMinutes(1));

        var withoutRef = JobRequirementRevision.Approved(job, Guid.NewGuid(), "Digital sign-off", 1);
        Assert.Null(withoutRef.SignOffReference);

        var withRef = JobRequirementRevision.Approved(job, Guid.NewGuid(), "Digital sign-off", 1, "  FM-REF-42  ");
        Assert.Equal("FM-REF-42", withRef.SignOffReference);

        Assert.Throws<ArgumentException>(() => JobRequirementRevision.Approved(job, Guid.NewGuid(), "Ok", 1, "   "));
        Assert.Throws<ArgumentException>(() => JobRequirementRevision.Approved(job, Guid.NewGuid(), "Ok", 1, "LINE1\nLINE2"));
        Assert.Throws<ArgumentException>(() => JobRequirementRevision.Approved(job, Guid.NewGuid(), "Ok", 1, new string('A', 129)));
    }

    [Fact]
    public void IssueAndActivationFingerprintsPreserveOrderPrecisionDatesAndOptionalSignOffReference()
    {
        var jobId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        var matA = Guid.NewGuid();
        var matB = Guid.NewGuid();

        var line1 = new StockIssueLineInput(IssueSourceMode.UnreservedNonJob, matA, 2.50m, Purpose: "Workshop tool jig");
        var line2 = new StockIssueLineInput(IssueSourceMode.UnreservedNonJob, matB, 1.00m, Purpose: "Press maintenance");
        var issueA = new StockIssueInput(null, "ISS-1", null, [line1, line2]);
        var issueSame = new StockIssueInput(null, "ISS-1", null, [line1 with { Quantity = 2.5m }, line2 with { Quantity = 1m }]);
        var issueSwapped = new StockIssueInput(null, "ISS-1", null, [line2, line1]);
        var issueDated = new StockIssueInput(Today, "ISS-1", null, [line1, line2]);

        var hIssue = OperationFingerprint.Compute(IssueCommands.Post, null, issueA);
        Assert.Equal(hIssue, OperationFingerprint.Compute(IssueCommands.Post, null, issueSame));
        Assert.NotEqual(hIssue, OperationFingerprint.Compute(IssueCommands.Post, null, issueSwapped));
        Assert.NotEqual(hIssue, OperationFingerprint.Compute(IssueCommands.Post, null, issueDated));

        var alloc = new ActivationAllocationLineInput(reqId, matA, 10.00m, 6.00m, 1);
        var actOmitted = new ActivateJobInput(0, 1, "FM approval", [alloc]);
        var actNull = new ActivateJobInput(0, 1, "FM approval", [alloc], null);
        var actRef = new ActivateJobInput(0, 1, "FM approval", [alloc], "REF-1");
        var actRefOther = new ActivateJobInput(0, 1, "FM approval", [alloc], "REF-2");

        var hAct = OperationFingerprint.Compute(JobActivationCommands.ActionName, jobId, actOmitted);
        Assert.Equal(hAct, OperationFingerprint.Compute(JobActivationCommands.ActionName, jobId, actNull));
        Assert.NotEqual(hAct, OperationFingerprint.Compute(JobActivationCommands.ActionName, jobId, actRef));
        Assert.NotEqual(OperationFingerprint.Compute(JobActivationCommands.ActionName, jobId, actRef),
            OperationFingerprint.Compute(JobActivationCommands.ActionName, jobId, actRefOther));
    }
}
