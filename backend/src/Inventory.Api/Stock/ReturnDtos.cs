using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;

namespace Inventory.Api.Stock;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StockReturnLineRequest(
    [property: JsonRequired] Guid IssueMovementId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StockReturnRequest(
    [property: JsonRequired, MinLength(1), MaxLength(ReturnCommands.MaximumLines)] StockReturnLineRequest[] Lines,
    DateOnly? EffectiveDate = null)
{
    internal StockReturnInput? ToInput() => Lines is null || Lines.Any(line => line is null) ? null
        : new StockReturnInput(EffectiveDate,
            Lines.Select(line => new StockReturnLineInput(line.IssueMovementId, line.Quantity.Value, line.Reason)).ToArray());
}

internal sealed record StockReturnLineDto(
    [property: JsonRequired] Guid IssueMovementId,
    [property: JsonRequired] Guid ReturnMovementId,
    [property: JsonRequired] Guid DispositionId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int LineNo,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] StockBalanceUnitDto Unit,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] Guid? JobId,
    [property: JsonRequired] Guid? RequirementId,
    [property: JsonRequired] RevisionString PositionPhysicalVersion,
    [property: JsonRequired] RevisionString PositionVersion,
    [property: JsonRequired] DecimalString EffectiveReturnedQuantity,
    [property: JsonRequired] DecimalString RemainingDispositionCapacity)
{
    internal static StockReturnLineDto From(CommittedReturnLineView line) =>
        new(line.IssueMovementId, line.ReturnMovementId, line.DispositionId, line.LineNo, line.MaterialId,
            line.BaseUnitId, new StockBalanceUnitDto(line.UnitSymbol, line.QuantityPrecision), new DecimalString(line.Quantity),
            line.Reason, line.JobId, line.RequirementId, new RevisionString(line.PositionPhysicalVersion),
            new RevisionString(line.PositionVersion), new DecimalString(line.EffectiveReturnedQuantity),
            new DecimalString(line.RemainingDispositionCapacity));
}

internal sealed record StockReturnResultDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] Guid PostingId,
    [property: JsonRequired] DateTime CommittedAt,
    [property: JsonRequired] DateTime RecordedAt,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] IReadOnlyList<Guid> MovementIds,
    [property: JsonRequired] IReadOnlyList<Guid> DispositionIds,
    [property: JsonRequired] IReadOnlyList<StockReturnLineDto> Lines,
    [property: JsonRequired] IReadOnlyList<StockBalanceDto> Balances,
    [property: JsonRequired] IReadOnlyList<Guid> AffectedJobs,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
{
    internal static StockReturnResultDto From(StockReturnResultView result, Guid key, DateTimeOffset committedAt) =>
        new(key, result.PostingId, committedAt.UtcDateTime, result.RecordedAt.UtcDateTime, result.EffectiveDate,
            result.Lines.Select(line => line.ReturnMovementId).ToArray(), result.Lines.Select(line => line.DispositionId).ToArray(),
            result.Lines.Select(StockReturnLineDto.From).ToArray(), result.Balances.Select(StockBalanceDto.From).ToArray(),
            result.AffectedJobs, result.ResultReferences);
}

internal sealed record IssueDispositionDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int EventNo,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] Guid? ReturnMovementId,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] DateTime RecordedAt,
    [property: JsonRequired] StockHistoryActorDto Actor,
    [property: JsonRequired] string? Reason)
{
    internal static IssueDispositionDto From(IssueDispositionView item) =>
        new(item.Id, item.EventNo, item.Kind, new DecimalString(item.Quantity), item.ReturnMovementId, item.EffectiveDate,
            item.RecordedAt.UtcDateTime, new StockHistoryActorDto(item.Actor.Id, item.Actor.DisplayName), item.Reason);
}

internal sealed record IssueDispositionsDto(
    [property: JsonRequired] Guid IssueMovementId,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] StockBalanceUnitDto Unit,
    [property: JsonRequired] Guid? JobId,
    [property: JsonRequired] Guid? RequirementId,
    [property: JsonRequired] DecimalString IssuedQuantity,
    [property: JsonRequired] DecimalString EffectiveReturnedQuantity,
    [property: JsonRequired] DecimalString EffectivePostIssueWasteQuantity,
    [property: JsonRequired] DecimalString RemainingDispositionCapacity,
    [property: JsonRequired] PageResponse<IssueDispositionDto> Dispositions)
{
    internal static IssueDispositionsDto From(IssueDispositionsView item, ListQuery page) =>
        new(item.Issue.MovementId, item.Issue.MaterialId, item.Issue.BaseUnitId,
            new StockBalanceUnitDto(item.Issue.UnitSymbol, item.Issue.QuantityPrecision), item.Issue.JobId, item.Issue.RequirementId,
            new DecimalString(item.Capacity.IssuedQuantity), new DecimalString(item.Capacity.ReturnedQuantity),
            new DecimalString(item.Capacity.PostIssueWasteQuantity), new DecimalString(item.Capacity.RemainingQuantity),
            new PageResponse<IssueDispositionDto>(item.Dispositions.Items.Select(IssueDispositionDto.From).ToArray(),
                page.Page, page.PageSize, item.Dispositions.TotalCount));
}
