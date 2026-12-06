using System.Data;
using Inventory.Application.Jobs;
using Inventory.Application.Stock;
using Inventory.Domain.Jobs;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Stock;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Jobs;

internal sealed class JobReservationRepository(InventoryDbContext db, PostgreSqlStockLocks locks, TimeProvider clock)
    : IJobReservationStore
{
    public async Task<AllocationPlanLookup> ReadAllocationPlanAsync(Guid jobId, bool actorCanActivate, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var job = await db.Jobs.AsNoTracking()
            .Where(row => row.Id == jobId)
            .Select(row => new
            {
                row.Id,
                row.Reference,
                row.Status,
                row.Version,
                row.CurrentRequirementRevision
            })
            .SingleOrDefaultAsync(ct);

        if (job is null)
            return new AllocationPlanLookup(Found: false, IsDraft: false, Plan: null);
        if (job.Status != JobStatus.Draft)
            return new AllocationPlanLookup(Found: true, IsDraft: false, Plan: null);

        var rows = await (
            from line in db.JobRequirementRevisionLines.AsNoTracking()
            join requirement in db.JobRequirements on line.RequirementId equals requirement.Id
            join material in db.Materials on requirement.MaterialId equals material.Id
            join category in db.MaterialCategories on material.CategoryId equals category.Id
            join unit in db.UnitsOfMeasure on requirement.BaseUnitId equals unit.Id
            join position in db.StockPositions on material.Id equals position.MaterialId
            where line.JobId == job.Id && line.Revision == job.CurrentRequirementRevision
            orderby material.Id
            select new
            {
                requirement.Id,
                line.RequirementVersion,
                line.RequiredQuantity,
                requirement.MaterialId,
                material.Code,
                material.Name,
                requirement.BaseUnitId,
                UnitSymbol = unit.Symbol,
                requirement.QuantityPrecision,
                MaterialActive = material.IsActive,
                CategoryActive = category.IsActive,
                UnitActive = unit.IsActive,
                MaterialBaseUnitId = material.BaseUnitId,
                MaterialPrecision = material.AllowedDecimalPlaces,
                unit.MaxDecimalPlaces,
                position.OpeningEstablished,
                HasOpeningEvidence = db.OpeningEstablishments.Any(evidence => evidence.MaterialId == material.Id),
                position.OnHand,
                position.Reserved,
                position.Version,
                position.PhysicalVersion
            }).ToArrayAsync(ct);

        await transaction.CommitAsync(ct);

        var planLines = new AllocationPlanLineView[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var catalogueActive = row.MaterialActive && row.CategoryActive && row.UnitActive
                && row.MaterialBaseUnitId == row.BaseUnitId
                && row.MaterialPrecision == row.QuantityPrecision
                && row.QuantityPrecision <= row.MaxDecimalPlaces;
            var opened = row.OpeningEstablished && row.HasOpeningEvidence;
            var eligible = catalogueActive && opened;
            var ineligibility = !catalogueActive ? "material_inactive"
                : !opened ? "opening_required"
                : null;
            decimal? available = opened ? row.OnHand - row.Reserved : null;
            var proposed = eligible ? Reservation.ProposedInitialAllocation(row.RequiredQuantity, available!.Value) : 0m;
            var shortage = row.RequiredQuantity - proposed;

            planLines[i] = new AllocationPlanLineView(
                row.Id,
                row.RequirementVersion,
                new JobMaterialView(row.MaterialId, row.Code, row.Name, row.BaseUnitId, row.UnitSymbol,
                    row.QuantityPrecision, row.MaterialActive, opened),
                row.RequiredQuantity,
                available,
                proposed,
                shortage,
                row.Version,
                row.PhysicalVersion,
                eligible,
                ineligibility);
        }

        var emptyBom = planLines.Length == 0;
        var planEligible = !emptyBom && planLines.All(line => line.Eligible);
        var plan = new AllocationPlanView(
            job.Id,
            job.Reference,
            job.Status,
            job.Version,
            job.CurrentRequirementRevision,
            ActivationEnabled: true,
            ActorCanActivate: actorCanActivate,
            PlanEligible: planEligible,
            CanActivate: actorCanActivate && planEligible,
            emptyBom,
            clock.GetUtcNow(),
            planLines);

        return new AllocationPlanLookup(Found: true, IsDraft: true, Plan: plan);
    }

    public async Task<JobReservationsPageView?> ReadJobReservationsAsync(Guid jobId, JobReservationsQuery query,
        bool discloseAvailability, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var job = await db.Jobs.AsNoTracking()
            .Where(row => row.Id == jobId)
            .Select(row => new
            {
                row.Id,
                row.Reference,
                row.Status,
                row.Version,
                row.CurrentRequirementRevision,
                row.OriginalApprovedRevision,
                row.CurrentApprovedRevision
            })
            .SingleOrDefaultAsync(ct);

        if (job is null) return null;

        JobRequirementCommitmentView[] commitments = [];
        if (job.CurrentApprovedRevision is long approvedRevision)
        {
            var approvedRows = await (
                from line in db.JobRequirementRevisionLines.AsNoTracking()
                join requirement in db.JobRequirements on line.RequirementId equals requirement.Id
                join material in db.Materials on requirement.MaterialId equals material.Id
                join unit in db.UnitsOfMeasure on requirement.BaseUnitId equals unit.Id
                join position in db.StockPositions on material.Id equals position.MaterialId
                where line.JobId == job.Id && line.Revision == approvedRevision
                orderby material.Id
                select new
                {
                    requirement.Id,
                    line.RequirementVersion,
                    line.RequiredQuantity,
                    requirement.MaterialId,
                    material.Code,
                    material.Name,
                    requirement.BaseUnitId,
                    UnitSymbol = unit.Symbol,
                    requirement.QuantityPrecision,
                    material.IsActive,
                    Opened = position.OpeningEstablished && db.OpeningEstablishments.Any(evidence => evidence.MaterialId == material.Id),
                    Available = position.OnHand - position.Reserved
                }).ToArrayAsync(ct);

            var aggregates = await db.Reservations.AsNoTracking()
                .Where(row => row.JobId == job.Id)
                .GroupBy(row => row.RequirementId)
                .Select(group => new
                {
                    RequirementId = group.Key,
                    Allocated = group.Sum(row => row.AllocatedQuantity),
                    Remaining = group.Sum(row => row.RemainingQuantity)
                })
                .ToDictionaryAsync(item => item.RequirementId, ct);

            var eventTotals = await (
                from ev in db.ReservationEvents.AsNoTracking()
                join reservation in db.Reservations on ev.ReservationId equals reservation.Id
                where reservation.JobId == job.Id
                    && (ev.Kind == ReservationEventKind.Released || ev.Kind == ReservationEventKind.Consumed)
                group ev by new { reservation.RequirementId, ev.Kind } into grp
                select new
                {
                    grp.Key.RequirementId,
                    grp.Key.Kind,
                    Total = grp.Sum(item => item.Quantity)
                }).ToArrayAsync(ct);
            var releasedByReq = eventTotals.Where(x => x.Kind == ReservationEventKind.Released)
                .ToDictionary(x => x.RequirementId, x => x.Total);
            var consumedByReq = eventTotals.Where(x => x.Kind == ReservationEventKind.Consumed)
                .ToDictionary(x => x.RequirementId, x => x.Total);

            var netIssuedByReq = await ReadEffectiveNetIssuedByRequirementAsync([job.Id], ct);

            commitments = approvedRows.Select(row =>
            {
                var allocated = aggregates.TryGetValue(row.Id, out var agg) ? agg.Allocated : 0m;
                var remaining = agg?.Remaining ?? 0m;
                var released = releasedByReq.GetValueOrDefault(row.Id);
                var consumed = consumedByReq.GetValueOrDefault(row.Id);
                var effectiveNetIssued = netIssuedByReq.GetValueOrDefault(row.Id);
                var unallocated = Reservation.UnallocatedDemand(row.RequiredQuantity, effectiveNetIssued, remaining);
                decimal? currentAvailable = discloseAvailability && row.Opened ? row.Available : null;
                return new JobRequirementCommitmentView(
                    row.Id,
                    row.RequirementVersion,
                    new JobMaterialView(row.MaterialId, row.Code, row.Name, row.BaseUnitId, row.UnitSymbol,
                        row.QuantityPrecision, row.IsActive, row.Opened),
                    row.RequiredQuantity,
                    effectiveNetIssued,
                    allocated,
                    released,
                    consumed,
                    remaining,
                    unallocated,
                    Shortage: unallocated,
                    currentAvailable,
                    CurrentAvailableDisclosed: discloseAvailability);
            }).ToArray();
        }

        var filtered = db.Reservations.AsNoTracking().Where(row => row.JobId == job.Id);
        if (query.RequirementId is Guid requirementId)
            filtered = filtered.Where(row => row.RequirementId == requirementId);
        if (query.MaterialId is Guid materialId)
            filtered = filtered.Where(row => row.MaterialId == materialId);
        if (query.OnlyOutstanding == true)
            filtered = filtered.Where(row => row.RemainingQuantity > 0);
        else if (query.OnlyOutstanding == false)
            filtered = filtered.Where(row => row.RemainingQuantity == 0);

        var totalCount = await filtered.CountAsync(ct);
        var ordered = query.Descending
            ? filtered.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            : filtered.OrderBy(row => row.CreatedAt).ThenBy(row => row.Id);

        var pageRows = await (
            from reservation in ordered.Skip(query.Offset).Take(query.Limit)
            join requirement in db.JobRequirements on reservation.RequirementId equals requirement.Id
            join material in db.Materials on reservation.MaterialId equals material.Id
            join unit in db.UnitsOfMeasure on requirement.BaseUnitId equals unit.Id
            join position in db.StockPositions on material.Id equals position.MaterialId
            select new
            {
                reservation.Id,
                reservation.RequirementId,
                MaterialId = material.Id,
                material.Code,
                material.Name,
                requirement.BaseUnitId,
                UnitSymbol = unit.Symbol,
                requirement.QuantityPrecision,
                material.IsActive,
                Opened = position.OpeningEstablished && db.OpeningEstablishments.Any(evidence => evidence.MaterialId == material.Id),
                reservation.AllocatedQuantity,
                reservation.RemainingQuantity,
                reservation.Version,
                reservation.CreatedBy,
                reservation.CreatedAt,
                EventCount = db.ReservationEvents.Count(ev => ev.ReservationId == reservation.Id)
            }).ToArrayAsync(ct);

        var pageIds = pageRows.Select(row => row.Id).ToArray();
        var pageEventSums = pageIds.Length == 0
            ? []
            : await db.ReservationEvents.AsNoTracking()
                .Where(ev => pageIds.Contains(ev.ReservationId)
                    && (ev.Kind == ReservationEventKind.Released || ev.Kind == ReservationEventKind.Consumed))
                .GroupBy(ev => new { ev.ReservationId, ev.Kind })
                .Select(grp => new { grp.Key.ReservationId, grp.Key.Kind, Total = grp.Sum(ev => ev.Quantity) })
                .ToArrayAsync(ct);
        var releasedByRes = pageEventSums.Where(x => x.Kind == ReservationEventKind.Released)
            .ToDictionary(x => x.ReservationId, x => x.Total);
        var consumedByRes = pageEventSums.Where(x => x.Kind == ReservationEventKind.Consumed)
            .ToDictionary(x => x.ReservationId, x => x.Total);

        var items = pageRows.Select(row => new JobReservationView(
            row.Id,
            row.RequirementId,
            new JobMaterialView(row.MaterialId, row.Code, row.Name, row.BaseUnitId, row.UnitSymbol,
                row.QuantityPrecision, row.IsActive, row.Opened),
            row.AllocatedQuantity,
            releasedByRes.GetValueOrDefault(row.Id),
            consumedByRes.GetValueOrDefault(row.Id),
            row.RemainingQuantity,
            row.Version,
            row.CreatedBy,
            row.CreatedAt,
            row.EventCount)).ToArray();

        await transaction.CommitAsync(ct);
        return new JobReservationsPageView(
            job.Id,
            job.Reference,
            job.Status,
            job.Version,
            job.CurrentRequirementRevision,
            job.OriginalApprovedRevision,
            job.CurrentApprovedRevision,
            HasApprovedRequirements: job.CurrentApprovedRevision is not null,
            commitments,
            items,
            totalCount);
    }

    public async Task<ReservationEventPageView?> ReadReservationEventsAsync(Guid jobId, Guid reservationId,
        int offset, int limit, bool descending, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var exists = await db.Reservations.AsNoTracking()
            .AnyAsync(row => row.Id == reservationId && row.JobId == jobId, ct);
        if (!exists) return null;

        var baseQuery = db.ReservationEvents.AsNoTracking().Where(row => row.ReservationId == reservationId);
        var totalCount = await baseQuery.CountAsync(ct);
        var ordered = descending
            ? baseQuery.OrderByDescending(row => row.RecordedAt).ThenByDescending(row => row.EventNo).ThenByDescending(row => row.Id)
            : baseQuery.OrderBy(row => row.RecordedAt).ThenBy(row => row.EventNo).ThenBy(row => row.Id);

        var items = await (
            from ev in ordered.Skip(offset).Take(limit)
            join actor in db.Users on ev.ActorId equals actor.Id
            select new ReservationEventView(
                ev.Id,
                ev.ReservationId,
                ev.EventNo,
                ev.Kind,
                ev.Quantity,
                ev.PositionVersion,
                ev.ActorId,
                actor.DisplayName,
                ev.RecordedAt,
                ev.EffectiveDate,
                ev.Reason,
                ev.IssueMovementId)).ToArrayAsync(ct);

        await transaction.CommitAsync(ct);
        return new ReservationEventPageView(items, totalCount);
    }

    public async Task<Guid[]> DiscoverJobMaterialsAsync(Guid[] jobIds, CancellationToken ct)
    {
        if (jobIds.Length == 0) return [];
        var requirementMaterials = await db.JobRequirements.AsNoTracking()
            .Where(row => jobIds.Contains(row.JobId))
            .Select(row => row.MaterialId)
            .Distinct()
            .ToArrayAsync(ct);
        var reservationMaterials = await db.Reservations.AsNoTracking()
            .Where(row => jobIds.Contains(row.JobId))
            .Select(row => row.MaterialId)
            .Distinct()
            .ToArrayAsync(ct);
        return [.. requirementMaterials.Concat(reservationMaterials).Distinct()];
    }

    public async Task<HashSet<Guid>> FindForeignReservationIdsAsync(Guid[] reservationIds, Guid expectedJobId, CancellationToken ct)
    {
        if (reservationIds.Length == 0) return [];
        var foreign = await db.Reservations.AsNoTracking()
            .Where(row => reservationIds.Contains(row.Id) && row.JobId != expectedJobId)
            .Select(row => row.Id)
            .ToArrayAsync(ct);
        return [.. foreign];
    }

    public async Task<HashSet<Guid>> FindForeignRequirementIdsAsync(Guid[] requirementIds, Guid expectedJobId, CancellationToken ct)
    {
        if (requirementIds.Length == 0) return [];
        var foreign = await db.JobRequirements.AsNoTracking()
            .Where(row => requirementIds.Contains(row.Id) && row.JobId != expectedJobId)
            .Select(row => row.Id)
            .ToArrayAsync(ct);
        return [.. foreign];
    }

    public async Task<IReadOnlyDictionary<Guid, LockedMaterialEligibility>> LockMaterialContextAsync(
        IReadOnlyList<LockedStockPosition> positions, CancellationToken ct)
    {
        var byMaterial = positions.ToDictionary(position => position.MaterialId);
        var ids = positions.Select(position => position.MaterialId).ToArray();
        var materials = db.Materials.Local.Where(row => byMaterial.ContainsKey(row.Id)).ToArray();
        var categoryIds = materials.Select(row => row.CategoryId).Distinct().ToArray();
        var unitIds = materials.Select(row => row.BaseUnitId).Distinct().ToArray();
        var categories = categoryIds.Length == 0
            ? []
            : (await locks.CategoriesAsync(categoryIds, ct)).ToDictionary(row => row.Id);
        var units = unitIds.Length == 0
            ? []
            : (await locks.UnitsAsync(unitIds, ct)).ToDictionary(row => row.Id);
        var established = ids.Length == 0
            ? []
            : (await db.OpeningEstablishments.AsNoTracking()
                .Where(row => ids.Contains(row.MaterialId))
                .Select(row => row.MaterialId)
                .ToArrayAsync(ct)).ToHashSet();

        Dictionary<Guid, LockedMaterialEligibility> result = new(materials.Length);
        foreach (var material in materials)
        {
            var hasCategory = categories.TryGetValue(material.CategoryId, out var category);
            var hasUnit = units.TryGetValue(material.BaseUnitId, out var unit);
            var position = byMaterial[material.Id];
            result.Add(material.Id, new LockedMaterialEligibility(
                material.Id,
                material.Code,
                material.Name,
                hasCategory ? category!.Name : string.Empty,
                material.BaseUnitId,
                hasUnit ? unit!.Symbol : string.Empty,
                material.AllowedDecimalPlaces,
                material.LowStockThreshold,
                material.IsActive,
                hasCategory && category!.IsActive,
                hasUnit && unit!.IsActive,
                hasUnit ? unit!.MaxDecimalPlaces : (short)0,
                position.State.OpeningEstablished,
                established.Contains(material.Id)));
        }
        return result;
    }

    public async Task<IReadOnlyList<JobRequirement>> LockRequirementsAsync(Guid[] jobIds, CancellationToken ct) =>
        jobIds.Length == 0 ? [] : await locks.JobRequirementsAsync(jobIds, ct);

    public async Task<IReadOnlyList<Reservation>> LockReservationsAsync(Guid[] jobIds, CancellationToken ct) =>
        jobIds.Length == 0 ? [] : await locks.JobReservationsAsync(jobIds, ct);

    public async Task<IReadOnlyList<JobRequirementRevisionLine>> ReadRevisionLinesAsync(Guid jobId, long revision, CancellationToken ct) =>
        await db.JobRequirementRevisionLines.AsNoTracking()
            .Where(line => line.JobId == jobId && line.Revision == revision)
            .OrderBy(line => line.RequirementId)
            .ToArrayAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, decimal>> ReadEffectiveNetIssuedByRequirementAsync(Guid[] jobIds, CancellationToken ct)
    {
        if (jobIds.Length == 0) return new Dictionary<Guid, decimal>();
        // In IMS-021 scope, effective net issued equals committed job-linked issue quantities.
        // IMS-022 (usable returns) and IMS-029 (approved corrections) extend this authoritative formula.
        return await (
            from movement in db.StockMovements.AsNoTracking()
            join requirement in db.JobRequirements on movement.RequirementId equals requirement.Id
            where movement.Kind == "issue" && movement.RequirementId != null && jobIds.Contains(requirement.JobId)
            group movement by movement.RequirementId!.Value into grp
            select new { RequirementId = grp.Key, NetIssued = grp.Sum(item => -item.QuantityDelta) }
        ).ToDictionaryAsync(item => item.RequirementId, item => item.NetIssued, ct);
    }

    public void StageReservations(IEnumerable<Reservation> newReservations, IEnumerable<ReservationEvent> events)
    {
        db.Reservations.AddRange(newReservations);
        db.ReservationEvents.AddRange(events);
    }

    public async Task StageApprovedRevisionAsync(JobRequirementRevision revision,
        IEnumerable<JobRequirementRevisionLine> lines, CancellationToken ct)
    {
        if (revision.ApprovedBy is not Guid approvedBy || revision.ApprovedAt is not DateTimeOffset approvedAt)
            throw new InvalidOperationException("An approved revision snapshot requires approver attribution and timestamp.");

        // Approved revision columns stay ignored on EF's ordinary draft insert path so draft writes never populate them.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ims.job_requirement_revisions
                (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count, approved_by, approved_at, sign_off_reference)
            VALUES ({revision.JobId}, {revision.Revision}, {revision.OperationReceiptId}, {revision.CreatedBy},
                {revision.CreatedAt}, {revision.Reason}, {revision.LineCount}, {approvedBy}, {approvedAt}, {revision.SignOffReference})
            """, ct);

        db.JobRequirementRevisionLines.AddRange(lines);
    }
}
