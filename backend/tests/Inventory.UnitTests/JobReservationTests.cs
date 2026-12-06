using Inventory.Application.Authorization;
using Inventory.Application.Jobs;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;
using Inventory.Domain.Stock;
using Xunit;

namespace Inventory.UnitTests;

public sealed class JobReservationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 6);

    [Fact]
    public void ReservationEnforcesExactQuantityPrecisionAndReleaseHistory()
    {
        var req = Guid.NewGuid();
        var job = Guid.NewGuid();
        var material = Guid.NewGuid();
        var actor = Guid.NewGuid();

        Assert.Throws<ArgumentOutOfRangeException>(() => new Reservation(Guid.NewGuid(), req, job, material, 0m, 2, actor, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Reservation(Guid.NewGuid(), req, job, material, -1m, 2, actor, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Reservation(Guid.NewGuid(), req, job, material, 1.250m, 2, actor, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Reservation(Guid.NewGuid(), req, job, material, 1.0m, 0, actor, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Reservation(Guid.NewGuid(), req, job, material, 1_000_000_000_000m, 6, actor, Now));
        Assert.Throws<ArgumentException>(() => new Reservation(Guid.Empty, req, job, material, 1m, 0, actor, Now));

        var reservation = new Reservation(Guid.NewGuid(), req, job, material, 3.50m, 2, actor, Now);
        Assert.Equal(3.50m, reservation.AllocatedQuantity);
        Assert.Equal(3.50m, reservation.RemainingQuantity);
        Assert.Equal(0m, reservation.SettledQuantity);
        Assert.Equal(0, reservation.Version);
        Assert.True(reservation.IsOutstanding);

        Assert.False(reservation.CanRelease(0m, 2));
        Assert.False(reservation.CanRelease(-0.50m, 2));
        Assert.False(reservation.CanRelease(1.255m, 2));
        Assert.False(reservation.CanRelease(3.51m, 2));
        Assert.True(reservation.CanRelease(1.25m, 2));

        reservation.Release(1.25m, 2);
        Assert.Equal(2.25m, reservation.RemainingQuantity);
        Assert.Equal(1.25m, reservation.SettledQuantity);
        Assert.Equal(1, reservation.Version);
        Assert.True(reservation.IsOutstanding);

        Assert.Throws<InvalidOperationException>(() => reservation.Release(2.26m, 2));
        reservation.Release(2.25m, 2);
        Assert.Equal(0m, reservation.RemainingQuantity);
        Assert.Equal(3.50m, reservation.SettledQuantity);
        Assert.Equal(2, reservation.Version);
        Assert.False(reservation.IsOutstanding);
        Assert.False(reservation.CanRelease(0.01m, 2));

        Assert.True(Reservation.Reconciles(3.50m, 0m,
        [
            (ReservationEventKind.Allocated, 3.50m),
            (ReservationEventKind.Released, 1.25m),
            (ReservationEventKind.Released, 2.25m)
        ]));
        Assert.False(Reservation.Reconciles(3.50m, 1.00m,
        [
            (ReservationEventKind.Allocated, 3.50m),
            (ReservationEventKind.Released, 1.25m)
        ]));
        Assert.False(Reservation.Reconciles(3.50m, 3.50m,
        [
            (ReservationEventKind.Allocated, 3.50m),
            (ReservationEventKind.Allocated, 3.50m)
        ]));
    }

    [Fact]
    public void PartialAllocationAndDemandCapacityRespectBothRequirementAndAvailability()
    {
        Assert.Equal(90.00m, Reservation.ProposedInitialAllocation(150.00m, 90.00m));
        Assert.Equal(60.00m, 150.00m - Reservation.ProposedInitialAllocation(150.00m, 90.00m));
        Assert.Equal(150.00m, Reservation.ProposedInitialAllocation(150.00m, 250.00m));
        Assert.Equal(0m, Reservation.ProposedInitialAllocation(150.00m, 0m));
        Assert.Equal(0m, Reservation.ProposedInitialAllocation(150.00m, -5m));

        Assert.Equal(60.00m, Reservation.UnallocatedDemand(150.00m, 0m, 90.00m));
        Assert.Equal(25.50m, Reservation.UnallocatedDemand(100.00m, 40.25m, 34.25m));
        Assert.Equal(0m, Reservation.UnallocatedDemand(10m, 6m, 5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => Reservation.UnallocatedDemand(-1m, 0m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => Reservation.UnallocatedDemand(10m, -1m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => Reservation.UnallocatedDemand(10m, 0m, -1m));

        Assert.True(Reservation.CanAllocate(3m, 5m, 10m, 0));
        Assert.False(Reservation.CanAllocate(0m, 5m, 10m, 0));
        Assert.False(Reservation.CanAllocate(-1m, 5m, 10m, 0));
        Assert.False(Reservation.CanAllocate(6m, 5m, 10m, 0));
        Assert.False(Reservation.CanAllocate(5m, 5m, 4m, 0));
        Assert.False(Reservation.CanAllocate(1.5m, 5m, 10m, 0));
        Assert.True(Reservation.CanAllocate(1.50m, 5.00m, 10.00m, 2));
    }

    [Fact]
    public void ReservationOnlyTransitionsAdvanceProjectionVersionWithoutPhysicalMovement()
    {
        var material = Guid.NewGuid();
        var position = new StockPosition(material, Now);
        Assert.Equal(StockFailure.None, position.State.PlanOpening(10m, 0, out var opening));
        position.ApplyOpening(opening!, Now);
        Assert.Equal(new StockState(10m, 0m, 1, 1, true), position.State);

        // H=10, R=0, A=10 -> reserve 3 -> H=10, R=3, A=7, physicalVersion stays 1, version becomes 2.
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(0m, 3m)], 0, out var allocate));
        position.ApplyReservation(allocate!, Now.AddMinutes(1));
        Assert.Equal(new StockState(10m, 3m, 1, 2, true), position.State);
        Assert.Equal(7m, position.Available);

        // Net-zero cross-job reallocation (-2 then +2) keeps H=10, R=3, A=7, physicalVersion=1, version=3.
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(0m, -2m), new StockEffect(0m, 2m)], 0, out var reallocate));
        position.ApplyReservation(reallocate!, Now.AddMinutes(2));
        Assert.Equal(new StockState(10m, 3m, 1, 3, true), position.State);

        // Release 1 -> H=10, R=2, A=8, physicalVersion=1, version=4.
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(0m, -1m)], 0, out var release));
        position.ApplyReservation(release!, Now.AddMinutes(3));
        Assert.Equal(new StockState(10m, 2m, 1, 4, true), position.State);
        Assert.Equal(8m, position.Available);

        // Physical transitions cannot be applied via ApplyReservation.
        Assert.Equal(StockFailure.None, position.State.Plan([new StockEffect(1m, 0m)], 0, out var physical));
        Assert.Throws<InvalidOperationException>(() => position.ApplyReservation(physical!, Now.AddMinutes(4)));
    }

    [Fact]
    public void UnsupportedCompensationEventKindsFailClosed()
    {
        Assert.True(ReservationEventKinds.IsSupported(ReservationEventKind.Allocated));
        Assert.True(ReservationEventKinds.IsSupported(ReservationEventKind.Released));
        Assert.True(ReservationEventKinds.IsSupported(ReservationEventKind.Consumed));
        var actor = Guid.NewGuid();
        var reservation = new Reservation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 5m, 0, actor, Now);

        foreach (var unsupported in new[]
        {
            ReservationEventKind.CompensatingRestore,
            ReservationEventKind.CompensatingRelease
        })
        {
            Assert.False(ReservationEventKinds.IsSupported(unsupported));
            Assert.Throws<NotSupportedException>(() => ReservationEvent.Create(Guid.NewGuid(), reservation,
                Guid.NewGuid(), 1, unsupported, 1m, 0, 2, actor, Now, Today, "Unsupported"));
            Assert.Throws<NotSupportedException>(() => Reservation.Reconciles(5m, 4m,
                [(ReservationEventKind.Allocated, 5m), (unsupported, 1m)]));
        }

        Assert.Throws<ArgumentException>(() => ReservationEvent.Released(Guid.NewGuid(), reservation,
            Guid.NewGuid(), 2, 1m, 0, 3, actor, Now, Today, "   "));
        Assert.Throws<InvalidOperationException>(() => ReservationEvent.Create(Guid.NewGuid(), reservation,
            Guid.NewGuid(), 1, ReservationEventKind.Allocated, 4m, 0, 2, actor, Now, Today, null));
    }

    [Fact]
    public void JobActivateSetsOriginalApprovedPointerOnceAndRejectsRepeatActivation()
    {
        Assert.True(Job.TryReference("JOB-RES-001", out var reference));
        var actor = Guid.NewGuid();
        var job = new Job(Guid.NewGuid(), reference, "Synthetic shutter order", actor, Now);
        Assert.Throws<InvalidOperationException>(() => JobRequirementRevision.Approved(job, Guid.NewGuid(), "Sign-off", 1));

        job.Activate(actor, Now.AddMinutes(5));
        Assert.Equal(JobStatus.Active, job.Status);
        Assert.Equal(1, job.Version);
        Assert.Equal(2, job.CurrentRequirementRevision);
        Assert.Equal(2, job.OriginalApprovedRevision);
        Assert.Equal(2, job.CurrentApprovedRevision);

        var approved = JobRequirementRevision.Approved(job, Guid.NewGuid(), "  Factory Manager sign-off  ", 1);
        Assert.Equal(actor, approved.ApprovedBy);
        Assert.Equal(Now.AddMinutes(5), approved.ApprovedAt);
        Assert.Equal("Factory Manager sign-off", approved.Reason);

        Assert.Throws<InvalidOperationException>(() => JobRequirementRevision.Approved(job, Guid.NewGuid(), " ", 1));
        Assert.Throws<InvalidOperationException>(() => JobRequirementRevision.Approved(job, Guid.NewGuid(), "Sign-off", 0));
        Assert.Throws<InvalidOperationException>(() => job.Activate(actor, Now.AddMinutes(6)));
        Assert.Throws<InvalidOperationException>(() => job.ReviseDraft(actor, Now.AddMinutes(6)));
    }

    [Fact]
    public void FingerprintsAndLockPlansBindActionsRevisionsQuantitiesAndUuidOrder()
    {
        var jobA = Guid.Parse("00000000-0000-4000-8000-000000000001");
        var jobB = Guid.Parse("7fffffff-ffff-4fff-8fff-ffffffffffff");
        var jobC = Guid.Parse("80000000-0000-4000-8000-000000000001");
        var jobD = Guid.Parse("ffffffff-ffff-4fff-bfff-ffffffffffff");
        var plan = new StockLockPlan([jobD, jobB, jobA, jobC], [jobD, jobC, jobB, jobA, jobC]);
        Assert.Equal<Guid>([jobA, jobB, jobC, jobD], plan.JobIds);
        Assert.Equal<Guid>([jobA, jobB, jobC, jobD], plan.MaterialIds);
        Assert.True(plan.Matches(new StockLockPlan([jobA, jobB, jobC, jobD], [jobA, jobB, jobC, jobD])));

        var req = Guid.NewGuid();
        var mat = Guid.NewGuid();
        var reserve = new ReserveJobStockInput(1, 2, [new ReserveJobStockLineInput(req, mat, 2.50m, 3)], "Priority");
        var equivalent = new ReserveJobStockInput(1, 2, [new ReserveJobStockLineInput(req, mat, 2.5m, 3)], "Priority");
        var differentStockVer = new ReserveJobStockInput(1, 2, [new ReserveJobStockLineInput(req, mat, 2.5m, 4)], "Priority");
        var hash = OperationFingerprint.Compute(JobReservationCommands.Reserve, jobA, reserve);
        Assert.Equal(hash, OperationFingerprint.Compute(JobReservationCommands.Reserve, jobA, equivalent));
        Assert.NotEqual(hash, OperationFingerprint.Compute(JobReservationCommands.Reserve, jobA, differentStockVer));
        Assert.NotEqual(hash, OperationFingerprint.Compute(JobReservationCommands.Reserve, jobB, reserve));
        Assert.NotEqual(hash, OperationFingerprint.Compute(JobReservationCommands.Release, jobA, reserve));
    }

    [Fact]
    public void MultiPermissionBusinessActionsRequireAllConfiguredGrants()
    {
        StaffActor ActorWith(params string[] perms) =>
            new(Guid.NewGuid(), false, [StaffRoles.FactoryManager], [.. perms]);

        Assert.Equal(AccessDecision.Allowed, JobReservationCommands.ReallocateAction.Check(
            ActorWith(PermissionKeys.JobsRelease, PermissionKeys.JobsReserve, PermissionKeys.JobsRead)));
        Assert.Equal(AccessDecision.Forbidden, JobReservationCommands.ReallocateAction.Check(
            ActorWith(PermissionKeys.JobsRelease, PermissionKeys.JobsRead)));
        Assert.Equal(AccessDecision.Forbidden, JobReservationCommands.ReallocateAction.Check(
            ActorWith(PermissionKeys.JobsReserve, PermissionKeys.JobsRead)));
        Assert.Equal(AccessDecision.Forbidden, JobReservationCommands.ReallocateAction.Check(
            ActorWith(PermissionKeys.JobsRelease, PermissionKeys.JobsReserve)));

        Assert.Equal(AccessDecision.Allowed, JobActivationCommands.Action.Check(
            ActorWith(PermissionKeys.JobsActivate, PermissionKeys.JobsReserve, PermissionKeys.JobsRead)));
        Assert.Equal(AccessDecision.Forbidden, JobActivationCommands.Action.Check(
            ActorWith(PermissionKeys.JobsActivate, PermissionKeys.JobsRead)));
    }
}
