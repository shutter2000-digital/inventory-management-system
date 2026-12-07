using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Stock;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Stock;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RecordStockCountRequest(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString ObservedQuantity,
    [property: JsonRequired] RevisionString ExpectedPhysicalVersion,
    [property: StringLength(CatalogueText.NotesLength)] string? Notes = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateAdjustmentRequest(
    [property: JsonRequired] Guid CountId,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DecideAdjustmentRequest(
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason);

internal sealed record StockCountDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString ObservedQuantity,
    [property: JsonRequired] DecimalString ExpectedOnHand,
    [property: JsonRequired] DecimalString Difference,
    [property: JsonRequired] RevisionString PhysicalVersionAtCount,
    [property: JsonRequired] Guid CountedBy,
    [property: JsonRequired] DateTimeOffset CountedAt,
    [property: JsonRequired] DateTimeOffset RecordedAt,
    [property: JsonRequired] string? Notes)
{
    internal static StockCountDto From(StockCountView row) => new(row.Id, row.MaterialId, row.BaseUnitId,
        row.QuantityPrecision, new(row.ObservedQuantity), new(row.ExpectedOnHand), new(row.Difference),
        new(row.PhysicalVersionAtCount), row.CountedBy, row.CountedAt, row.RecordedAt, row.Notes);
}

internal sealed record AdjustmentDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] Guid CountId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString ObservedQuantity,
    [property: JsonRequired] DecimalString ExpectedOnHand,
    [property: JsonRequired] RevisionString PhysicalVersionAtCount,
    [property: JsonRequired] DecimalString QuantityDelta,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] string Status,
    [property: JsonRequired] Guid RequestedBy,
    [property: JsonRequired] DateTimeOffset RequestedAt,
    [property: JsonRequired] Guid? DecidedBy,
    [property: JsonRequired] DateTimeOffset? DecidedAt,
    [property: JsonRequired] string? DecisionReason,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] Guid? PostingId)
{
    internal static AdjustmentDto From(AdjustmentView row) => new(row.Id, row.CountId, row.MaterialId, row.BaseUnitId,
        row.QuantityPrecision, new(row.ObservedQuantity), new(row.ExpectedOnHand), new(row.PhysicalVersionAtCount),
        new(row.QuantityDelta), row.Reason, row.Status, row.RequestedBy, row.RequestedAt, row.DecidedBy,
        row.DecidedAt, row.DecisionReason, new(row.Version), row.PostingId);
}
