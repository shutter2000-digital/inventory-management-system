using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Jobs;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Api.Jobs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReserveJobStockLineRequest(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString Quantity,
    RevisionString? ExpectedStockVersion = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReserveJobStockRequest(
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired] RevisionString ExpectedApprovedRevision,
    [property: JsonRequired, MinLength(1), MaxLength(Reservation.MaximumLines)] ReserveJobStockLineRequest[] Lines,
    [property: StringLength(CatalogueText.NotesLength)] string? Reason = null)
{
    internal ReserveJobStockInput? Input => Lines is null || Lines.Any(line => line is null) ? null
        : new(ExpectedJobVersion.Value, ExpectedApprovedRevision.Value,
            Lines.Select(line => new ReserveJobStockLineInput(line.RequirementId, line.MaterialId,
                line.Quantity.Value, line.ExpectedStockVersion?.Value)).ToArray(),
            Reason);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReleaseJobReservationLineRequest(
    [property: JsonRequired] Guid ReservationId,
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] RevisionString ExpectedReservationVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReleaseJobReservationRequest(
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason,
    [property: JsonRequired, MinLength(1), MaxLength(Reservation.MaximumLines)] ReleaseJobReservationLineRequest[] Lines)
{
    internal ReleaseJobReservationInput? Input => Lines is null || Lines.Any(line => line is null) ? null
        : new(ExpectedJobVersion.Value, Reason,
            Lines.Select(line => new ReleaseJobReservationLineInput(line.ReservationId, line.RequirementId,
                line.MaterialId, line.Quantity.Value, line.ExpectedReservationVersion.Value)).ToArray());
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReallocateJobStockLineRequest(
    [property: JsonRequired] Guid SourceReservationId,
    [property: JsonRequired] Guid SourceRequirementId,
    [property: JsonRequired] Guid DestinationRequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] RevisionString ExpectedSourceReservationVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReallocateJobStockRequest(
    [property: JsonRequired] Guid SourceJobId,
    [property: JsonRequired] RevisionString ExpectedSourceJobVersion,
    [property: JsonRequired] Guid DestinationJobId,
    [property: JsonRequired] RevisionString ExpectedDestinationJobVersion,
    [property: JsonRequired] RevisionString ExpectedDestinationApprovedRevision,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason,
    [property: JsonRequired, MinLength(1), MaxLength(Reservation.MaximumLines)] ReallocateJobStockLineRequest[] Lines)
{
    internal ReallocateJobStockInput? Input => Lines is null || Lines.Any(line => line is null) ? null
        : new(SourceJobId, ExpectedSourceJobVersion.Value, DestinationJobId, ExpectedDestinationJobVersion.Value,
            ExpectedDestinationApprovedRevision.Value, Reason,
            Lines.Select(line => new ReallocateJobStockLineInput(line.SourceReservationId, line.SourceRequirementId,
                line.DestinationRequirementId, line.MaterialId, line.Quantity.Value,
                line.ExpectedSourceReservationVersion.Value)).ToArray());
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ActivateJobAllocationRequest(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString RequiredQuantity,
    [property: JsonRequired] DecimalString ProposedAllocation,
    [property: JsonRequired] RevisionString ExpectedStockVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ActivateJobRequest(
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired] RevisionString ExpectedRequirementRevision,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason,
    [property: JsonRequired, MaxLength(Job.MaximumRequirements)] ActivateJobAllocationRequest[] Allocations,
    [property: StringLength(Reservation.SignOffReferenceLength)] string? SignOffReference = null)
{
    internal ActivateJobInput? Input => Allocations is null || Allocations.Any(line => line is null) ? null
        : new(ExpectedJobVersion.Value, ExpectedRequirementRevision.Value, Reason,
            Allocations.Select(line => new ActivationAllocationLineInput(line.RequirementId, line.MaterialId,
                line.RequiredQuantity.Value, line.ProposedAllocation.Value, line.ExpectedStockVersion.Value)).ToArray(),
            SignOffReference);
}

internal sealed record AllocationPlanLineDto(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] RevisionString RequirementVersion,
    [property: JsonRequired] JobMaterialDto Material,
    [property: JsonRequired] DecimalString RequiredQuantity,
    [property: JsonRequired] DecimalString? AvailableQuantity,
    [property: JsonRequired] DecimalString ProposedAllocation,
    [property: JsonRequired] DecimalString ProposedShortage,
    [property: JsonRequired] RevisionString StockVersion,
    [property: JsonRequired] RevisionString StockPhysicalVersion,
    [property: JsonRequired] bool Eligible,
    [property: JsonRequired] string? IneligibilityReason)
{
    internal static AllocationPlanLineDto From(AllocationPlanLineView item) => new(
        item.RequirementId,
        new RevisionString(item.RequirementVersion),
        JobMaterialDto.From(item.Material),
        new DecimalString(item.RequiredQuantity),
        item.AvailableQuantity is decimal available ? new DecimalString(available) : null,
        new DecimalString(item.ProposedAllocation),
        new DecimalString(item.ProposedShortage),
        new RevisionString(item.StockVersion),
        new RevisionString(item.StockPhysicalVersion),
        item.Eligible,
        item.IneligibilityReason);
}

internal sealed record AllocationPlanDto(
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] string JobCardReference,
    [property: JsonRequired] string JobStatus,
    [property: JsonRequired] RevisionString JobVersion,
    [property: JsonRequired] RevisionString RequirementRevision,
    [property: JsonRequired] bool ActivationEnabled,
    [property: JsonRequired] bool ActorCanActivate,
    [property: JsonRequired] bool PlanEligible,
    [property: JsonRequired] bool CanActivate,
    [property: JsonRequired] bool EmptyBom,
    [property: JsonRequired] DateTimeOffset AsOf,
    [property: JsonRequired] IReadOnlyList<AllocationPlanLineDto> Lines)
{
    internal static AllocationPlanDto From(AllocationPlanView item) => new(
        item.JobId,
        item.JobCardReference,
        item.JobStatus.ToString().ToLowerInvariant(),
        new RevisionString(item.JobVersion),
        new RevisionString(item.RequirementRevision),
        item.ActivationEnabled,
        item.ActorCanActivate,
        item.PlanEligible,
        item.CanActivate,
        item.EmptyBom,
        item.AsOf,
        item.Lines.Select(AllocationPlanLineDto.From).ToArray());
}

internal sealed record JobRequirementCommitmentDto(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] RevisionString RequirementVersion,
    [property: JsonRequired] JobMaterialDto Material,
    [property: JsonRequired] DecimalString ApprovedQuantity,
    [property: JsonRequired] DecimalString EffectiveNetIssued,
    [property: JsonRequired] DecimalString AllocatedTotal,
    [property: JsonRequired] DecimalString ReleasedTotal,
    [property: JsonRequired] DecimalString ConsumedTotal,
    [property: JsonRequired] DecimalString OutstandingReserved,
    [property: JsonRequired] DecimalString UnallocatedDemand,
    [property: JsonRequired] DecimalString Shortage,
    [property: JsonRequired] DecimalString? CurrentAvailable,
    [property: JsonRequired] bool CurrentAvailableDisclosed)
{
    internal static JobRequirementCommitmentDto From(JobRequirementCommitmentView item) => new(
        item.RequirementId,
        new RevisionString(item.RequirementVersion),
        JobMaterialDto.From(item.Material),
        new DecimalString(item.ApprovedQuantity),
        new DecimalString(item.EffectiveNetIssued),
        new DecimalString(item.AllocatedTotal),
        new DecimalString(item.ReleasedTotal),
        new DecimalString(item.ConsumedTotal),
        new DecimalString(item.OutstandingReserved),
        new DecimalString(item.UnallocatedDemand),
        new DecimalString(item.Shortage),
        item.CurrentAvailable is decimal available ? new DecimalString(available) : null,
        item.CurrentAvailableDisclosed);
}

