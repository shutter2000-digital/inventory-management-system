using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Inventory.Application.Audit;

namespace Inventory.Api.Audit;

/// <summary>
/// Correlation IDs are W3C trace IDs stored in a uuid column. They are not RFC 4122 UUIDs, so the API returns the
/// 32-character lowercase trace ID that also appears as <c>traceId</c> in problem responses and logs.
/// </summary>
internal static class AuditCorrelation
{
    internal const string Pattern = "^[0-9a-f]{32}$";

    internal static string? Format(Guid? id) => id?.ToString("N");
}

internal sealed record AuditRedactionDto([property: JsonRequired] string Path, [property: JsonRequired] string Reason)
{
    internal static AuditRedactionDto From(AuditRedactionNote note) => new(note.Path, note.Reason);
}

internal sealed record AuditReferenceDto([property: JsonRequired] string Type, [property: JsonRequired] Guid Id);

internal sealed record BusinessAuditActorDto([property: JsonRequired] Guid Id, [property: JsonRequired] string DisplayName);

internal sealed record SecurityAuditActorDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Username,
    [property: JsonRequired] string DisplayName);

internal sealed record BusinessAuditEventDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] DateTime RecordedAt,
    [property: JsonRequired] string Action,
    [property: JsonRequired] string TargetType,
    [property: JsonRequired] string? TargetId,
    [property: JsonRequired] BusinessAuditActorDto? Actor,
    [property: JsonRequired] string? Reason,
    [property: JsonRequired] string? CorrelationId,
    [property: JsonRequired] JsonNode? Before,
    [property: JsonRequired] JsonNode? After,
    [property: JsonRequired] IReadOnlyList<AuditReferenceDto> RelatedReferences,
    [property: JsonRequired] IReadOnlyList<AuditRedactionDto> Redactions)
{
    internal static BusinessAuditEventDto From(AuditEventRecord row)
    {
        var details = AuditRedaction.ForBusiness(row.BeforeData, row.AfterData, row.RelatedRefs);
        return new(row.Id, row.RecordedAt.UtcDateTime, row.Action, row.TargetType, row.TargetId,
            row.Actor is { } actor ? new BusinessAuditActorDto(actor.Id, actor.DisplayName) : null,
            row.Reason, AuditCorrelation.Format(row.CorrelationId), details.Before, details.After,
            details.RelatedReferences.Select(item => new AuditReferenceDto(item.Type, item.Id)).ToArray(),
            details.Redactions.Select(AuditRedactionDto.From).ToArray());
    }
}

internal sealed record AccountAuthorizationDto(
    [property: JsonRequired] bool IsActive,
    [property: JsonRequired] IReadOnlyList<string> RoleCodes);

internal sealed record SecurityAuditEventDto(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] DateTime RecordedAt,
    [property: JsonRequired] string Action,
    [property: JsonRequired] string TargetType,
    [property: JsonRequired] string? TargetId,
    [property: JsonRequired] SecurityAuditActorDto? Actor,
    [property: JsonRequired] string? Reason,
    [property: JsonRequired] string? CorrelationId,
    [property: JsonRequired] AccountAuthorizationDto? Before,
    [property: JsonRequired] AccountAuthorizationDto? After,
    [property: JsonRequired] string? ApprovalReference,
    [property: JsonRequired] IReadOnlyList<AuditRedactionDto> Redactions)
{
    internal static SecurityAuditEventDto From(AuditEventRecord row)
    {
        var details = AuditRedaction.ForSecurity(row.BeforeData, row.AfterData, row.RelatedRefs);
        return new(row.Id, row.RecordedAt.UtcDateTime, row.Action, row.TargetType, row.TargetId,
            row.Actor is { } actor ? new SecurityAuditActorDto(actor.Id, actor.Username, actor.DisplayName) : null,
            row.Reason, AuditCorrelation.Format(row.CorrelationId), Account(details.Before), Account(details.After), details.ApprovalReference,
            details.Redactions.Select(AuditRedactionDto.From).ToArray());
    }

    private static AccountAuthorizationDto? Account(AccountAuthorizationSnapshot? value) =>
        value is null ? null : new AccountAuthorizationDto(value.IsActive, value.RoleCodes);
}
