using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Application.Jobs;
using Inventory.Domain.Catalogue;
using Inventory.Domain.Jobs;

namespace Inventory.Api.Jobs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record JobLineRequest(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] DecimalString RequiredQuantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CreateJobRequest(
    [property: JsonRequired, StringLength(Job.ReferenceLength, MinimumLength = 1)] string JobCardReference,
    [property: JsonRequired, StringLength(Job.TitleLength, MinimumLength = 1)] string Title,
    [property: JsonRequired, MaxLength(Job.MaximumRequirements)] JobLineRequest[] Requirements)
{
    internal CreateJobInput? Input => Requirements is null || Requirements.Any(line => line is null) ? null
        : new(JobCardReference, Title, Requirements.Select(line => new DraftLineInput(line.MaterialId, line.RequiredQuantity.Value)).ToArray());
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SetJobRequirementRequest(
    [property: JsonRequired] DecimalString RequiredQuantity,
    [property: JsonRequired] RevisionString ExpectedJobVersion,
    [property: JsonRequired] RevisionString? ExpectedRequirementVersion,
    [property: JsonRequired, StringLength(CatalogueText.NotesLength, MinimumLength = 1)] string Reason)
{
    internal SetJobRequirementInput Input =>
        new(RequiredQuantity.Value, ExpectedJobVersion.Value, ExpectedRequirementVersion?.Value, Reason);
}

internal sealed record JobSummaryDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string JobCardReference,
    [property: JsonRequired] string Title,
    [property: JsonRequired] string Status,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] RevisionString CurrentRequirementRevision,
    [property: JsonRequired] RevisionString? OriginalApprovedRevision,
    [property: JsonRequired] RevisionString? CurrentApprovedRevision,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] int RequirementCount,
    [property: JsonRequired] Guid CreatedBy,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    [property: JsonRequired] Guid UpdatedBy,
    [property: JsonRequired] DateTimeOffset UpdatedAt)
{
    internal static JobSummaryDto From(JobSummaryView item) => new(item.Id, item.JobCardReference, item.Title,
        item.Status.ToString().ToLowerInvariant(), new RevisionString(item.Version), new RevisionString(item.CurrentRequirementRevision),
        Token(item.OriginalApprovedRevision), Token(item.CurrentApprovedRevision), item.RequirementCount,
        item.CreatedBy, item.CreatedAt, item.UpdatedBy, item.UpdatedAt);

    private static RevisionString? Token(long? revision) => revision is long number ? new RevisionString(number) : null;
}

internal sealed record JobMaterialDto(
    [property: JsonRequired] Guid MaterialId,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string Name,
    [property: JsonRequired] Guid BaseUnitId,
    [property: JsonRequired] string UnitSymbol,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] short QuantityPrecision,
    [property: JsonRequired] bool Active,
    [property: JsonRequired] bool OpeningEstablished)
{
    internal static JobMaterialDto From(JobMaterialView item) => new(item.MaterialId, item.Code, item.Name, item.BaseUnitId,
        item.UnitSymbol, item.QuantityPrecision, item.Active, item.OpeningEstablished);
}

internal sealed record JobRequirementDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] RevisionString Version,
    [property: JsonRequired] DecimalString RequiredQuantity,
    [property: JsonRequired] JobMaterialDto Material)
{
    internal static JobRequirementDto From(JobRequirementView item) =>
        new(item.Id, new RevisionString(item.Version), new DecimalString(item.RequiredQuantity), JobMaterialDto.From(item.Material));
}

internal sealed record JobRequirementRevisionDto(
    [property: JsonRequired] Guid JobId,
    [property: JsonRequired] RevisionString Revision,
    [property: JsonRequired] string? Reason,
    [property: JsonRequired] Guid CreatedBy,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    [property: JsonRequired] Guid? ApprovedBy,
    [property: JsonRequired] DateTimeOffset? ApprovedAt,
    [property: JsonRequired] IReadOnlyList<JobRequirementDto> Lines,
    string? SignOffReference = null)
{
    internal static JobRequirementRevisionDto From(JobRevisionView item) => new(item.JobId, new RevisionString(item.Revision),
        item.Reason, item.CreatedBy, item.CreatedAt, item.ApprovedBy, item.ApprovedAt,
        item.Lines.Select(JobRequirementDto.From).ToArray(), item.SignOffReference);
}

internal sealed record JobDetailDto([property: JsonRequired] JobSummaryDto Job,
    [property: JsonRequired] JobRequirementRevisionDto RequirementRevision)
{
    internal static JobDetailDto From(JobView item) => new(JobSummaryDto.From(item.Job), JobRequirementRevisionDto.From(item.RequirementRevision));
}
