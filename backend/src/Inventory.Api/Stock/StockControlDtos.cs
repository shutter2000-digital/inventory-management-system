using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Stock;
using Inventory.Application.Transactions;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Stock;

namespace Inventory.Api.Stock;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StockControlEvidenceDto(
    [property: JsonRequired, RegularExpression("^inspection$")] string Kind,
    [property: JsonRequired, StringLength(128, MinimumLength = 1)] string Reference)
{
    internal StockControlEvidence ToInput() => new(Kind, Reference);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateWriteOffRequest(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] RevisionString ExpectedStockVersion,
    [property: JsonRequired] RevisionString ExpectedPhysicalVersion,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string InspectionNote,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason,
    [property: JsonRequired] StockControlEvidenceDto Evidence,
    Guid? SupersedesRequestId = null)
{
    internal WriteOffInput ToInput() => new(MaterialId, Quantity.Value, ExpectedStockVersion.Value,
        ExpectedPhysicalVersion.Value, InspectionNote, Reason, Evidence?.ToInput()!, SupersedesRequestId);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreatePostIssueWasteRequest(
    [property: JsonRequired] Guid IssueMovementId,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired, RegularExpression("^[0-9a-f]{64}$")] string ExpectedSourceToken,
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string VerificationNote,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason,
    [property: JsonRequired] StockControlEvidenceDto Evidence,
    Guid? SupersedesRequestId = null)
{
    internal PostIssueWasteInput ToInput() => new(IssueMovementId, Quantity.Value, ExpectedSourceToken,
        ExpectedJobVersion.Value, VerificationNote, Reason, Evidence?.ToInput()!, SupersedesRequestId);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ApproveStockControlRequest(
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: JsonRequired, RegularExpression("^[0-9a-f]{64}$")] string ReviewToken,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason)
{
    internal StockControlDecisionInput ToInput() => new(ExpectedVersion.Value, ReviewToken, Reason);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RejectStockControlRequest(
    [property: JsonRequired] RevisionString ExpectedVersion,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason)
{
    internal StockControlDecisionInput ToInput() => new(ExpectedVersion.Value, null, Reason);
}

internal sealed record StockControlMaterialDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] StockBalanceUnitDto Unit)
{
    internal static StockControlMaterialDto From(StockControlMaterial row) =>
        new(row.Id, row.Code, row.Name, row.BaseUnitId, new(row.Unit, row.Precision));
}

internal sealed record StockControlJobDto([property: JsonRequired] Guid Id, [property: JsonRequired] string Reference)
{
    internal static StockControlJobDto From(StockControlJob job) => new(job.Id, job.Reference);
}

internal sealed record StockControlSummaryDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Family,
    [property: JsonRequired] string Status,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] StockHistoryActorDto RequestedBy,
    [property: JsonRequired] DateTimeOffset RequestedAt,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] StockControlMaterialDto Material,
    [property: JsonRequired] StockControlJobDto? Job,
    [property: JsonRequired] DateTimeOffset? DecidedAt)
{
    internal static StockControlSummaryDto From(StockControlSummary row) =>
        new(row.Id, row.Family, row.Status, new(row.Version), new(row.RequestedBy.Id, row.RequestedBy.DisplayName),
            row.RequestedAt, new(row.Quantity), StockControlMaterialDto.From(row.Material),
            row.Job is null ? null : StockControlJobDto.From(row.Job), row.DecidedAt);
}

internal sealed record StockControlDecisionDto(
    [property: JsonRequired] string Outcome,
    [property: JsonRequired] StockHistoryActorDto DecidedBy,
    [property: JsonRequired] DateTimeOffset DecidedAt,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] RevisionString ResultingVersion)
{
    internal static StockControlDecisionDto From(StockControlDecisionView row) =>
        new(row.Outcome, new(row.DecidedBy.Id, row.DecidedBy.DisplayName), row.DecidedAt, row.Reason,
            row.OperationId, new(row.ResultingVersion));
}

internal sealed record WriteOffBasisDto(
    [property: JsonRequired] DecimalString OnHand,
    [property: JsonRequired] DecimalString Reserved,
    [property: JsonRequired] DecimalString Available,
    [property: JsonRequired] RevisionString StockVersion,
    [property: JsonRequired] RevisionString PhysicalVersion,
    [property: JsonRequired] string InspectionNote);

internal sealed record WriteOffEffectDto(
    [property: JsonRequired] Guid PostingId,
    [property: JsonRequired] Guid MovementId,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] DecimalString QuantityDelta,
    [property: JsonRequired] DecimalString OnHand,
    [property: JsonRequired] DecimalString Reserved,
    [property: JsonRequired] DecimalString Available,
    [property: JsonRequired] RevisionString StockVersion,
    [property: JsonRequired] RevisionString PhysicalVersion);

