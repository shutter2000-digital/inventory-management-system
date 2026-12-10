using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Authorization;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Stock;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiptLineRequest([property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString Quantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReceiptRequest(
    [property: JsonRequired, StringLength(ReceiptCommands.ReferenceLength, MinimumLength = 1)] string DeliveryReference,
    [property: JsonRequired, MinLength(1), MaxLength(ReceiptCommands.MaximumLines)] ReceiptLineRequest[] Lines,
    Guid? SupplierId = null, DateOnly? EffectiveDate = null,
    [property: StringLength(CatalogueText.NotesLength)] string? Notes = null)
{
    internal ReceiptInput? ToInput() => Lines is null || Lines.Any(line => line is null) ? null
        : new ReceiptInput(SupplierId, DeliveryReference, EffectiveDate, Notes,
            Lines.Select(line => new ReceiptLine(line.MaterialId, line.Quantity.Value)).ToArray());
}

internal sealed record StockBalanceUnitDto([property: JsonRequired] string Symbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short Precision);

internal sealed record StockBalanceDto(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string CategoryName,
    [property: JsonRequired] StockBalanceUnitDto Unit,
    [property: JsonRequired] bool OpeningEstablished,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] DecimalString OnHand,
    [property: JsonRequired] DecimalString Reserved,
    [property: JsonRequired] DecimalString Available,
    [property: JsonRequired] DecimalString? LowStockThreshold,
    [property: JsonRequired] string LowStockStatus,
    [property: JsonRequired] RevisionString PhysicalVersion,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] DateTime AsOf)
{
    internal static StockBalanceDto From(StockBalanceView item)
    {
        var (labels, state, asOf) = item;
        return new StockBalanceDto(labels.MaterialId, labels.Code, labels.Name, labels.CategoryName,
            new StockBalanceUnitDto(labels.UnitSymbol, labels.Precision), state.OpeningEstablished, labels.Active,
            new DecimalString(state.OnHand), new DecimalString(state.Reserved), new DecimalString(state.Available),
            labels.LowStockThreshold is decimal threshold ? new DecimalString(threshold) : null,
            item.LowStockStatus.ToString().ToLowerInvariant(), new RevisionString(state.PhysicalVersion),
            new RevisionString(state.Version), asOf.UtcDateTime);
    }
}

internal sealed record StockAvailabilityDto([property: JsonRequired] string Code, [property: JsonRequired] string Name,
    [property: JsonRequired] string Unit, [property: JsonRequired, RegularExpression(DecimalString.Pattern)] string? Available)
{
    internal static StockAvailabilityDto From(OperationalStockLookup item) =>
        new(item.Code, item.Name, item.Unit, item.Available);
}

internal sealed record OperationResultDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] DateTime CommittedAt,
    [property: JsonRequired] Guid? PostingId,
    [property: JsonRequired] IReadOnlyList<Guid> MovementIds,
    [property: JsonRequired] IReadOnlyList<Guid> ReservationEventIds,
    [property: JsonRequired] IReadOnlyList<Guid> DispositionIds,
    [property: JsonRequired] IReadOnlyList<Guid> AffectedJobs,
    [property: JsonRequired] IReadOnlyList<StockBalanceDto> Balances,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
{
    internal static OperationResultDto From(ReceiptPosting receipt, Guid key, DateTimeOffset committedAt) =>
        new(key, committedAt.UtcDateTime, receipt.PostingId, receipt.MovementIds, [], [], [],
            receipt.Balances.Select(StockBalanceDto.From).ToArray(), receipt.ResultReferences);
}

internal sealed record StockHistoryActorDto([property: JsonRequired] Guid Id, [property: JsonRequired] string DisplayName);

internal sealed record StockMovementDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] Guid PostingId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int LineNo,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string MaterialCode,
    [property: JsonRequired] string MaterialName,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string Unit,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] DecimalString QuantityDelta,
    [property: JsonRequired] RevisionString PhysicalVersion,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] DateTime RecordedAt,
    [property: JsonRequired] StockHistoryActorDto Actor,
    Guid? SupplierId, string? Reference, string? Reason, Guid? OpeningBatchId, Guid? OpeningLineId,
    Guid? JobId = null, Guid? RequirementId = null, Guid? OriginalMovementId = null,
    string? JobCardReference = null, string? IssueSource = null,
    IReadOnlyList<StockMovementConsumptionDto>? ConsumedReservations = null, Guid? DispositionId = null)
{
    internal static StockMovementDto From(StockMovementView item) =>
        new(item.Id, item.PostingId, item.LineNo, item.MaterialId, item.MaterialCode, item.MaterialName, item.BaseUnitId,
            item.Unit, item.Kind, new DecimalString(item.QuantityDelta), new RevisionString(item.PhysicalVersion),
            item.EffectiveDate, item.RecordedAt.UtcDateTime, new StockHistoryActorDto(item.Actor.Id, item.Actor.DisplayName),
            item.Source.SupplierId, item.Source.Reference, item.Source.Reason, item.Source.OpeningBatchId, item.OpeningLineId,
            item.JobId, item.RequirementId, item.OriginalIssueMovementId, item.JobCardReference, item.IssueSource,
            item.ConsumedReservations?.Select(StockMovementConsumptionDto.From).ToArray(), item.DispositionId);
}

internal sealed record StockPostingDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] DateTime RecordedAt,
    [property: JsonRequired] StockHistoryActorDto Actor,
    Guid? SupplierId, string? DeliveryReference, string? Reason, Guid? OpeningBatchId,
    [property: JsonRequired] IReadOnlyList<StockMovementDto> Movements,
    string? IssueReference = null)
{
    internal static StockPostingDto From(StockPostingView item) =>
        new(item.Id, item.Kind, item.EffectiveDate, item.RecordedAt.UtcDateTime,
            new StockHistoryActorDto(item.Actor.Id, item.Actor.DisplayName), item.Source.SupplierId,
            item.Kind == "receipt" ? item.Source.Reference : null,
            item.Source.Reason, item.Source.OpeningBatchId, item.Movements.Select(StockMovementDto.From).ToArray(),
            item.Source.IssueReference);
}
