using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Stock;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StockIssueAllocationRequest(
    [property: JsonRequired] Guid ReservationId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] RevisionString ExpectedReservationVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StockIssueLineRequest(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString Quantity,
    Guid? JobId = null,
    RevisionString? ExpectedJobVersion = null,
    RevisionString? ExpectedApprovedRevision = null,
    Guid? RequirementId = null,
    [property: MinLength(1), MaxLength(IssueCommands.MaximumAllocationsPerLine)] StockIssueAllocationRequest[]? Allocations = null,
    [property: StringLength(CatalogueText.NotesLength)] string? Purpose = null,
    RevisionString? ExpectedStockVersion = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StockIssueRequest(
    [property: JsonRequired, MinLength(1), MaxLength(IssueCommands.MaximumLines)] StockIssueLineRequest[] Lines,
    DateOnly? EffectiveDate = null,
    [property: StringLength(IssueCommands.ReferenceLength)] string? Reference = null,
    [property: StringLength(CatalogueText.NotesLength)] string? Notes = null)
{
    internal bool TryToInput(out StockIssueInput? input, out ApiFieldError? error)
    {
        input = null;
        error = null;
        if (Lines is null)
        {
            error = new ApiFieldError("lines", ApiErrorCodes.InvalidRequest, "Supply issue line objects.");
            return false;
        }

        var converted = new StockIssueLineInput[Lines.Length];
        for (var i = 0; i < Lines.Length; i++)
        {
            var line = Lines[i];
            if (line is null)
            {
                error = new ApiFieldError($"lines[{i}]", ApiErrorCodes.InvalidRequest, "Supply an issue line object for each row.");
                return false;
            }
            if (!IssueSourceModes.TryParseApiValue(line.Kind, out var mode))
            {
                error = new ApiFieldError($"lines[{i}].kind", "validation.failed",
                    "Choose reserved, unreservedJob or unreservedNonJob.");
                return false;
            }

            StockIssueAllocationInput[]? allocations = null;
            if (line.Allocations is not null)
            {
                allocations = new StockIssueAllocationInput[line.Allocations.Length];
                for (var j = 0; j < line.Allocations.Length; j++)
                {
                    var alloc = line.Allocations[j];
                    if (alloc is null)
                    {
                        error = new ApiFieldError($"lines[{i}].allocations[{j}]", ApiErrorCodes.InvalidRequest,
                            "Supply a reservation allocation object for each row.");
                        return false;
                    }
                    allocations[j] = new StockIssueAllocationInput(alloc.ReservationId, alloc.Quantity.Value,
                        alloc.ExpectedReservationVersion.Value);
                }
            }

            converted[i] = new StockIssueLineInput(
                mode,
                line.MaterialId,
                line.Quantity.Value,
                line.JobId,
                line.ExpectedJobVersion?.Value,
                line.ExpectedApprovedRevision?.Value,
                line.RequirementId,
                allocations,
                line.Purpose,
                line.ExpectedStockVersion?.Value);
        }

        input = new StockIssueInput(EffectiveDate, Reference, Notes, converted);
        return true;
    }
}

internal sealed record StockMovementConsumptionDto(
    [property: JsonRequired] Guid EventId,
    [property: JsonRequired] Guid ReservationId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] RevisionString PositionVersion)
{
    internal static StockMovementConsumptionDto From(StockMovementConsumptionView item) =>
        new(item.EventId, item.ReservationId, new DecimalString(item.Quantity), new RevisionString(item.PositionVersion));
}

internal sealed record CommittedIssueLineDto(
    [property: JsonRequired] Guid MovementId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int LineNo,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string UnitSymbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString IssuedQuantity,
    [property: JsonRequired] DecimalString QuantityDelta,
    [property: JsonRequired] RevisionString PositionPhysicalVersion,
    [property: JsonRequired] RevisionString PositionVersion,
    [property: JsonRequired] Guid? JobId,
    [property: JsonRequired] Guid? RequirementId,
    [property: JsonRequired] string? Purpose,
    [property: JsonRequired] DecimalString? RequirementEffectiveNetIssued,
    [property: JsonRequired] DecimalString? RequirementOutstandingReserved,
    [property: JsonRequired] DecimalString? RequirementRemainingUnallocated)
{
    internal static CommittedIssueLineDto From(CommittedIssueLineView item) => new(
        item.MovementId,
        item.LineNo,
        IssueSourceModes.ToApiValue(item.Kind),
        item.MaterialId,
        item.BaseUnitId,
        item.UnitSymbol,
        item.QuantityPrecision,
        new DecimalString(item.IssuedQuantity),
        new DecimalString(item.QuantityDelta),
        new RevisionString(item.PositionPhysicalVersion),
        new RevisionString(item.PositionVersion),
        item.JobId,
        item.RequirementId,
        item.Purpose,
        item.RequirementEffectiveNetIssued is decimal issued ? new DecimalString(issued) : null,
        item.RequirementOutstandingReserved is decimal reserved ? new DecimalString(reserved) : null,
        item.RequirementRemainingUnallocated is decimal unallocated ? new DecimalString(unallocated) : null);
}

internal sealed record CommittedIssueConsumptionDto(
    [property: JsonRequired] Guid EventId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int EventNo,
    [property: JsonRequired] Guid ReservationId,
    [property: JsonRequired] Guid MovementId,
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString ConsumedQuantity,
    [property: JsonRequired] DecimalString PreviousRemainingQuantity,
    [property: JsonRequired] DecimalString RemainingQuantity,
    [property: JsonRequired] RevisionString ReservationVersion,
    [property: JsonRequired] RevisionString PositionVersion)
{
    internal static CommittedIssueConsumptionDto From(CommittedIssueConsumptionView item) => new(
        item.EventId,
        item.EventNo,
        item.ReservationId,
        item.MovementId,
        item.JobId,
        item.RequirementId,
        item.MaterialId,
        new DecimalString(item.ConsumedQuantity),
        new DecimalString(item.PreviousRemainingQuantity),
        new DecimalString(item.RemainingQuantity),
        new RevisionString(item.ReservationVersion),
        new RevisionString(item.PositionVersion));
}

internal sealed record StockIssueResultDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] DateTime CommittedAt,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] string? Reference,
    [property: JsonRequired] string? Notes,
    [property: JsonRequired] Guid PostingId,
    [property: JsonRequired] IReadOnlyList<Guid> MovementIds,
    [property: JsonRequired] IReadOnlyList<Guid> ReservationEventIds,
    [property: JsonRequired] IReadOnlyList<Guid> DispositionIds,
    [property: JsonRequired] IReadOnlyList<Guid> AffectedJobs,
    [property: JsonRequired] IReadOnlyList<CommittedIssueLineDto> Lines,
    [property: JsonRequired] IReadOnlyList<CommittedIssueConsumptionDto> ConsumedReservations,
    [property: JsonRequired] IReadOnlyList<StockBalanceDto> Balances,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
{
    internal static StockIssueResultDto From(StockIssueResultView item, Guid key, DateTimeOffset committedAt) => new(
        key,
        committedAt.UtcDateTime,
        item.EffectiveDate,
        item.Reference,
        item.Notes,
        item.PostingId,
        item.MovementIds,
        item.ReservationEventIds,
        [],
        item.AffectedJobs,
        item.Lines.Select(CommittedIssueLineDto.From).ToArray(),
        item.ConsumedReservations.Select(CommittedIssueConsumptionDto.From).ToArray(),
        item.Balances.Select(StockBalanceDto.From).ToArray(),
        item.ResultReferences);
}