internal sealed record IssueDispositionCapacityDto(
    [property: JsonRequired] DecimalString IssuedQuantity,
    [property: JsonRequired] DecimalString EffectiveReturnedQuantity,
    [property: JsonRequired] DecimalString EffectivePostIssueWasteQuantity,
    [property: JsonRequired] DecimalString RemainingDispositionCapacity)
{
    internal static IssueDispositionCapacityDto From(IssueDispositionCapacity capacity) =>
        new(new(capacity.IssuedQuantity), new(capacity.ReturnedQuantity), new(capacity.PostIssueWasteQuantity), new(capacity.RemainingQuantity));
}

internal sealed record PostIssueWasteBasisDto(
    [property: JsonRequired] Guid IssueMovementId,
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] RevisionString JobVersion,
    [property: JsonRequired] IssueDispositionCapacityDto Capacity,
    [property: JsonRequired] string VerificationNote);

internal sealed record PostIssueWasteEffectDto(
    [property: JsonRequired] Guid DispositionId,
    [property: JsonRequired] DateOnly EffectiveDate,
    [property: JsonRequired] DecimalString Quantity,
    [property: JsonRequired] IssueDispositionCapacityDto Capacity);

internal sealed record PostIssueWasteSourceDto(
    [property: JsonRequired] Guid IssueMovementId,
    [property: JsonRequired] Guid RequirementId,
    [property: JsonRequired] StockControlMaterialDto Material,
    [property: JsonRequired] StockControlJobDto Job,
    [property: JsonRequired] RevisionString JobVersion,
    [property: JsonRequired] IssueDispositionCapacityDto Capacity,
    [property: JsonRequired] string SourceToken,
    [property: JsonRequired] bool Eligible,
    [property: JsonRequired] string? Blocker)
{
    internal static PostIssueWasteSourceDto From(PostIssueWasteSourceContext row) =>
        new(row.Issue.MovementId, row.Issue.RequirementId!.Value, StockControlMaterialDto.From(row.Material),
            StockControlJobDto.From(row.Job), new(row.JobVersion), IssueDispositionCapacityDto.From(row.Capacity),
            row.SourceToken, row.Eligible, row.Blocker);
}

internal sealed record StockControlDetailDto<TBasis, TEffect>(
    [property: JsonRequired] StockControlSummaryDto Summary,
    [property: JsonRequired] string Reason,
    [property: JsonRequired] StockControlEvidenceDto Evidence,
    [property: JsonRequired] Guid? SupersedesRequestId,
    [property: JsonRequired] TBasis ReviewedBasis,
    [property: JsonRequired] string? ReviewToken,
    [property: JsonRequired] string? ApprovalBlocker,
    [property: JsonRequired] StockControlDecisionDto? Decision,
    [property: JsonRequired] TEffect? Effect,
    [property: JsonRequired] IReadOnlyList<OperationReference> ResultReferences)
    where TEffect : class;

internal static class StockControlDtos
{
    internal static StockControlDetailDto<WriteOffBasisDto, WriteOffEffectDto> WriteOff(
        StockControlDetail<WriteOffBasis, WriteOffEffect> row) =>
        Project(row, basis => new WriteOffBasisDto(new(basis.OnHand), new(basis.Reserved), new(basis.Available),
            new(basis.StockVersion), new(basis.PhysicalVersion), basis.InspectionNote),
            effect => new WriteOffEffectDto(effect.PostingId, effect.MovementId, effect.EffectiveDate, new(effect.QuantityDelta),
                new(effect.OnHand), new(effect.Reserved), new(effect.Available), new(effect.StockVersion), new(effect.PhysicalVersion)));

    internal static StockControlDetailDto<PostIssueWasteBasisDto, PostIssueWasteEffectDto> Waste(
        StockControlDetail<PostIssueWasteBasis, PostIssueWasteEffect> row) =>
        Project(row, basis => new PostIssueWasteBasisDto(basis.IssueMovementId, basis.RequirementId, new(basis.JobVersion),
            IssueDispositionCapacityDto.From(basis.Capacity), basis.VerificationNote),
            effect => new PostIssueWasteEffectDto(effect.DispositionId, effect.EffectiveDate, new(effect.Quantity),
                IssueDispositionCapacityDto.From(effect.Capacity)));

    private static StockControlDetailDto<TBasisDto, TEffectDto> Project<TBasis, TEffect, TBasisDto, TEffectDto>(
        StockControlDetail<TBasis, TEffect> row, Func<TBasis, TBasisDto> basis, Func<TEffect, TEffectDto> effect)
        where TEffect : class where TEffectDto : class =>
        new(StockControlSummaryDto.From(row.Summary), row.Reason, new(row.Evidence.Kind, row.Evidence.Reference),
            row.SupersedesRequestId, basis(row.ReviewedBasis), row.ReviewToken, row.ApprovalBlocker,
            row.Decision is null ? null : StockControlDecisionDto.From(row.Decision),
            row.Effect is null ? null : effect(row.Effect), row.ResultReferences);
}