internal sealed record JobReservationDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] JobMaterialDto Material,
    [property: JsonRequired] DecimalString AllocatedQuantity,
    [property: JsonRequired] DecimalString ReleasedQuantity,
    [property: JsonRequired] DecimalString ConsumedQuantity,
    [property: JsonRequired] DecimalString RemainingQuantity,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] Guid CreatedBy,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int EventCount)
{
    internal static JobReservationDto From(JobReservationView item) => new(
        item.Id,
        item.RequirementId,
        JobMaterialDto.From(item.Material),
        new DecimalString(item.AllocatedQuantity),
        new DecimalString(item.ReleasedQuantity),
        new DecimalString(item.ConsumedQuantity),
        new DecimalString(item.RemainingQuantity),
        new RevisionString(item.Version),
        item.CreatedBy,
        item.CreatedAt,
        item.EventCount);
}

internal sealed record JobReservationsResponseDto(
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] string JobCardReference,
    [property: JsonRequired] string Status,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] RevisionString CurrentRequirementRevision,
    [property: JsonRequired] RevisionString? OriginalApprovedRevision,
    [property: JsonRequired] RevisionString? CurrentApprovedRevision,
    [property: JsonRequired] bool HasApprovedRequirements,
    [property: JsonRequired] IReadOnlyList<JobRequirementCommitmentDto> Requirements,
    [property: JsonRequired] PageResponse<JobReservationDto> Reservations)
{
    internal static JobReservationsResponseDto From(JobReservationsPageView item, int page, int pageSize) => new(
        item.JobId,
        item.JobCardReference,
        item.Status.ToString().ToLowerInvariant(),
        new RevisionString(item.Version),
        new RevisionString(item.CurrentRequirementRevision),
        item.OriginalApprovedRevision is long original ? new RevisionString(original) : null,
        item.CurrentApprovedRevision is long current ? new RevisionString(current) : null,
        item.HasApprovedRequirements,
        item.Requirements.Select(JobRequirementCommitmentDto.From).ToArray(),
        new PageResponse<JobReservationDto>(item.Items.Select(JobReservationDto.From).ToArray(), page, pageSize, item.TotalCount));
}

