using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Opening;
using Inventory.Application.Transactions;
using Inventory.Domain.Opening;

namespace Inventory.Api.Opening;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpeningLineRequest(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] DecimalString Quantity,
    [property: StringLength(OpeningBatch.ReferenceLength)] string? SourceRowReference = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpeningCreateRequest(
    [property: JsonRequired] DateOnly BaselineDate,
    [property: JsonRequired, StringLength(OpeningBatch.ReferenceLength, MinimumLength = 1)] string SourceReference,
    [property: JsonRequired, MinLength(1), MaxLength(OpeningBatch.MaximumLines)] OpeningLineRequest[] Lines)
{
    internal OpeningInput? Input => ToInput(BaselineDate, SourceReference, Lines);

    internal static OpeningInput? ToInput(DateOnly date, string reference, OpeningLineRequest[]? lines) =>
        lines is null || lines.Any(line => line is null) ? null : new OpeningInput(date, reference,
            lines.Select(line => new OpeningLineInput(line!.MaterialId, line.BaseUnitId, line.Quantity.Value, line.SourceRowReference)).ToArray());
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpeningReplaceRequest(
    [property: JsonRequired] DateOnly BaselineDate,
    [property: JsonRequired, StringLength(OpeningBatch.ReferenceLength, MinimumLength = 1)] string SourceReference,
    [property: JsonRequired, MinLength(1), MaxLength(OpeningBatch.MaximumLines)] OpeningLineRequest[] Lines,
    [property: JsonRequired] RevisionString ExpectedVersion)
{
    internal OpeningInput? Input => OpeningCreateRequest.ToInput(BaselineDate, SourceReference, Lines);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpeningSubmitRequest([property: JsonRequired] RevisionString ExpectedVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpeningApproveRequest(
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: JsonRequired, StringLength(1000, MinimumLength = 1)] string Reason,
    [property: JsonRequired, StringLength(OpeningBatch.ReferenceLength, MinimumLength = 1)] string SignOffReference);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpeningRejectRequest(
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: JsonRequired, StringLength(1000, MinimumLength = 1)] string Reason);

internal record OpeningBatchSummaryDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] DateOnly BaselineDate,
    [property: JsonRequired] string SourceReference,
    [property: JsonRequired] string? SourceHash,
    [property: JsonRequired] string Status,
    [property: JsonRequired] Guid PreparedBy,
    [property: JsonRequired] DateTimeOffset PreparedAt,
    [property: JsonRequired] Guid? SubmittedBy,
    [property: JsonRequired] DateTimeOffset? SubmittedAt,
    [property: JsonRequired] Guid? DecidedBy,
    [property: JsonRequired] DateTimeOffset? DecidedAt,
    [property: JsonRequired] string? DecisionReason,
    [property: JsonRequired] string? SignOffReference,
    [property: JsonRequired] RevisionString Version)
{
    protected OpeningBatchSummaryDto(OpeningBatchSummary item)
        : this(item.Id, item.BaselineDate, item.SourceReference, item.SourceHash, item.Status.ToString().ToLowerInvariant(),
             item.PreparedBy, item.PreparedAt, item.SubmittedBy, item.SubmittedAt, item.DecidedBy, item.DecidedAt,
             item.DecisionReason, item.SignOffReference, new RevisionString(item.Version)) { }

    internal static OpeningBatchSummaryDto From(OpeningBatchSummary item) => new(item);
}

internal sealed record OpeningBatchDto : OpeningBatchSummaryDto
{
    public OpeningBatchDto(OpeningBatchView view) : base(view.Summary) =>
        Lines = view.Lines.Select(OpeningLineDto.From).ToArray();

    [JsonRequired]
    public IReadOnlyList<OpeningLineDto> Lines { get; init; }
}

internal sealed record OpeningLineDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int LineNo,
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] string? SourceRowReference,
    [property: JsonRequired] Guid? OpeningMovementId)
{
    internal static OpeningLineDto From(OpeningLineView item) => new(item.Id, item.LineNumber, item.MaterialId,
        item.BaseUnitId, new DecimalString(item.Quantity), item.SourceRowReference, item.OpeningMovementId);
}

internal sealed record OpeningBalanceUnitDto([property: JsonRequired] string Symbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short Precision);

internal sealed record OpeningBalanceDto(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string CategoryName,
    [property: JsonRequired] OpeningBalanceUnitDto Unit,
    [property: JsonRequired] bool OpeningEstablished,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] DecimalString OnHand,
    [property: JsonRequired] DecimalString Reserved,
    [property: JsonRequired] DecimalString Available,
    [property: JsonRequired] DecimalString? LowStockThreshold,
    [property: JsonRequired] string LowStockStatus,
    [property: JsonRequired] RevisionString PhysicalVersion,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] DateTimeOffset AsOf)
{
    internal static OpeningBalanceDto From(OpeningBalanceView item)
    {
        var (labels, state, asOf) = item;
        var threshold = labels.LowStockThreshold;
        return new OpeningBalanceDto(labels.MaterialId, labels.Code, labels.Name, labels.CategoryName,
            new OpeningBalanceUnitDto(labels.UnitSymbol, labels.Precision), state.OpeningEstablished, labels.Active,
            new DecimalString(state.OnHand), new DecimalString(state.Reserved), new DecimalString(state.Available),
            threshold is decimal quantity ? new DecimalString(quantity) : null,
            threshold is null ? "unconfigured" : state.Available <= threshold.Value ? "low" : "normal",
            new RevisionString(state.PhysicalVersion), new RevisionString(state.Version), asOf);
    }
}

internal sealed record OpeningPostingDto(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] DateTimeOffset CommittedAt,
    [property: JsonRequired] Guid? PostingId,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] IReadOnlyList<Guid> MovementIds,
    [property: JsonRequired] IReadOnlyList<Guid> ReservationEventIds,
    [property: JsonRequired] IReadOnlyList<Guid> DispositionIds,
    [property: JsonRequired] IReadOnlyList<Guid> AffectedJobs,
    [property: JsonRequired] IReadOnlyList<OpeningBalanceDto> Balances,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences);

internal sealed record OpeningDecisionDto(
    [property: JsonRequired] OpeningBatchDto Batch,
    [property: JsonRequired] OpeningPostingDto? Result)
{
    internal static OpeningDecisionDto From(OpeningDecisionView view, Guid key, DateTimeOffset? committedAt) =>
        new(new OpeningBatchDto(view.Batch), view.Result is { } result
            ? new OpeningPostingDto(key, committedAt!.Value, result.PostingId, result.EffectiveDate, result.MovementIds, [], [], [],
                result.Balances.Select(OpeningBalanceDto.From).ToArray(), result.ResultReferences)
            : null);
}
