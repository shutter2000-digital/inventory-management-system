using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Catalogue;

namespace Inventory.Api.Catalogue;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MaterialCreateRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string Name,
    [property: JsonRequired] Guid CategoryId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired, Range(0, 6), JsonNumberHandling(JsonNumberHandling.Strict)] int QuantityPrecision,
    DecimalString? LowStockThreshold = null,
    [property: StringLength(1000)] string? Notes = null)
{
    internal MaterialInput Input => new(Code, Name, CategoryId, BaseUnitId, QuantityPrecision, LowStockThreshold?.Value, Notes);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MaterialUpdateRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string Name,
    [property: JsonRequired] Guid CategoryId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired, Range(0, 6), JsonNumberHandling(JsonNumberHandling.Strict)] int QuantityPrecision,
    [property: JsonRequired] DecimalString? LowStockThreshold,
    [property: JsonRequired, StringLength(1000)] string? Notes,
    [property: JsonRequired] RevisionString ExpectedVersion)
{
    internal MaterialInput Input => new(Code, Name, CategoryId, BaseUnitId, QuantityPrecision, LowStockThreshold?.Value, Notes);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CategoryCreateRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string Name)
{
    internal CategoryInput Input => new(Code, Name);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CategoryUpdateRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string Name,
    [property: JsonRequired] RevisionString ExpectedVersion)
{
    internal CategoryInput Input => new(Code, Name);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UnitCreateRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string Name,
    [property: JsonRequired, StringLength(32, MinimumLength = 1)] string Symbol,
    [property: JsonRequired, Range(0, 6), JsonNumberHandling(JsonNumberHandling.Strict)] int Precision)
{
    internal UnitInput Input => new(Code, Name, Symbol, Precision);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UnitUpdateRequest(
    [property: JsonRequired, StringLength(64, MinimumLength = 1)] string Code,
    [property: JsonRequired, StringLength(200, MinimumLength = 1)] string Name,
    [property: JsonRequired, StringLength(32, MinimumLength = 1)] string Symbol,
    [property: JsonRequired, Range(0, 6), JsonNumberHandling(JsonNumberHandling.Strict)] int Precision,
    [property: JsonRequired] RevisionString ExpectedVersion)
{
    internal UnitInput Input => new(Code, Name, Symbol, Precision);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CatalogueArchiveRequest(
    [property: JsonRequired, StringLength(1000, MinimumLength = 1)] string Reason,
    [property: JsonRequired] RevisionString ExpectedVersion)
{
    internal ArchiveInput Input => new(ExpectedVersion.Value, Reason);
}

internal sealed record UnitSummaryDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Symbol,
    [property: JsonRequired] string Name,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short Precision)
{
    internal static UnitSummaryDto From(UnitSummary unit) => new(unit.Id, unit.Symbol, unit.Name, unit.Precision);
}

internal sealed record MaterialDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] Guid CategoryId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] UnitSummaryDto Unit,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] DecimalString? LowStockThreshold,
    [property: JsonRequired] string? Notes,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] bool OpeningEstablished,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    [property: JsonRequired] DateTimeOffset UpdatedAt)
{
    internal static MaterialDto From(MaterialView row) => new(row.Id, row.Code, row.Name, row.CategoryId, row.BaseUnitId,
        UnitSummaryDto.From(row.Unit), row.QuantityPrecision, row.LowStockThreshold is decimal threshold ? new DecimalString(threshold) : null,
        row.Notes, row.Active, new RevisionString(row.Version), row.OpeningEstablished, row.CreatedAt, row.UpdatedAt);
}

internal sealed record MaterialCategoryDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    [property: JsonRequired] DateTimeOffset UpdatedAt)
{
    internal static MaterialCategoryDto From(CategoryView row) =>
        new(row.Id, row.Code, row.Name, row.Active, new RevisionString(row.Version), row.CreatedAt, row.UpdatedAt);
}

internal sealed record UnitOfMeasureDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Symbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short Precision,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    [property: JsonRequired] DateTimeOffset UpdatedAt)
{
    internal static UnitOfMeasureDto From(UnitView row) =>
        new(row.Id, row.Code, row.Name, row.Symbol, row.Precision, row.Active, new RevisionString(row.Version), row.CreatedAt, row.UpdatedAt);
}