internal sealed record ReservationEventDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] Guid ReservationId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int EventNo,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] RevisionString PositionVersion,
    [property: JsonRequired] Guid ActorId,
    [property: JsonRequired] string ActorDisplayName,
    [property: JsonRequired] DateTimeOffset RecordedAt,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] string? Reason,
    [property: JsonRequired] Guid? IssueMovementId)
{
    internal static ReservationEventDto From(ReservationEventView item) => new(
        item.Id,
        item.ReservationId,
        item.EventNo,
        ReservationEventKinds.ToDatabaseValue(item.Kind),
        new DecimalString(item.Quantity),
        new RevisionString(item.PositionVersion),
        item.ActorId,
        item.ActorDisplayName,
        item.RecordedAt,
        item.EffectiveDate,
        item.Reason,
        item.IssueMovementId);
}

internal sealed record CommittedReservationLineDto(
    [property: JsonRequired] Guid ReservationId,
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string UnitSymbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString AllocatedQuantity,
    [property: JsonRequired] DecimalString PreviousRemainingQuantity,
    [property: JsonRequired] DecimalString RemainingQuantity,
    [property: JsonRequired] DecimalString DeltaQuantity,
    [property: JsonRequired] RevisionString ReservationVersion,
    [property: JsonRequired] Guid EventId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int EventNo,
    [property: JsonRequired] string EventKind,
    [property: JsonRequired] RevisionString PositionVersion,
    [property: JsonRequired] RevisionString PositionPhysicalVersion,
    [property: JsonRequired] DecimalString RequirementRemainingUnallocated)
{
    internal static CommittedReservationLineDto From(CommittedReservationLineView item) => new(
        item.ReservationId,
        item.RequirementId,
        item.MaterialId,
        item.BaseUnitId,
        item.UnitSymbol,
        item.QuantityPrecision,
        new DecimalString(item.AllocatedQuantity),
        new DecimalString(item.PreviousRemainingQuantity),
        new DecimalString(item.RemainingQuantity),
        new DecimalString(item.DeltaQuantity),
        new RevisionString(item.ReservationVersion),
        item.EventId,
        item.EventNo,
        ReservationEventKinds.ToDatabaseValue(item.EventKind),
        new RevisionString(item.PositionVersion),
        new RevisionString(item.PositionPhysicalVersion),
        new DecimalString(item.RequirementRemainingUnallocated));
}

internal sealed record JobReservationOperationDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string Operation,
    [property: JsonRequired] DateTimeOffset CommittedAt,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] RevisionString JobVersion,
    [property: JsonRequired] RevisionString ApprovedRevision,
    [property: JsonRequired] string? Reason,
    [property: JsonRequired] IReadOnlyList<CommittedReservationLineDto> Reservations,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
{
    internal static JobReservationOperationDto From(JobReservationOperationView item, Guid key, DateTimeOffset committedAt) => new(
        key,
        item.Operation,
        committedAt,
        item.EffectiveDate,
        item.JobId,
        new RevisionString(item.JobVersion),
        new RevisionString(item.ApprovedRevision),
        item.Reason,
        item.Reservations.Select(CommittedReservationLineDto.From).ToArray(),
        item.ResultReferences);
}

internal sealed record JobReallocationOperationDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string Operation,
    [property: JsonRequired] DateTimeOffset CommittedAt,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] Guid SourceJobId,
    [property: JsonRequired] RevisionString SourceJobVersion,
    [property: JsonRequired] Guid DestinationJobId,
    [property: JsonRequired] RevisionString DestinationJobVersion,
    [property: JsonRequired] RevisionString DestinationApprovedRevision,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] IReadOnlyList<CommittedReservationLineDto> Released,
    [property: JsonRequired] IReadOnlyList<CommittedReservationLineDto> Allocated,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
{
    internal static JobReallocationOperationDto From(JobReallocationOperationView item, Guid key, DateTimeOffset committedAt) => new(
        key,
        item.Operation,
        committedAt,
        item.EffectiveDate,
        item.SourceJobId,
        new RevisionString(item.SourceJobVersion),
        item.DestinationJobId,
        new RevisionString(item.DestinationJobVersion),
        new RevisionString(item.DestinationApprovedRevision),
        item.Reason,
        item.Released.Select(CommittedReservationLineDto.From).ToArray(),
        item.Allocated.Select(CommittedReservationLineDto.From).ToArray(),
        item.ResultReferences);
}

internal sealed record ActivationLineResultDto(
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string UnitSymbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString RequiredQuantity,
    [property: JsonRequired] DecimalString AllocatedQuantity,
    [property: JsonRequired] DecimalString Shortage,
    [property: JsonRequired] Guid? ReservationId,
    [property: JsonRequired] Guid? EventId,
    [property: JsonRequired] RevisionString PositionVersion,
    [property: JsonRequired] RevisionString PositionPhysicalVersion)
{
    internal static ActivationLineResultDto From(ActivationLineResultView item) => new(
        item.RequirementId,
        item.MaterialId,
        item.BaseUnitId,
        item.UnitSymbol,
        item.QuantityPrecision,
        new DecimalString(item.RequiredQuantity),
        new DecimalString(item.AllocatedQuantity),
        new DecimalString(item.Shortage),
        item.ReservationId,
        item.EventId,
        new RevisionString(item.PositionVersion),
        new RevisionString(item.PositionPhysicalVersion));
}

internal sealed record ActivateJobResultDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] DateTimeOffset CommittedAt,
    [property: JsonRequired] RevisionString ReviewedDraftRevision,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] string? SignOffReference,
    [property: JsonRequired] Guid ApprovedBy,
    [property: JsonRequired] DateTimeOffset ApprovedAt,
    [property: JsonRequired] JobDetailDto Job,
    [property: JsonRequired] IReadOnlyList<ActivationLineResultDto> Allocations,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
{
    internal static ActivateJobResultDto From(ActivateJobResultView item, Guid key, DateTimeOffset committedAt) => new(
        key,
        committedAt,
        new RevisionString(item.ReviewedDraftRevision),
        item.EffectiveDate,
        item.Reason,
        item.SignOffReference,
        item.ApprovedBy,
        item.ApprovedAt,
        JobDetailDto.From(item.Job),
        item.Allocations.Select(ActivationLineResultDto.From).ToArray(),
        item.ResultReferences);
}
